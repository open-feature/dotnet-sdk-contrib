using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using OpenFeature.Constant;
using OpenFeature.Error;
using OpenFeature.Model;
using OpenFeature.Providers.Flagd.Core;

namespace OpenFeature.Providers.Flagd.Resolver.File;

internal class FileBasedResolver : Resolver
{
    private readonly string _filePath;
    private readonly FlagdCore _core;
    private readonly TimeSpan _fileWatcherWaitForFileReadyInterval;
    private readonly CancellationTokenSource _cts = new CancellationTokenSource();
    private readonly ILogger _logger;
    private readonly bool _useHashFileChangeDetection;
    private readonly TimeSpan? _fileChangePollingInterval;
    private readonly Func<IFileWatcher> _fileWatcherFactory;
    private readonly object _lifecycleLock = new object();
    // Serializes reading the file and applying it, so that a reload which read older content cannot overwrite
    // newer flags applied by an overlapping reload (for example the startup replay and a watcher event).
    private readonly object _loadLock = new object();
    private readonly HashSet<Task> _pendingInits = new HashSet<Task>();
    private IDisposable _fileWatcher;
    private Task _shutdownTask;

    internal static readonly TimeSpan DefaultWaitForFileReadyInterval = TimeSpan.FromMinutes(5);
    internal static readonly TimeSpan WaitForFileReadyPollingInterval = TimeSpan.FromSeconds(1);

    public event EventHandler<FlagdProviderEvent> ProviderEvent;

    internal FileBasedResolver(ILogger logger, string filePath,
        FlagdCore core,
        bool useHashFileChangeDetection = false,
        TimeSpan? waitForFileReadyInterval = null,
        TimeSpan? fileChangePollingInterval = null,
        Func<IFileWatcher> fileWatcherFactory = null)
    {
        if (!IsFilePathValid(filePath))
            throw new ArgumentException($"The provided file path '{filePath}' is not valid.", nameof(filePath));

        _logger = logger;
        _filePath = Path.GetFullPath(filePath);
        _core = core ?? throw new ArgumentNullException(nameof(core));
        _fileWatcherWaitForFileReadyInterval = waitForFileReadyInterval ?? DefaultWaitForFileReadyInterval;
        _useHashFileChangeDetection = useHashFileChangeDetection;
        _fileChangePollingInterval = fileChangePollingInterval;
        _fileWatcherFactory = fileWatcherFactory;
    }

    public async Task Init(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _logger?.LogInformation("{Resolver} for '{FilePath}' is initializing", nameof(FileBasedResolver), _filePath);
        CancellationTokenSource initCancellation;
        // Shutdown waits for this Init to finish, so that it never completes while a watcher is still being
        // started or rolled back.
        var initDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lifecycleLock)
        {
            if (_shutdownTask != null)
                throw new OperationCanceledException("The resolver is shutting down.");
            initCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _cts.Token);
            _pendingInits.Add(initDone.Task);
        }

        try
        {
            using (initCancellation)
            {
                await InitCoreAsync(initCancellation.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested && ex.CancellationToken != cancellationToken)
        {
            // The linked token (or the shutdown check) raised the cancellation; report it against the caller's token
            // so callers can recognise their own cancellation.
            throw new OperationCanceledException(ex.Message, ex, cancellationToken);
        }
        finally
        {
            CompleteInit(initDone);
        }
    }

    private void CompleteInit(TaskCompletionSource<bool> initDone)
    {
        lock (_lifecycleLock)
        {
            _pendingInits.Remove(initDone.Task);
        }
        initDone.TrySetResult(true);
    }

    private async Task InitCoreAsync(CancellationToken cancellationToken)
    {
        await _core.InitializeAsync(cancellationToken).ConfigureAwait(false);
        await WaitForFileExists(cancellationToken).ConfigureAwait(false);

        IFileWatcher watcher = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var flagKeys = LoadFlags();
            cancellationToken.ThrowIfCancellationRequested();

            var registration = new WatcherRegistration();
            watcher = CreateFileWatcher(registration);
            bool changedDuringStartup;
            lock (_lifecycleLock)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_shutdownTask != null)
                    throw new OperationCanceledException("The resolver is shutting down.");
                _fileWatcher = watcher;
                watcher = null;
                registration.Committed = true;
                changedDuringStartup = registration.ChangedBeforeCommit;
            }

            _logger?.LogInformation("{Resolver} for '{FilePath}' was initialized successfully", nameof(FileBasedResolver), _filePath);

            var flagdEvent = new FlagdProviderEvent(
                ProviderEventTypes.ProviderReady,
                flagKeys,
                Structure.Empty);

            RaiseEvent(flagdEvent);

            // A change the watcher saw before it was published was held back; apply it now.
            if (changedDuringStartup)
                ReloadFlags(DateTime.UtcNow);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "{Resolver} failed loading flags from '{FilePath}'", nameof(FileBasedResolver), _filePath);

            var flagdEvent = new FlagdProviderEvent(
                ProviderEventTypes.ProviderError,
                null,
                Structure.Empty);

            RaiseEvent(flagdEvent);

            throw;
        }
        finally
        {
            if (watcher != null)
                await DisposeWatcherAsync(watcher).ConfigureAwait(false);
        }
    }

    public async Task Shutdown(CancellationToken cancellationToken = default)
    {
        Task shutdownTask;
        lock (_lifecycleLock)
        {
            shutdownTask = _shutdownTask ?? (_shutdownTask = Task.Run(CleanupAsync));
        }
        await WaitForTaskOrCancellationAsync(shutdownTask, cancellationToken).ConfigureAwait(false);
    }

    private async Task CleanupAsync()
    {
        _cts.Cancel();

        // Init calls that are still running observe the cancellation; wait for them to publish or dispose their
        // watcher. No new Init can start once _shutdownTask is set.
        List<Task> pendingInits;
        lock (_lifecycleLock)
        {
            pendingInits = new List<Task>(_pendingInits);
        }
        await Task.WhenAll(pendingInits).ConfigureAwait(false);

        if (_fileWatcher != null)
        {
            try
            {
                await DisposeWatcherAsync(_fileWatcher).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Unexpected error during file watcher disposal for file '{FilePath}'", _filePath);
            }

            _fileWatcher = null;
        }

        _cts.Dispose();
    }

    private static async Task DisposeWatcherAsync(IDisposable watcher)
    {
        if (watcher is IAsyncDisposable asyncDisposableWatcher)
            await asyncDisposableWatcher.DisposeAsync().ConfigureAwait(false);
        else
            watcher.Dispose();
    }

    private async Task WaitForTaskOrCancellationAsync(Task task, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }

        var cancellationTaskSource = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = cancellationToken.Register(() => cancellationTaskSource.TrySetCanceled(cancellationToken));
        var completedTask = await Task.WhenAny(task, cancellationTaskSource.Task).ConfigureAwait(false);

        if (completedTask == cancellationTaskSource.Task)
        {
            await cancellationTaskSource.Task.ConfigureAwait(false);
        }

        await task.ConfigureAwait(false);
    }

    public Task<ResolutionDetails<bool>> ResolveBooleanValueAsync(string flagKey, bool defaultValue, EvaluationContext context = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_core.ResolveBoolean(flagKey, defaultValue, context));
    }

    public Task<ResolutionDetails<string>> ResolveStringValueAsync(string flagKey, string defaultValue, EvaluationContext context = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_core.ResolveString(flagKey, defaultValue, context));
    }

    public Task<ResolutionDetails<int>> ResolveIntegerValueAsync(string flagKey, int defaultValue, EvaluationContext context = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_core.ResolveInteger(flagKey, defaultValue, context));
    }

    public Task<ResolutionDetails<double>> ResolveDoubleValueAsync(string flagKey, double defaultValue, EvaluationContext context = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_core.ResolveDouble(flagKey, defaultValue, context));
    }

    public Task<ResolutionDetails<Value>> ResolveStructureValueAsync(string flagKey, Value defaultValue, EvaluationContext context = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_core.ResolveStructure(flagKey, defaultValue, context));
    }

    private static bool IsFilePathValid(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return false;

        try
        {
            _ = Path.GetFullPath(filePath);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void RaiseEvent(FlagdProviderEvent flagdEvent)
    {
        var eventHandler = ProviderEvent;
        if (eventHandler == null) return;

        try
        {
            eventHandler.Invoke(this, flagdEvent);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Error while raising provider event {EventType}, the handler delegate threw an exception", flagdEvent.EventType);
        }
    }

    private Task WaitForFileExists(CancellationToken cancellationToken)
    {
        return Task.Run(async () =>
        {
            var deadline = DateTime.UtcNow.Add(_fileWatcherWaitForFileReadyInterval);

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    if (System.IO.File.Exists(_filePath))
                    {
                        _logger?.LogInformation("File '{FilePath}' exists. Loading flag file", _filePath);
                        return;
                    }
                }
                catch (Exception ex)
                {
                    _logger?.LogWarning(ex, "Error checking existence of file '{FilePath}'", _filePath);
                }

                if (DateTime.UtcNow >= deadline)
                    throw new TimeoutException($"Flag file '{_filePath}' was not found within defined interval: {_fileWatcherWaitForFileReadyInterval}");

                await Task.Delay(WaitForFileReadyPollingInterval, cancellationToken).ConfigureAwait(false);
            }
        }, cancellationToken);
    }

    private List<string> LoadFlags()
    {
        lock (_loadLock)
        {
            return LoadFlagsCore();
        }
    }

    private List<string> LoadFlagsCore()
    {
        string flagJson;

        _logger?.LogInformation("Loading flags from file '{FilePath}'", _filePath);

        using (var fs = new FileStream(
                   _filePath,
                   FileMode.Open,
                   FileAccess.Read,
                   FileShare.ReadWrite | FileShare.Delete))
        {
            using (var reader = new StreamReader(fs, Encoding.UTF8))
            {
                flagJson = reader.ReadToEnd();
            }
        }

        if (string.IsNullOrWhiteSpace(flagJson))
        {
            var errorMessage = $"Flag file '{_filePath}' is empty. No flags were loaded.";
            _logger?.LogWarning(errorMessage);
            throw new ParseErrorException(errorMessage);
        }

        try
        {
            var changedFlags = _core.SetConfigurations(flagJson);
            _logger?.LogInformation("Flags were loaded successfully from file '{FilePath}'", _filePath);
            return new List<string>(changedFlags);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Error loading flags from file '{FilePath}'", _filePath);
            throw;
        }
    }

    private IFileWatcher CreateFileWatcher(WatcherRegistration registration)
    {
        IFileWatcher fileWatcher;

        if (_fileWatcherFactory != null)
        {
            fileWatcher = _fileWatcherFactory();
        }
        else if (_useHashFileChangeDetection)
        {
            _logger?.LogInformation("File watcher for '{FilePath}' is using content hashing for change detection", _filePath);
            fileWatcher = new FileSystemHashWatcher(_filePath, _logger, _fileChangePollingInterval);
        }
        else
        {
            _logger?.LogInformation("File watcher for '{FilePath}' is using modification-time polling for change detection", _filePath);
            fileWatcher = new FileSystemMtimeWatcher(_filePath, _logger, _fileChangePollingInterval);
        }

        fileWatcher.FileChanged += (_, e) => OnFileChanged(registration, e);
        try
        {
            fileWatcher.Start();
            return fileWatcher;
        }
        catch
        {
            fileWatcher.Dispose();
            throw;
        }
    }

    private void OnFileChanged(WatcherRegistration registration, FileChangedEventArgs e)
    {
        // Init publishes the watcher under the same lock. Until then, a change must not load flags or raise events:
        // if Init is cancelled, the watcher is discarded and the provider must not have reported readiness.
        lock (_lifecycleLock)
        {
            if (!registration.Committed)
            {
                registration.ChangedBeforeCommit = true;
                return;
            }
        }

        ReloadFlags(e.LastModified);
    }

    private void ReloadFlags(DateTime lastModified)
    {
        try
        {
            _logger?.LogInformation("File '{FilePath}' content change detected at {LastModified}.", _filePath, lastModified);

            var flagKeys = LoadFlags();

            var flagdEvent = new FlagdProviderEvent(
                ProviderEventTypes.ProviderConfigurationChanged,
                flagKeys,
                Structure.Empty);

            RaiseEvent(flagdEvent);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Error reloading flags from file '{FilePath}'", _filePath);

            var flagdEvent = new FlagdProviderEvent(
                ProviderEventTypes.ProviderError,
                null,
                Structure.Empty);

            RaiseEvent(flagdEvent);
        }
    }

    // Tracks whether Init published a watcher, and whether that watcher saw a change before it was published.
    // Both fields are guarded by _lifecycleLock.
    private sealed class WatcherRegistration
    {
        internal bool Committed;
        internal bool ChangedBeforeCommit;
    }
}
