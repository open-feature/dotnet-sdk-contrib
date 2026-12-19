using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NSubstitute;
using OpenFeature.Constant;
using OpenFeature.Model;
using OpenFeature.Providers.Flagd.Api;
using OpenFeature.Providers.Flagd.Core;
using OpenFeature.Providers.Flagd.Resolver.File;
using OpenFeature.Providers.Flagd.Resolver.InProcess;
using OpenFeature.Providers.Flagd.Resolver.Rpc;
using Xunit;

namespace OpenFeature.Providers.Flagd.Test;

public class CustomEvaluatorTest
{
    [Fact]
    public void FlagdCore_IsAnIFlagdEvaluator()
    {
        IFlagdEvaluator evaluator = new FlagdCore();

        Assert.NotNull(evaluator);
    }

    [Fact]
    public void Builder_WithoutEvaluator_LeavesTheFactoryUnset()
    {
        var config = FlagdConfig.Builder().Build();

        Assert.Null(config.EvaluatorFactory);
    }

    [Fact]
    public void Builder_WithEvaluator_SetsAFactoryReturningTheEvaluator()
    {
        var evaluator = Substitute.For<IFlagdEvaluator>();

        var config = FlagdConfig.Builder().WithEvaluator(evaluator).Build();

        Assert.Same(evaluator, config.EvaluatorFactory());
    }

    [Fact]
    public void Builder_WithEvaluatorFactory_SetsTheFactory()
    {
        Func<IFlagdEvaluator> factory = () => Substitute.For<IFlagdEvaluator>();

        var config = FlagdConfig.Builder().WithEvaluatorFactory(factory).Build();

        Assert.Same(factory, config.EvaluatorFactory);
    }

    [Fact]
    public void Builder_WithNullEvaluator_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => FlagdConfig.Builder().WithEvaluator(null));
        Assert.Throws<ArgumentNullException>(() => FlagdConfig.Builder().WithEvaluatorFactory(null));
    }

    [Fact]
    public async Task InProcess_UsesTheCustomEvaluator()
    {
        Utils.CleanEnvVars();
        var evaluator = Substitute.For<IFlagdEvaluator>();
        evaluator.ResolveBoolean("my-flag", false, Arg.Any<EvaluationContext>())
            .Returns(new ResolutionDetails<bool>("my-flag", true, variant: "on", reason: Reason.Static));
        var factoryCalls = 0;
        var config = FlagdConfig.Builder()
            .WithResolverType(ResolverType.IN_PROCESS)
            .WithEvaluatorFactory(() =>
            {
                factoryCalls++;
                return evaluator;
            })
            .Build();

        var provider = new FlagdProvider(config);
        var details = await provider.ResolveBooleanValueAsync("my-flag", false);

        Assert.IsType<InProcessResolver>(provider.GetResolver());
        Assert.Equal(1, factoryCalls);
        Assert.True(details.Value);
        Assert.Equal("on", details.Variant);
        evaluator.Received(1).ResolveBoolean("my-flag", false, Arg.Any<EvaluationContext>());
    }

    [Fact]
    public async Task File_UsesTheCustomEvaluator()
    {
        Utils.CleanEnvVars();
        var tempFile = Path.GetTempFileName();
        try
        {
            File.WriteAllText(tempFile, Utils.validFlagConfig);
            var evaluator = Substitute.For<IFlagdEvaluator>();
            evaluator.SetConfigurations(Arg.Any<string>()).Returns(new List<string> { "my-flag" });
            evaluator.ResolveString("my-flag", "default", Arg.Any<EvaluationContext>())
                .Returns(new ResolutionDetails<string>("my-flag", "custom", variant: "custom", reason: Reason.Static));
            var config = FlagdConfig.Builder()
                .WithResolverType(ResolverType.FILE)
                .WithOfflineFlagSourcePath(tempFile)
                .WithEvaluator(evaluator)
                .Build();

            var provider = new FlagdProvider(config);
            await provider.InitializeAsync(EvaluationContext.Empty);
            try
            {
                var details = await provider.ResolveStringValueAsync("my-flag", "default");

                Assert.IsType<FileBasedResolver>(provider.GetResolver());
                Assert.Equal("custom", details.Value);
                await evaluator.Received(1).InitializeAsync(Arg.Any<CancellationToken>());
                evaluator.Received().SetConfigurations(Utils.validFlagConfig);
            }
            finally
            {
                await provider.ShutdownAsync();
            }
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void Rpc_IgnoresTheEvaluatorFactory()
    {
        Utils.CleanEnvVars();
        var factoryCalls = 0;
        var config = FlagdConfig.Builder()
            .WithResolverType(ResolverType.RPC)
            .WithEvaluatorFactory(() =>
            {
                factoryCalls++;
                return Substitute.For<IFlagdEvaluator>();
            })
            .Build();

        var provider = new FlagdProvider(config);

        Assert.IsType<RpcResolver>(provider.GetResolver());
        Assert.Equal(0, factoryCalls);
    }

    [Fact]
    public void EvaluatorFactoryReturningNull_Throws()
    {
        Utils.CleanEnvVars();
        var config = FlagdConfig.Builder()
            .WithResolverType(ResolverType.IN_PROCESS)
            .WithEvaluatorFactory(() => null)
            .Build();

        Assert.Throws<InvalidOperationException>(() => new FlagdProvider(config));
    }
}
