using System;
using System.Linq;
using System.Reflection;
using OpenFeature.Providers.Flagd.Core;
using Xunit;

namespace OpenFeature.Providers.Flagd.Api.Test;

public class FlagdEvaluatorTest
{
    [Fact]
    public void FlagdCore_ImplementsIFlagdEvaluator()
    {
        Assert.True(typeof(IFlagdEvaluator).IsAssignableFrom(typeof(FlagdCore)));
    }

    [Fact]
    public void IFlagdEvaluator_CoversThePublicMethodsOfFlagdCore()
    {
        var interfaceMethods = typeof(IFlagdEvaluator).GetMethods().Select(Signature).ToList();
        var coreMethods = typeof(FlagdCore)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Select(Signature)
            .ToList();

        Assert.Equal(coreMethods.OrderBy(m => m, StringComparer.Ordinal), interfaceMethods.OrderBy(m => m, StringComparer.Ordinal));
    }

    [Fact]
    public void IFlagdEvaluator_LivesInTheApiAssembly()
    {
        var assembly = typeof(IFlagdEvaluator).Assembly.GetName();

        Assert.Equal("OpenFeature.Providers.Flagd.Api", assembly.Name);
        Assert.Equal("OpenFeature.Providers.Flagd.Api", typeof(IFlagdEvaluator).Namespace);
    }

    private static string Signature(MethodInfo method)
    {
        var parameters = method.GetParameters()
            .Select(p => p.HasDefaultValue ? $"{p.ParameterType} = {p.DefaultValue ?? "null"}" : p.ParameterType.ToString());
        return $"{method.ReturnType} {method.Name}({string.Join(", ", parameters)})";
    }
}
