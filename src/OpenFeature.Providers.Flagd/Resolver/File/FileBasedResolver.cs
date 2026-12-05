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
    private IDisposable _fileWatcher;
    private Task _fileExistTask;
    private Task _shutdownTask;

    internal static readonly TimeSpan DefaultWaitForFileReadyInterval = TimeSpan.FromMinutes(5);
    internal static readonly TimeSpan WaitForFileReadyPollingInterval = TimeSpan.FromSeconds(1);

    public event EventHandler<FlagdProviderEvent> ProviderEvent;

    internal FileBasedResolver(ILogger logger, string filePath,
        FlagdCore core,
        bool useHashFileChangeDetection = false,
        TimeSpan? waitForFileReadyInterval = null,
        TimeSpan? fileChangePollingInterval = null)
    {
        if (!IsFilePathValid(filePath))
            throw new ArgumentException($"The provided file path '{filePath}' is not valid.", nameof(filePath));

        _logger = logger;
        _filePath = Path.GetFullPath(filePath);
        _core = core ?? throw new ArgumentNullException(nameof(core));
        _fileWatcherWaitForFileReadyInterval = waitForFileReadyInterval ?? DefaultWaitForFileReadyInterval;
        _useHashFileChangeDetection = useHashFileChangeDetection;
        _fileChangePollingInterval = fileChangePollingInterval;
    }

    public async Task Init(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _logger?.LogInformation("{Resolver} for '{FilePath}' is initializing", nameof(FileBasedResolver), _filePath);
        using var initCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _cts.Token);

        try
        {
            await _core.InitializeAsync(initCancellation.Token).ConfigureAwait(false);
            await (_fileExistTask = WaitForFileExists(initCancellation.Token)).ConfigureAwait(false);
        }
        catch
        {
            initCancellation.Token.ThrowIfCancellationRequested();
            throw;
        }

        try
        {
            var flagKeys = LoadFlags();
            initCancellation.Token.ThrowIfCancellationRequested();

            CreateFileWatcher();
            initCancellation.Token.ThrowIfCancellationRequested();

            _logger?.LogInformation("{Resolver} for '{FilePath}' was initialized successfully", nameof(FileBasedResolver), _filePath);

            var flagdEvent = new FlagdProviderEvent(
                ProviderEventTypes.ProviderReady,
                flagKeys,
                Structure.Empty);

            RaiseEvent(flagdEvent);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (initCancellation.Token.IsCancellationRequested)
            {
                throw new OperationCanceledException(initCancellation.Token);
            }
            _logger?.LogError(ex, "{Resolver} failed loading flags from '{FilePath}'", nameof(FileBasedResolver), _filePath);

            var flagdEvent = new FlagdProviderEvent(
                ProviderEventTypes.ProviderError,
                null,
                Structure.Empty);

            RaiseEvent(flagdEvent);

            throw;
        }
    }

    public async Task Shutdown(CancellationToken cancellationToken = default)
    {
        _cts.Cancel();
        _shutdownTask = CleanupAsync();
        await WaitForTaskOrCancellationAsync(_shutdownTask, cancellationToken).ConfigureAwait(false);
    }

    private async Task CleanupAsync()
    {
        if (_fileExistTask != null)
        {
            try
            {
                await _fileExistTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (TimeoutException) { }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Unexpected error during file exists task teardown for file '{FilePath}'", _filePath);
            }
        }

        if (_fileWatcher != null)
        {
            if (_fileWatcher is IAsyncDisposable asyncDisposableWatcher)
            {
                try
                {
                    await asyncDisposableWatcher.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger?.LogWarning(ex, "Unexpected error during file watcher async disposal for file '{FilePath}'", _filePath);
                }
            }
            else
            {
                _fileWatcher.Dispose();
            }
            _fileWatcher = null;
        }

        _cts.Dispose();
    }

    private async Task WaitForTaskOrCancellationAsync(Task task, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }

        var cancellationTaskSource = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = cancellationToken.Register(() => cancellationTaskSource.TrySetCanceled());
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

    private void CreateFileWatcher()
    {
        IFileWatcher fileWatcher;

        if (_useHashFileChangeDetection)
        {
            _logger?.LogInformation("File watcher for '{FilePath}' is using content hashing for change detection", _filePath);
            fileWatcher = new FileSystemHashWatcher(_filePath, _logger, _fileChangePollingInterval);
        }
        else
        {
            _logger?.LogInformation("File watcher for '{FilePath}' is using modification-time polling for change detection", _filePath);
            fileWatcher = new FileSystemMtimeWatcher(_filePath, _logger, _fileChangePollingInterval);
        }

        fileWatcher.FileChanged += OnFileChanged;
        fileWatcher.Start();

        _fileWatcher = fileWatcher;
    }

    private void OnFileChanged(object sender, FileChangedEventArgs e)
    {
        try
        {
            _logger?.LogInformation("File '{FilePath}' content change detected at {LastModified}.", _filePath, e.LastModified);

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
}
