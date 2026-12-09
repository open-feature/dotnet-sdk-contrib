# flagd .NET evaluator testkit

A conformance suite for implementations of `IFlagdEvaluator` from
[OpenFeature.Providers.Flagd.Api](https://www.nuget.org/packages/OpenFeature.Providers.Flagd.Api). It runs the
[flagd-testbed](https://github.com/open-feature/flagd-testbed) evaluator Gherkin features against an evaluator you
create.

It is the .NET counterpart of the Java
[`flagd-api-testkit`](https://github.com/open-feature/java-sdk-contrib/tree/main/tools/flagd-api-testkit) and of the
Go `github.com/open-feature/flagd/api-testkit` module.

> **Experimental:** this API may change in future versions.

## What it contains

- The flagd-testbed's `evaluator/gherkin/*.feature` and `evaluator/flags/*.json`, embedded in the assembly. They are
  taken from the flagd-testbed release in `FlagdEvaluatorTestkit.TestbedVersion`, so you need no submodule.
- The step definitions, matching those of the Java and Go testkits.
- No dependency on a test framework: every scenario is a `TestkitScenario` whose `Run` method throws a
  `TestkitAssertionException` when a step fails. Gherkin is parsed with the
  [Cucumber Gherkin parser](https://www.nuget.org/packages/Gherkin) when the testkit is first used.

## Install

```shell
dotnet add package OpenFeature.Providers.Flagd.Api.Testkit
```

## Usage

With xUnit, one data-driven test runs every scenario as its own test case:

```csharp
using OpenFeature.Providers.Flagd.Api;
using OpenFeature.Providers.Flagd.Api.Testkit;

public class MyEvaluatorConformanceTest
{
    public static IEnumerable<object[]> Scenarios() => FlagdEvaluatorTestkit.ScenarioData();

    [Theory]
    [MemberData(nameof(Scenarios))]
    public void Conforms(string scenario) =>
        FlagdEvaluatorTestkit.GetScenario(scenario).Run(flags =>
        {
            IFlagdEvaluator evaluator = new MyEvaluator();
            evaluator.SetConfigurations(flags);
            return evaluator;
        });
}
```

`ScenarioData` returns one row with the scenario id per scenario, which also works for NUnit `TestCaseSource` and
MSTest `DynamicData`. The factory gets the flag configuration of the scenario's feature and returns an evaluator
loaded with it; it is called once per scenario.

### Excluding scenarios

Pass tags (with or without `@`) to leave scenarios out, for example the fractional bucketing algorithm your evaluator
does not implement:

```csharp
FlagdEvaluatorTestkit.ScenarioData("fractional-v1", "fractional-v2");
```

Scenarios tagged `@large-integers` are always left out (see `FlagdEvaluatorTestkit.UnsupportedTags`): they resolve an
integer beyond 32 bits, which `IFlagdEvaluator.ResolveInteger` cannot return. `FlagdEvaluatorTestkit.AllScenarios`
still lists them.

### Flag configurations

Each feature is run against `evaluator/flags/<name>-flags.json` if the testbed has one for `<name>.feature` (for
example `jsonlogic-operators-flags.json`), and against `evaluator/flags/testkit-flags.json` otherwise. The files are not
merged, because a flag may exist in one and be expected to be missing in another. `FlagdEvaluatorTestkit.FlagsFor`
returns the configuration of a feature.

### How results are checked

The testkit checks what the OpenFeature SDK would return to the caller. A `FeatureProviderException` thrown by the
evaluator, or a `ResolutionDetails<T>` with an `ErrorType`, resolves to the caller's default value with reason `ERROR`
and the error code of the `ErrorType` (for example `FLAG_NOT_FOUND`). Any other exception counts as `GENERAL`.

## Development

The features and flags come from the `flagd-testbed` submodule of this directory, pinned to a flagd-testbed release in
`.gitmodules`; the build embeds them. After cloning:

```shell
git submodule update --init src/OpenFeature.Providers.Flagd.Api.Testkit/flagd-testbed
```

The repository runs the testkit against `FlagdCore` in `test/OpenFeature.Providers.Flagd.Core.Test`.
