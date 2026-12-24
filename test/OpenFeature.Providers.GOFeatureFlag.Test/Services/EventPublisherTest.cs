using System;
using System.Threading.Tasks;
using OpenFeature.Providers.GOFeatureFlag.Api;
using OpenFeature.Providers.GOFeatureFlag.Models;
using OpenFeature.Providers.GOFeatureFlag.Services;
using OpenFeature.Providers.GOFeatureFlag.Test.Mocks;
using OpenFeature.Providers.GOFeatureFlag.Test.Utils;
using Xunit;

namespace OpenFeature.Providers.GOFeatureFlag.Test.Services;

public class EventPublisherTests
{
    private readonly GOFeatureFlagApi _apiMock;
    private readonly RelayProxyMock _mockHttp;
    private readonly GOFeatureFlagProviderOptions _options;

    public EventPublisherTests()
    {
        this._mockHttp = new RelayProxyMock();
        this._options = new GOFeatureFlagProviderOptions
        {
            Endpoint = RelayProxyMock.baseUrl,
            HttpMessageHandler = this._mockHttp.GetRelayProxyMock(""),
            FlushIntervalMs = TimeSpan.FromMilliseconds(100),
            EvaluationType = EvaluationType.Remote
        };
        this._apiMock = new GOFeatureFlagApi(this._options);
    }

    [Fact]
    public async Task StartAsync_ShouldStartPeriodicRunner()
    {
        var publisher = new EventPublisher(this._apiMock, this._options);
        await publisher.StartAsync();
        // No exception means success, as PeriodicAsyncRunner is internal
    }

    [Fact]
    public async Task StopAsync_ShouldStopPeriodicRunner()
    {
        var publisher = new EventPublisher(this._apiMock, this._options);
        await publisher.StartAsync();
        await publisher.StopAsync();
        // No exception means success
    }

    [Fact]
    public void AddEvent_ShouldAddEvent()
    {
        var publisher = new EventPublisher(this._apiMock, this._options);
        var eventMock = new FeatureEvent
        {
            CreationDate = 1750406145,
            ContextKind = "user",
            Key = "TEST",
            UserKey = "642e135a-1df9-4419-a3d3-3c42e0e67509",
            DefaultValue = false,
            Value = "toto",
            Variation = "on",
            Version = "1.0.0"
        };
        publisher.AddEvent(eventMock);
        // No exception means event was added
    }

    [Fact]
    public async Task PublishEventsAsync_ShouldSendEvents()
    {
        var publisher = new EventPublisher(this._apiMock, this.PublishOnEveryEventOptions());
        await publisher.StartAsync();
        var eventMock = new FeatureEvent
        {
            CreationDate = 1750406145,
            ContextKind = "user",
            Key = "TEST",
            UserKey = "642e135a-1df9-4419-a3d3-3c42e0e67509",
            DefaultValue = false,
            Value = "toto",
            Variation = "on",
            Version = "1.0.0"
        };
        publisher.AddEvent(eventMock);
        await this.WaitForRequestCountAsync(1);

        Assert.NotNull(this._mockHttp.LastRequest);
        Assert.NotNull(this._mockHttp.LastRequest.Content);
        var got = await this._mockHttp.LastRequest.Content.ReadAsStringAsync();
        var want =
            "{\"meta\": {},\"events\": [{\"kind\": \"feature\",\"defaultValue\": false,\"value\": \"toto\",\"variation\": \"on\",\"version\": \"1.0.0\",\"creationDate\": 1750406145,\"contextKind\": \"user\",\"key\": \"TEST\",\"userKey\": \"642e135a-1df9-4419-a3d3-3c42e0e67509\"}]}";
        AssertUtil.JsonEqual(want, got);
        await publisher.StopAsync();
    }

    [Fact]
    public async Task PublishEventsAsync_ShouldSendEventsMultipleTimes()
    {
        var publisher = new EventPublisher(this._apiMock, this.PublishOnEveryEventOptions());
        await publisher.StartAsync();
        var eventMock = new FeatureEvent
        {
            CreationDate = 1750406145,
            ContextKind = "user",
            Key = "TEST",
            UserKey = "642e135a-1df9-4419-a3d3-3c42e0e67509",
            DefaultValue = false,
            Value = "toto",
            Variation = "on",
            Version = "1.0.0"
        };
        publisher.AddEvent(eventMock);
        await this.WaitForRequestCountAsync(1);

        var got = await this._mockHttp.LastRequest.Content.ReadAsStringAsync();
        var want =
            "{\"meta\": {},\"events\": [{\"kind\": \"feature\",\"defaultValue\": false,\"value\": \"toto\",\"variation\": \"on\",\"version\": \"1.0.0\",\"creationDate\": 1750406145,\"contextKind\": \"user\",\"key\": \"TEST\",\"userKey\": \"642e135a-1df9-4419-a3d3-3c42e0e67509\"}]}";
        AssertUtil.JsonEqual(want, got);

        var eventMock2 = new FeatureEvent
        {
            CreationDate = 1750406147,
            ContextKind = "user",
            Key = "TEST",
            UserKey = "642e135a-1df9-4419-a3d3-3c42e0e67509",
            DefaultValue = false,
            Value = "second value",
            Variation = "on",
            Version = "1.0.0"
        };
        publisher.AddEvent(eventMock2);
        await this.WaitForRequestCountAsync(2);
        var got2 = await this._mockHttp.LastRequest.Content.ReadAsStringAsync();
        var want2 =
            "{\"meta\": {},\"events\": [{\"kind\": \"feature\",\"defaultValue\": false,\"value\": \"second value\",\"variation\": \"on\",\"version\": \"1.0.0\",\"creationDate\": 1750406147,\"contextKind\": \"user\",\"key\": \"TEST\",\"userKey\": \"642e135a-1df9-4419-a3d3-3c42e0e67509\"}]}";
        AssertUtil.JsonEqual(want2, got2);
        Assert.True(this._mockHttp.RequestCount >= 2,
            $"Expected at least 2 requests, but got {this._mockHttp.RequestCount}");
        await publisher.StopAsync();
    }

    [Fact]
    public async Task PublishEventsAsync_ShouldNotCallApiIfNoEventSubmitted()
    {
        var publisher = new EventPublisher(this._apiMock, this._options);
        await publisher.StartAsync();
        await Task.Delay(TimeSpan.FromMilliseconds(500));
        Assert.Equal(0, this._mockHttp.RequestCount);
        await publisher.StopAsync();
    }

    [Fact]
    public async Task PublishEventsAsync_ShouldSendEventsIfMaxPendingEventsReached()
    {
        var proxyMock = new RelayProxyMock();
        var handler = proxyMock.GetRelayProxyMock("");
        var options = new GOFeatureFlagProviderOptions
        {
            Endpoint = RelayProxyMock.baseUrl,
            HttpMessageHandler = handler,
            FlushIntervalMs = TimeSpan.FromMilliseconds(10000),
            MaxPendingEvents = 2,
            EvaluationType = EvaluationType.Remote
        };
        var api = new GOFeatureFlagApi(this._options);

        var publisher = new EventPublisher(api, options);
        await publisher.StartAsync();
        var eventMock1 = new FeatureEvent
        {
            CreationDate = 1750406145,
            ContextKind = "user",
            Key = "TEST",
            UserKey = "642e135a-1df9-4419-a3d3-3c42e0e67509",
            DefaultValue = false,
            Value = "toto",
            Variation = "on",
            Version = "1.0.0"
        };
        var eventMock2 = new FeatureEvent
        {
            CreationDate = 1750406147,
            ContextKind = "user",
            Key = "TEST",
            UserKey = "642e135a-1df9-4419-a3d3-3c42e0e67509",
            DefaultValue = false,
            Value = "toto",
            Variation = "on",
            Version = "1.0.0"
        };
        var eventMock3 = new FeatureEvent
        {
            CreationDate = 1750406149,
            ContextKind = "user",
            Key = "TEST",
            UserKey = "642e135a-1df9-4419-a3d3-3c42e0e67509",
            DefaultValue = false,
            Value = "toto",
            Variation = "on",
            Version = "1.0.0"
        };
        publisher.AddEvent(eventMock1);
        publisher.AddEvent(eventMock2);
        // we are adding delays to ensure the publisher has time to process the other events first
        await Task.Delay(TimeSpan.FromMilliseconds(50));
        publisher.AddEvent(eventMock3);

        var got = await this._mockHttp.LastRequest.Content.ReadAsStringAsync();
        await Task.Delay(TimeSpan.FromMilliseconds(500));
        var want =
            "{\n  \"meta\": {},\n  \"events\": [\n    {\n      \"kind\": \"feature\",\n      \"defaultValue\": false,\n      \"value\": \"toto\",\n      \"variation\": \"on\",\n      \"version\": \"1.0.0\",\n      \"creationDate\": 1750406145,\n      \"contextKind\": \"user\",\n      \"key\": \"TEST\",\n      \"userKey\": \"642e135a-1df9-4419-a3d3-3c42e0e67509\"\n    },\n    {\n      \"kind\": \"feature\",\n      \"defaultValue\": false,\n      \"value\": \"toto\",\n      \"variation\": \"on\",\n      \"version\": \"1.0.0\",\n      \"creationDate\": 1750406147,\n      \"contextKind\": \"user\",\n      \"key\": \"TEST\",\n      \"userKey\": \"642e135a-1df9-4419-a3d3-3c42e0e67509\"\n    }\n  ]\n}";
        AssertUtil.JsonEqual(want, got);
    }

    // MaxPendingEvents = 1 publishes inside AddEvent, so the test does not wait for the flush timer
    private GOFeatureFlagProviderOptions PublishOnEveryEventOptions() => new()
    {
        Endpoint = RelayProxyMock.baseUrl,
        HttpMessageHandler = this._options.HttpMessageHandler,
        FlushIntervalMs = TimeSpan.FromSeconds(10),
        MaxPendingEvents = 1,
        EvaluationType = EvaluationType.Remote
    };

    private async Task WaitForRequestCountAsync(int count)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (this._mockHttp.RequestCount < count && DateTime.UtcNow < deadline)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20));
        }

        Assert.True(this._mockHttp.RequestCount >= count,
            $"Expected at least {count} requests, but got {this._mockHttp.RequestCount}");
    }
}
