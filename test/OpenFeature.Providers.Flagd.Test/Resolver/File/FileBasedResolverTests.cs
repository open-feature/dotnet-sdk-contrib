using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using OpenFeature.Constant;
using OpenFeature.Error;
using OpenFeature.Model;
using OpenFeature.Providers.Flagd.Core;
using OpenFeature.Providers.Flagd.Resolver.File;
using Xunit;

namespace OpenFeature.Providers.Flagd.Test.Resolver.File;

public class FileBasedResolverTests : IDisposable
{
    private readonly string _tempDir;
    private readonly ILogger _logger = NullLogger.Instance;

    public FileBasedResolverTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "flagd-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, true);
        }
        catch
        {
            // best-effort cleanup
        }
    }

    private string CreateTempFlagFile(string content)
    {
        var filePath = Path.Combine(_tempDir, "flags.json");
        System.IO.File.WriteAllText(filePath, content);
        return filePath;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Init_WhenCancellationRacesWatcherStartup_DisposesUnpublishedWatcher(bool shutdown)
    {
        using var releaseStart = new ManualResetEventSlim();
        var watcher = new TestWatcher(releaseStart);
        watcher.FinishDisposal();
        var resolver = new FileBasedResolver(_logger, CreateTempFlagFile(Utils.validFlagConfig), new FlagdCore(),
            fileWatcherFactory: () => watcher);
        using var cancellation = new CancellationTokenSource();
        var events = 0;
        resolver.ProviderEvent += (_, evt) => Interlocked.Increment(ref events);

        var init = Task.Run(() => resolver.Init(cancellation.Token));
        await Utils.WaitWithTimeoutAsync(watcher.Started.Task);
        Task shutdownTask = null;
        try
        {
            // A change seen by the watcher before Init publishes it must not load flags or raise events, since the
            // provider would turn that event into ProviderReady.
            watcher.RaiseFileChanged();
            if (shutdown)
            {
                // Shutdown has to wait for the watcher that Init is still starting.
                shutdownTask = resolver.Shutdown();
                Assert.False(shutdownTask.IsCompleted);
            }
            else
            {
                cancellation.Cancel();
            }
        }
        finally
        {
            releaseStart.Set();
        }

        if (shutdownTask != null)
        {
            await Utils.WaitWithTimeoutAsync(shutdownTask);
            Assert.Equal(1, watcher.DisposeCount);
        }

        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => init);
        if (!shutdown)
            Assert.Equal(cancellation.Token, exception.CancellationToken);
        Assert.Equal(0, events);
        Assert.Equal(1, watcher.DisposeCount);
        await resolver.Shutdown();
    }

    [Fact]
    public async Task Init_WatcherChangeBeforePublish_IsAppliedAfterReady()
    {
        using var releaseStart = new ManualResetEventSlim();
        var watcher = new TestWatcher(releaseStart);
        watcher.FinishDisposal();
        var resolver = new FileBasedResolver(_logger, CreateTempFlagFile(Utils.validFlagConfig), new FlagdCore(),
            fileWatcherFactory: () => watcher);
        var events = new System.Collections.Concurrent.ConcurrentQueue<ProviderEventTypes>();
        resolver.ProviderEvent += (_, evt) => events.Enqueue(evt.EventType);

        var init = Task.Run(() => resolver.Init());
        await Utils.WaitWithTimeoutAsync(watcher.Started.Task);
        try
        {
            watcher.RaiseFileChanged();
            Assert.Empty(events);
        }
        finally
        {
            releaseStart.Set();
        }

        await Utils.WaitWithTimeoutAsync(init);
        Assert.Equal(new[] { ProviderEventTypes.ProviderReady, ProviderEventTypes.ProviderConfigurationChanged }, events.ToArray());
        await resolver.Shutdown();
    }

    [Fact]
    public async Task Init_MissingFile_StopsWaitingWhenCallerCancels()
    {
        var resolver = new FileBasedResolver(_logger, _tempDir + Path.DirectorySeparatorChar + "missing.json", new FlagdCore());
        using var cancellation = new CancellationTokenSource();
        var init = resolver.Init(cancellation.Token);
        cancellation.Cancel();
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Utils.WaitWithTimeoutAsync(init));
        Assert.Equal(cancellation.Token, exception.CancellationToken);
        await resolver.Shutdown();
    }

    [Fact]
    public async Task Shutdown_AfterCancelledWait_ReusesCleanupUntilAndAfterCompletion()
    {
        var watcher = new TestWatcher();
        var resolver = new FileBasedResolver(_logger, CreateTempFlagFile(Utils.validFlagConfig), new FlagdCore(),
            fileWatcherFactory: () => watcher);
        await resolver.Init();
        using var cancellation = new CancellationTokenSource();

        var firstShutdown = resolver.Shutdown(cancellation.Token);
        await Utils.WaitWithTimeoutAsync(watcher.Disposing.Task);
        cancellation.Cancel();
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => firstShutdown);
        Assert.Equal(cancellation.Token, exception.CancellationToken);
        var secondShutdown = resolver.Shutdown();
        Assert.False(secondShutdown.IsCompleted);
        Assert.Equal(1, watcher.DisposeCount);

        watcher.FinishDisposal();
        await Utils.WaitWithTimeoutAsync(secondShutdown);
        await resolver.Shutdown();
        Assert.Equal(1, watcher.DisposeCount);
    }

    private sealed class TestWatcher : IFileWatcher, IAsyncDisposable
    {
        private readonly ManualResetEventSlim _releaseStart;
        private readonly TaskCompletionSource<bool> _finishDisposal = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<bool> Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<bool> Disposing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int DisposeCount;

        public TestWatcher(ManualResetEventSlim releaseStart = null) => _releaseStart = releaseStart;

        public event EventHandler<FileChangedEventArgs> FileChanged;

        public void RaiseFileChanged() => FileChanged?.Invoke(this, new FileChangedEventArgs("flags.json", DateTime.UtcNow));

        public void Start()
        {
            Started.TrySetResult(true);
            _releaseStart?.Wait();
        }

        public async ValueTask DisposeAsync()
        {
            Interlocked.Increment(ref DisposeCount);
            Disposing.TrySetResult(true);
            await _finishDisposal.Task;
        }

        public void FinishDisposal() => _finishDisposal.TrySetResult(true);
        public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    [Fact]
    public void Constructor_WithNullFilePath_ThrowsArgumentException()
    {
        var core = new FlagdCore();

        Assert.Throws<ArgumentException>(() =>
            new FileBasedResolver(_logger, null, core));
    }

    [Fact]
    public void Constructor_WithEmptyFilePath_ThrowsArgumentException()
    {
        var core = new FlagdCore();

        Assert.Throws<ArgumentException>(() =>
            new FileBasedResolver(_logger, "", core));
    }

    [Fact]
    public void Constructor_WithWhitespaceFilePath_ThrowsArgumentException()
    {
        var core = new FlagdCore();

        Assert.Throws<ArgumentException>(() =>
            new FileBasedResolver(_logger, "   ", core));
    }

    [Fact]
    public void Constructor_WithNullFlagdCore_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() =>
            new FileBasedResolver(_logger, "/some/path.json", null));
    }

    [Fact]
    public async Task Init_WithValidFlagFile_RaisesProviderReadyEvent()
    {
        // Arrange
        var filePath = CreateTempFlagFile(Utils.validFlagConfig);
        var core = new FlagdCore();
        var resolver = new FileBasedResolver(_logger, filePath, core,
            waitForFileReadyInterval: TimeSpan.FromSeconds(5));

        FlagdProviderEvent receivedEvent = null;
        resolver.ProviderEvent += (sender, evt) => receivedEvent = evt;

        // Act
        await resolver.Init();

        // Assert
        Assert.NotNull(receivedEvent);
        Assert.Equal(ProviderEventTypes.ProviderReady, receivedEvent.EventType);
        Assert.Contains("validFlag", receivedEvent.FlagsChanged);

        await resolver.Shutdown();
    }

    [Fact]
    public async Task Init_WithMissingFile_ThrowsTimeoutException()
    {
        // Arrange
        var filePath = Path.Combine(_tempDir, "nonexistent.json");
        var core = new FlagdCore();
        var resolver = new FileBasedResolver(_logger, filePath, core,
            waitForFileReadyInterval: TimeSpan.FromSeconds(1));

        // Act & Assert
        await Assert.ThrowsAsync<TimeoutException>(() => resolver.Init());

        await resolver.Shutdown();
    }

    [Fact]
    public async Task Init_WithEmptyFile_ThrowsParseErrorException()
    {
        // Arrange
        var filePath = CreateTempFlagFile("");
        var core = new FlagdCore();
        var resolver = new FileBasedResolver(_logger, filePath, core,
            waitForFileReadyInterval: TimeSpan.FromSeconds(5));

        // Act & Assert
        await Assert.ThrowsAsync<ParseErrorException>(() => resolver.Init());

        await resolver.Shutdown();
    }

    [Fact]
    public async Task ResolveBooleanValueAsync_WithValidFlag_ReturnsCorrectValue()
    {
        // Arrange
        var filePath = CreateTempFlagFile(Utils.validFlagConfig);
        var core = new FlagdCore();
        var resolver = new FileBasedResolver(_logger, filePath, core,
            waitForFileReadyInterval: TimeSpan.FromSeconds(5));
        await resolver.Init();

        // Act
        var result = await resolver.ResolveBooleanValueAsync("validFlag", false);

        // Assert
        Assert.True(result.Value);

        await resolver.Shutdown();
    }

    [Fact]
    public async Task ResolveStringValueAsync_WithValidFlag_ReturnsCorrectValue()
    {
        // Arrange
        var filePath = CreateTempFlagFile(Utils.flags);
        var core = new FlagdCore();
        var resolver = new FileBasedResolver(_logger, filePath, core,
            waitForFileReadyInterval: TimeSpan.FromSeconds(5));
        await resolver.Init();

        // Act
        var result = await resolver.ResolveStringValueAsync("staticStringFlag", "default");

        // Assert
        Assert.Equal("#CC0000", result.Value);

        await resolver.Shutdown();
    }

    [Fact]
    public async Task ResolveIntegerValueAsync_WithValidFlag_ReturnsCorrectValue()
    {
        // Arrange
        var filePath = CreateTempFlagFile(Utils.flags);
        var core = new FlagdCore();
        var resolver = new FileBasedResolver(_logger, filePath, core,
            waitForFileReadyInterval: TimeSpan.FromSeconds(5));
        await resolver.Init();

        // Act
        var result = await resolver.ResolveIntegerValueAsync("staticIntFlag", 0);

        // Assert
        Assert.Equal(1, result.Value);

        await resolver.Shutdown();
    }

    [Fact]
    public async Task ResolveDoubleValueAsync_WithValidFlag_ReturnsCorrectValue()
    {
        // Arrange
        var filePath = CreateTempFlagFile(Utils.flags);
        var core = new FlagdCore();
        var resolver = new FileBasedResolver(_logger, filePath, core,
            waitForFileReadyInterval: TimeSpan.FromSeconds(5));
        await resolver.Init();

        // Act
        var result = await resolver.ResolveDoubleValueAsync("staticFloatFlag", 0.0);

        // Assert
        Assert.Equal(1.0, result.Value);

        await resolver.Shutdown();
    }

    [Fact]
    public async Task ResolveStructureValueAsync_WithValidFlag_ReturnsCorrectValue()
    {
        // Arrange
        var filePath = CreateTempFlagFile(Utils.flags);
        var core = new FlagdCore();
        var resolver = new FileBasedResolver(_logger, filePath, core,
            waitForFileReadyInterval: TimeSpan.FromSeconds(5));
        await resolver.Init();

        // Act
        var result = await resolver.ResolveStructureValueAsync("staticObjectFlag", null);

        // Assert
        Assert.NotNull(result.Value);
        Assert.Equal(123, result.Value.AsStructure["abc"].AsInteger);

        await resolver.Shutdown();
    }

    [Fact]
    public async Task ResolveBooleanValueAsync_WithUnknownFlag_ThrowsFeatureProviderException()
    {
        // Arrange
        var filePath = CreateTempFlagFile(Utils.validFlagConfig);
        var core = new FlagdCore();
        var resolver = new FileBasedResolver(_logger, filePath, core,
            waitForFileReadyInterval: TimeSpan.FromSeconds(5));
        await resolver.Init();

        // Act & Assert
        await Assert.ThrowsAsync<FeatureProviderException>(
            () => resolver.ResolveBooleanValueAsync("unknownFlag", false));

        await resolver.Shutdown();
    }

    [Fact]
    public async Task FileChange_WithMtimeWatcher_RaisesProviderConfigurationChangedEvent()
    {
        // Arrange
        var filePath = CreateTempFlagFile(Utils.validFlagConfig);
        var core = new FlagdCore();
        var resolver = new FileBasedResolver(_logger, filePath, core,
            useHashFileChangeDetection: false,
            waitForFileReadyInterval: TimeSpan.FromSeconds(5),
            fileChangePollingInterval: TimeSpan.FromMilliseconds(200));

        FlagdProviderEvent configChangedEvent = null;
        resolver.ProviderEvent += (sender, evt) =>
        {
            if (evt.EventType == ProviderEventTypes.ProviderConfigurationChanged)
                configChangedEvent = evt;
        };

        await resolver.Init();

        // Act - modify the file
        var updatedConfig = @"{
            ""flags"": {
                ""newFlag"": {
                    ""state"": ""ENABLED"",
                    ""variants"": { ""on"": true, ""off"": false },
                    ""defaultVariant"": ""on""
                }
            }
        }";
        System.IO.File.WriteAllText(filePath, updatedConfig);

        // Assert - wait for the modification-time watcher to detect the change
        await Utils.AssertUntilAsync(async (ct) =>
        {
            Assert.NotNull(configChangedEvent);
            Assert.Equal(ProviderEventTypes.ProviderConfigurationChanged, configChangedEvent.EventType);
            Assert.Contains("newFlag", configChangedEvent.FlagsChanged);
            await Task.CompletedTask;
        }, timeoutMillis: 5000);

        await resolver.Shutdown();
    }

    [Fact]
    public async Task FileChange_ReportsOnlyChangedFlagKeys()
    {
        // Arrange
        var initialConfig = @"{
            ""flags"": {
                ""changedFlag"": {
                    ""state"": ""ENABLED"",
                    ""variants"": { ""on"": true, ""off"": false },
                    ""defaultVariant"": ""on""
                },
                ""unchangedFlag"": {
                    ""state"": ""ENABLED"",
                    ""variants"": { ""on"": true, ""off"": false },
                    ""defaultVariant"": ""on""
                }
            }
        }";
        var filePath = CreateTempFlagFile(initialConfig);
        var core = new FlagdCore();
        var resolver = new FileBasedResolver(_logger, filePath, core,
            useHashFileChangeDetection: false,
            waitForFileReadyInterval: TimeSpan.FromSeconds(5),
            fileChangePollingInterval: TimeSpan.FromMilliseconds(200));

        FlagdProviderEvent configChangedEvent = null;
        resolver.ProviderEvent += (sender, evt) =>
        {
            if (evt.EventType == ProviderEventTypes.ProviderConfigurationChanged)
                configChangedEvent = evt;
        };

        await resolver.Init();

        // Act - change the default variant of one flag only
        var updatedConfig = @"{
            ""flags"": {
                ""changedFlag"": {
                    ""state"": ""ENABLED"",
                    ""variants"": { ""on"": true, ""off"": false },
                    ""defaultVariant"": ""off""
                },
                ""unchangedFlag"": {
                    ""state"": ""ENABLED"",
                    ""variants"": { ""on"": true, ""off"": false },
                    ""defaultVariant"": ""on""
                }
            }
        }";
        System.IO.File.WriteAllText(filePath, updatedConfig);

        // Assert
        await Utils.AssertUntilAsync(async (ct) =>
        {
            Assert.NotNull(configChangedEvent);
            Assert.Contains("changedFlag", configChangedEvent.FlagsChanged);
            Assert.DoesNotContain("unchangedFlag", configChangedEvent.FlagsChanged);
            await Task.CompletedTask;
        }, timeoutMillis: 5000);

        await resolver.Shutdown();
    }

    [Fact]
    public async Task FileChange_WithHashWatcher_RaisesProviderConfigurationChangedEvent()
    {
        // Arrange
        var filePath = CreateTempFlagFile(Utils.validFlagConfig);
        var core = new FlagdCore();
        var resolver = new FileBasedResolver(_logger, filePath, core,
            useHashFileChangeDetection: true,
            waitForFileReadyInterval: TimeSpan.FromSeconds(5),
            fileChangePollingInterval: TimeSpan.FromMilliseconds(200));

        FlagdProviderEvent configChangedEvent = null;
        resolver.ProviderEvent += (sender, evt) =>
        {
            if (evt.EventType == ProviderEventTypes.ProviderConfigurationChanged)
                configChangedEvent = evt;
        };

        await resolver.Init();

        // Act - modify the file
        var updatedConfig = @"{
            ""flags"": {
                ""hashDetectedFlag"": {
                    ""state"": ""ENABLED"",
                    ""variants"": { ""on"": true, ""off"": false },
                    ""defaultVariant"": ""on""
                }
            }
        }";
        System.IO.File.WriteAllText(filePath, updatedConfig);

        // Assert - wait for hash-based change detection
        await Utils.AssertUntilAsync(async (ct) =>
        {
            Assert.NotNull(configChangedEvent);
            Assert.Equal(ProviderEventTypes.ProviderConfigurationChanged, configChangedEvent.EventType);
            Assert.Contains("hashDetectedFlag", configChangedEvent.FlagsChanged);
            await Task.CompletedTask;
        }, timeoutMillis: 5000);

        await resolver.Shutdown();
    }

    [Fact]
    public async Task Shutdown_DisposesCleanly()
    {
        // Arrange
        var filePath = CreateTempFlagFile(Utils.validFlagConfig);
        var core = new FlagdCore();
        var resolver = new FileBasedResolver(_logger, filePath, core,
            waitForFileReadyInterval: TimeSpan.FromSeconds(5));
        await resolver.Init();

        // Act & Assert - should not throw
        await resolver.Shutdown();
    }

    [Fact]
    public async Task Shutdown_WithoutInit_DoesNotThrow()
    {
        // Arrange
        var filePath = CreateTempFlagFile(Utils.validFlagConfig);
        var core = new FlagdCore();
        var resolver = new FileBasedResolver(_logger, filePath, core,
            waitForFileReadyInterval: TimeSpan.FromSeconds(5));

        // Act & Assert - should not throw
        await resolver.Shutdown();
    }
}
