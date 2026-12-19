#if NETCOREAPP
using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using OpenFeature.Constant;
using OpenFeature.Model;
using OpenFeature.Providers.GOFeatureFlag.Api;
using OpenFeature.Providers.GOFeatureFlag.Evaluator;
using OpenFeature.Providers.GOFeatureFlag.Models;
using OpenFeature.Providers.GOFeatureFlag.Test.Mocks;
using Xunit;

namespace OpenFeature.Providers.GOFeatureFlag.Test.Evaluator;

public class InProcessEvaluatorTest
{
    [Fact]
    public async Task InitializeAsync_ShouldNotEmitConfigurationChanged_ButLaterUpdateShould()
    {
        var mockHttp = new RelayProxyMock();
        var options = new GOFeatureFlagProviderOptions
        {
            HttpMessageHandler = mockHttp.GetRelayProxyMock("CHANGE_CONFIG"),
            Endpoint = RelayProxyMock.baseUrl,
            EvaluationType = EvaluationType.InProcess,
            FlagChangePollingIntervalMs = TimeSpan.FromMilliseconds(50)
        };
        var channel = Channel.CreateUnbounded<object>();
        var evaluator = new InProcessEvaluator(new GOFeatureFlagApi(options), options, channel, new Metadata("test"));
        try
        {
            // InitializeAsync awaits the first load, so an event from it would already be in the channel
            await evaluator.InitializeAsync();
            Assert.False(channel.Reader.TryRead(out _));

            mockHttp.UpdateConfigurationMock("CHANGE_CONFIG");
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var evt = await channel.Reader.ReadAsync(cts.Token);

            var payload = Assert.IsType<ProviderEventPayload>(evt);
            Assert.Equal(ProviderEventTypes.ProviderConfigurationChanged, payload.Type);
        }
        finally
        {
            await evaluator.DisposeAsync();
        }
    }
}
#endif
