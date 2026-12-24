# Changelog

## [2.1.0](https://github.com/open-feature/dotnet-sdk-contrib/compare/OpenFeature.Providers.Flagd.Core-v2.0.3...OpenFeature.Providers.Flagd.Core-v2.1.0) (2026-12-24)


### `resolve` targeting operator

This release adds support for `resolve`, a terminal targeting operator: wherever a rule would return a variant name, it can return `resolve` instead, ending evaluation with that variant plus a custom reason and metadata ([ADR](https://github.com/open-feature/flagd/blob/main/docs/architecture-decisions/targeting-variant-metadata.md)).

Currently every rule-driven result reports `TARGETING_MATCH`, so consumers can't tell which branch of a rule fired, or why. With `resolve`, each branch can say so, e.g. reason `BETA_TESTER` with `details: "internal beta list"`.

> [!IMPORTANT]
> Upgrade flagd and all in-process providers before using `resolve` in flag configurations. Older versions don't support it, and fail to evaluate flags that use it.

See [flagd/#2090](https://github.com/open-feature/flagd/issues/2090) for the supported versions.

### 🐛 Bug Fixes

* **flagd:** bump vulnerable System.Text.Json and Microsoft.Bcl.Cryptography ([#800](https://github.com/open-feature/dotnet-sdk-contrib/issues/800)) ([e493052](https://github.com/open-feature/dotnet-sdk-contrib/commit/e493052f0f0f7c4bf119013daa78acd2171b1242))


### ✨ New Features

* **flagd:** add resolve operator ([#782](https://github.com/open-feature/dotnet-sdk-contrib/issues/782)) ([f30d1b9](https://github.com/open-feature/dotnet-sdk-contrib/commit/f30d1b9a5fbb2e7e9b8197b89d8cc8778ce5d58f))

## [2.0.3](https://github.com/open-feature/dotnet-sdk-contrib/compare/OpenFeature.Providers.Flagd.Core-v2.0.2...OpenFeature.Providers.Flagd.Core-v2.0.3) (2026-11-24)


### 🐛 Bug Fixes

* **flagd:** pin json-everything deps to MIT-licensed versions ([#785](https://github.com/open-feature/dotnet-sdk-contrib/issues/785)) ([90f27de](https://github.com/open-feature/dotnet-sdk-contrib/commit/90f27de82d74129947a4e4fa028701bed3fc4de4))

## [2.0.2](https://github.com/open-feature/dotnet-sdk-contrib/compare/OpenFeature.Providers.Flagd.Core-v2.0.1...OpenFeature.Providers.Flagd.Core-v2.0.2) (2026-11-17)


### 🐛 Bug Fixes

* **security:** evaluate fractional buckets only once ([20d703a](https://github.com/open-feature/dotnet-sdk-contrib/commit/20d703a92191839adeec15a3be3ffc83a247936c))

## [2.0.1](https://github.com/open-feature/dotnet-sdk-contrib/compare/OpenFeature.Providers.Flagd.Core-v2.0.0...OpenFeature.Providers.Flagd.Core-v2.0.1) (2026-11-11)


### 🐛 Bug Fixes

* **flagd:** support arrays, nulls and fractional numbers in object flag values ([#764](https://github.com/open-feature/dotnet-sdk-contrib/issues/764)) ([3e2c912](https://github.com/open-feature/dotnet-sdk-contrib/commit/3e2c912e01f9327bb4af4a0f3710698d02e21569))
* **security:** update dependency system.formats.cbor to 8.0.2 [security] ([#775](https://github.com/open-feature/dotnet-sdk-contrib/issues/775)) ([7814e00](https://github.com/open-feature/dotnet-sdk-contrib/commit/7814e004a962ecddc22c331bcb0bf65e723dc705))

## [2.0.0](https://github.com/open-feature/dotnet-sdk-contrib/compare/OpenFeature.Providers.Flagd.Core-v1.0.0...OpenFeature.Providers.Flagd.Core-v2.0.0) (2026-10-15)


### ⚠ BREAKING CHANGES

* bucket on any context type; (fractional re-assignment) ([#748](https://github.com/open-feature/dotnet-sdk-contrib/issues/748))

### ✨ New Features

* bucket on any context type; (fractional re-assignment) ([#748](https://github.com/open-feature/dotnet-sdk-contrib/issues/748)) ([dc88359](https://github.com/open-feature/dotnet-sdk-contrib/commit/dc88359c603d8c2e198ffb2c6ba193c1a4e6ad96))

## [1.0.0](https://github.com/open-feature/dotnet-sdk-contrib/compare/OpenFeature.Providers.Flagd.Core-v0.1.0...OpenFeature.Providers.Flagd.Core-v1.0.0) (2026-10-05)


### ✨ New Features

* **flagd:** Move flagd core into discrete package to match others. ([#750](https://github.com/open-feature/dotnet-sdk-contrib/issues/750)) ([d07a33b](https://github.com/open-feature/dotnet-sdk-contrib/commit/d07a33b9f46f3969acb02b7ca6fc1cca62869806))
