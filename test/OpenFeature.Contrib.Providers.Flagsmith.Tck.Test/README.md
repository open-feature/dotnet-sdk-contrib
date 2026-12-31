# Flagsmith provider conformance suite

Runs [OpenFeature.Tck](../../src/OpenFeature.Tck/README.md) against the Flagsmith provider, once with remote and once with local evaluation. It needs Docker:

```sh
dotnet test test/OpenFeature.Contrib.Providers.Flagsmith.Tck.Test -p:TCK=true --logger "console;verbosity=detailed"
```

The backend is [flagsmith-tck-testbed](https://github.com/Flagsmith/flagsmith-tck-testbed) `0.6.0`. Nothing talks to Flagsmith's hosted API.

The tested configuration is `UsingBooleanConfigValue = true`, where a boolean flag is its value. The default, where it is the flag's enabled state, is not covered.

Both suites fail on one basic scenario, a known deviation: a missing flag gives `GENERAL`, not `FLAG_NOT_FOUND`. The claims, and the reason for each capability left out, are in [FlagsmithProviderTckTest.cs](FlagsmithProviderTckTest.cs).
