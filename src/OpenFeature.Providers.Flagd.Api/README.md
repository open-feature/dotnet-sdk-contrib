# flagd .NET evaluator API

> **This is not an OpenFeature provider.** It defines the interface between the
> [flagd provider](https://www.nuget.org/packages/OpenFeature.Providers.Flagd) and a flag evaluation engine.
> If you want to evaluate flags with flagd, use
> [OpenFeature.Providers.Flagd](https://www.nuget.org/packages/OpenFeature.Providers.Flagd); it installs this package
> automatically.

`IFlagdEvaluator` combines flag storage and flag evaluation in one abstraction: the provider's in-process and file
resolvers hand it every flagd flag configuration they receive, and resolve flags with it. The default implementation
is `FlagdCore` from [OpenFeature.Providers.Flagd.Core](https://www.nuget.org/packages/OpenFeature.Providers.Flagd.Core);
other engines, for example a WebAssembly evaluator, can implement the interface and be plugged into the provider.

It is the .NET counterpart of the Java
[`flagd-api`](https://github.com/open-feature/java-sdk-contrib/tree/main/tools/flagd-api) `Evaluator` interface and of
the Go [`github.com/open-feature/flagd/api`](https://github.com/open-feature/flagd/tree/main/api) `Evaluator`
interface. Like the Java interface, it uses the OpenFeature SDK types (`ResolutionDetails<T>`, `EvaluationContext`,
`Value`).

> **Experimental:** this interface may change in future versions.

## Requirements

- open-feature/dotnet-sdk v2.9.0 or later, below v3.0.0

## Install

```shell
dotnet add package OpenFeature.Providers.Flagd.Api
```

## The interface

```csharp
public interface IFlagdEvaluator
{
    Task InitializeAsync(CancellationToken cancellationToken = default);
    IReadOnlyList<string> SetConfigurations(string json);
    IReadOnlyList<string> GetFlagKeys();
    IReadOnlyDictionary<string, object> GetFlagSetMetadata();

    ResolutionDetails<bool> ResolveBoolean(string flagKey, bool defaultValue, EvaluationContext context = null);
    ResolutionDetails<string> ResolveString(string flagKey, string defaultValue, EvaluationContext context = null);
    ResolutionDetails<int> ResolveInteger(string flagKey, int defaultValue, EvaluationContext context = null);
    ResolutionDetails<double> ResolveDouble(string flagKey, double defaultValue, EvaluationContext context = null);
    ResolutionDetails<Value> ResolveStructure(string flagKey, Value defaultValue, EvaluationContext context = null);
}
```

- `InitializeAsync` is called once by the provider, before the first configuration.
- `SetConfigurations` replaces the flag configuration and returns the keys of the flags that were added, removed or
  changed; the provider emits `PROVIDER_CONFIGURATION_CHANGED` with them. It throws `ParseErrorException` for a
  configuration it cannot parse and keeps the previous one.
- The `Resolve*` methods return the provider's result directly. A disabled flag resolves to the caller's default value
  with reason `DISABLED`. Evaluation errors are thrown as `FeatureProviderException` with the `ErrorType`
  (`FlagNotFound`, `TypeMismatch`, `ParseError`, `General`).
- **No value.** When targeting selects no variant (no targeting, or a rule that returns `null`) and the flag has no
  default variant, the evaluator returns the caller's default value with no variant and reason `DEFAULT`, or the reason
  a `resolve` rule gives. As in the Java flagd-api, the evaluator receives the default value and produces that result
  itself. A rule that returns `null` for a flag that has a default variant resolves to that variant, with the same
  reason.
- **Metadata.** The result contains the flag set metadata, overridden by the flag's metadata, overridden by the
  metadata of a `resolve` rule (which cannot override `flagSetId` or `version`).
- Implementations must be safe for concurrent use: flags are resolved while new configurations are set.

## Using a custom evaluator with the flagd provider

```csharp
var config = FlagdConfig.Builder()
    .WithResolverType(ResolverType.IN_PROCESS)
    .WithEvaluatorFactory(() => new MyEvaluator())
    .Build();

await Api.Instance.SetProviderAsync(new FlagdProvider(config));
```

The option applies to the `IN_PROCESS` and `FILE` resolvers; without it, the provider uses `FlagdCore`.

## Testing an implementation

[OpenFeature.Providers.Flagd.Api.Testkit](https://www.nuget.org/packages/OpenFeature.Providers.Flagd.Api.Testkit) runs
the flagd-testbed's evaluator features against an `IFlagdEvaluator`.
