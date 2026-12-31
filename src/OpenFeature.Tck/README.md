# OpenFeature Provider TCK (.NET)

A conformance suite for OpenFeature providers. It runs the canonical scenarios of the OpenFeature specification against your provider and says whether the provider conforms.

It is the .NET implementation of [Appendix F][appendix-f], which defines the scenarios, the flag set, the control API and the capabilities for every language. Anything not specific to .NET is explained there.

**Status:** experimental and not published yet. Expect breaking changes.

## Add your provider

One test method runs all scenarios. It works with every test framework; the examples use xUnit.

### A provider with a backend

```csharp
public class MyProviderTckTest
{
    [Fact]
    public void Conforms()
    {
        var backend = new ComposeControl("tck-backend/docker-compose.yaml");
        ProviderTck.Run(new ProviderTckOptions("my-provider", backend, () => new MyProvider(backend.Host, backend.Port(8013)))
        {
            CreateUnavailableProvider = () => new MyProvider("localhost", 9999),
            StartupTimeout = TimeSpan.FromMinutes(3), // includes pulling the images
            Capabilities = [Capability.Lifecycle, Capability.UnavailableInit, Capability.Object],
        });
    }
}
```

`Run` starts the backend once, creates a provider for each scenario and removes everything at the end. You need Docker, or Podman with `DOCKER_HOST` set to its socket.

The Compose file describes a backend that offers the [control API][control-api] on port 8080 and serves the [canonical flag set][flags]. Publish the ports without choosing the host ports:

```yaml
services:
  backend:
    image: ghcr.io/open-feature/flagd-testbed:v4.0.0-beta.5
    ports:
      - 8013
      - 8080
```

Keep the file in a folder of its own, because the whole folder is copied into a container, and copy it to the output folder of the test:

```xml
<None Include="tck-backend\docker-compose.yaml" CopyToOutputDirectory="PreserveNewest" />
```

If the backend already runs, use `HttpControl` with the address of its control API.

### A provider without a backend

It changes its flags in the process, with an `IBackendControl` of its own. `InMemoryControl` is the example:

```csharp
var control = new InMemoryControl();
ProviderTck.Run(new ProviderTckOptions("in-memory", control, control.CreateProvider)
{
    Capabilities = [Capability.Events, Capability.ConfigurationChange, Capability.Object],
});
```

`ProviderTck.CanonicalFlags` has the flag set as JSON, to read your flags from.

Your control also says how it changes the backend, and the output shows it: `BackendType.InProcess` if it changes the provider in this process, `Custom` for anything else. `Http` is only for the control API, which a provider that has a backend must use.

## Claim capabilities

Scenarios without a tag are the basics. They always run. The others run only if you claim all their capabilities, and **nothing is claimed by default**. One failing scenario of a claimed capability fails the run, so claim what the provider supports completely.

| Capability | Tag | The provider |
| --- | --- | --- |
| `Events` | `@events` | emits events; claim it with `ConfigurationChange` or `Stale` |
| `ConfigurationChange` | `@configuration-change` | notices a changed flag and says so |
| `Stale` | `@stale` | becomes stale when it loses its backend |
| `Lifecycle` | `@lifecycle` | has an initialization that reaches its backend |
| `UnavailableInit` | `@unavailable` | reports an error when the backend cannot be reached |
| `Reinitialization` | `@reinitialization` | can be initialized again after a shutdown |
| `Object` | `@object` | resolves structured values |
| `Variants` | `@variants` | names the variant |
| `DisabledFlags` | `@disabled-flags` | resolves a disabled flag to the caller's default |
| `Targeting` | `@targeting` | resolves differently for a matching context |
| `StandardReasons` | `@standard-reasons` | uses the standard reasons with their standard meanings |
| `StringTyping` | `@string-typing` | reports a mismatch for a boolean or integer flag requested as a string |
| `FullyTypedValues` | `@fully-typed-values` | does the same for float and structured flags |
| `NumericCoercion` | `@numeric-coercion` | converts between integer and float only without loss |

`@large-integers` cannot be claimed: an integer has 32 bits in the .NET SDK. `@caching` is reserved and has no scenarios.

If a **defect** keeps you from claiming a capability, or makes a basic scenario fail, say so with a `KnownDeviation`. It explains the result and never changes it.

## Read the result

`Run` returns only if the provider passed. Otherwise it throws, with the complete result in the message. It also writes one line per scenario and the result to the console:

```
tck [my-provider]: conformance PASSED, own tests none
  30 passed, 0 failed, 35 skipped, 0 did not run
  backend control: Http
  claimed: @lifecycle, @unavailable, @object
  not claimed: @events, @reinitialization, ...
  not expressible in .NET: @large-integers (an integer has 32 bits in the .NET SDK)
  skipped: gherkin/events.feature:28 Losing the backend ...: not claimed: @events @stale
```

- **FAILED:** a scenario that should have run failed or did not run. Each one is listed with its file, line and step.
- **NO RESULT:** the run could not start, for example because the backend did not, or because no scenario can test a claim. The test fails too.

After three scenarios in a row in which the provider did not get ready, the run stops and fails.

To debug, set `OnlyScenario` to a part of a scenario's line, such as `errors.feature:29`. Such a run never passes.

xUnit v3 hides the console in `dotnet test`. Pass `output.WriteLine` of its `ITestOutputHelper` as the second argument.

## Run it in CI

The library cannot see that it was not called: a test filter, `[Fact(Skip = "...")]` or a renamed test leaves the build green. So let CI look for the line, once per suite:

```sh
set -eo pipefail
dotnet test test/MyProvider.Tck.Test --logger "console;verbosity=detailed" \
  --blame-hang-timeout 10m --blame-hang-dump-type none -- RunConfiguration.TreatNoTestsAsError=true | tee tck.log
grep -F "tck [my-provider]: conformance PASSED" tck.log
```

Do not let the test tool repeat a failed run.

## Write a conformance report

Set `TCK_REPORT_DIR` and each suite writes two files, in the form of the specification's [report schema](https://github.com/open-feature/spec/pull/425):

- `<name>.json`: provider, SDK, TCK and spec revision, how the backend was driven, the claimed capabilities, `conformance` (`passed` or `failed`) and the known deviations.
- `<name>.ndjson`: the results as [Cucumber Messages](https://github.com/cucumber/messages), one for every scenario, skipped ones included with their reason.

```sh
TCK_REPORT_DIR="$PWD/reports" dotnet test test/MyProvider.Tck.Test
```

Use a complete path: a relative one starts at the folder the test runs in. Suites that share a directory need different names.

A run in which a scenario did not run, or that gave no result, writes no report and removes an earlier one. If the report cannot be written, the run fails.

## Options

| Option | Default | |
| --- | --- | --- |
| `CreateUnavailableProvider` | none | a provider that cannot reach its backend; needed for `UnavailableInit` |
| `Capabilities` | none | what the provider claims |
| `KnownDeviations` | none | defects that explain an unclaimed capability or a failure |
| `EventTimeout` | 12 s | how long to wait for an event |
| `ReadyTimeout` | 30 s | how long the provider may take to get ready, and the limit for any other single call |
| `StartupTimeout` | 60 s | how long the backend may take to start, pulling its images included |
| `OnlyScenario` | none | for debugging |

## Limits

- Appendix F also requires a way to add scenarios of your own. It is not there yet and follows in a later version. Until then the output says `own tests none`.
- An exception that a provider throws while the SDK shuts it down is not seen, because the SDK only logs it. The scenarios of `Lifecycle` call the shutdown directly and do see it.

## Development

`dotnet test test/OpenFeature.Tck.Test` tests the suite. It needs no containers.

The scenarios come from the `spec` submodule (`git submodule update --init spec`) and are embedded. After moving the submodule, run the tests: the messages name the new digest and commit for `Assets.cs`. A capability this library does not know gives no result until it is added to `Capability.cs`.

[appendix-f]: https://github.com/open-feature/spec/blob/main/specification/appendix-f-provider-conformance.md
[control-api]: https://github.com/open-feature/spec/blob/main/specification/assets/provider-tck/openapi/control-api.yaml
[flags]: https://github.com/open-feature/spec/blob/main/specification/assets/provider-tck/flags/canonical-flags.json
