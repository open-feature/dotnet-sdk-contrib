# Changelog

## [0.1.8](https://github.com/open-feature/dotnet-sdk-contrib/compare/OpenFeature.Providers.Ofrep-v0.1.7...OpenFeature.Providers.Ofrep-v0.1.8) (2026-12-31)


### 🐛 Bug Fixes

* **ofrep:** report connection failures, 5xx and 429 as general errors ([#810](https://github.com/open-feature/dotnet-sdk-contrib/issues/810)) ([8efcc1b](https://github.com/open-feature/dotnet-sdk-contrib/commit/8efcc1b3eb107814746acce495434310e74251e5))

## [0.1.7](https://github.com/open-feature/dotnet-sdk-contrib/compare/OpenFeature.Providers.Ofrep-v0.1.6...OpenFeature.Providers.Ofrep-v0.1.7) (2026-10-11)


### 🐛 Bug Fixes

* **ofrep:** preserve path prefixes in base URLs ([#755](https://github.com/open-feature/dotnet-sdk-contrib/issues/755)) ([929c438](https://github.com/open-feature/dotnet-sdk-contrib/commit/929c4386533c438eef1713735c65fec093c64455))

## [0.1.6](https://github.com/open-feature/dotnet-sdk-contrib/compare/OpenFeature.Providers.Ofrep-v0.1.5...OpenFeature.Providers.Ofrep-v0.1.6) (2026-10-01)


### ✨ New Features

* **ofrep:** AOT compatibility ([#651](https://github.com/open-feature/dotnet-sdk-contrib/issues/651)) ([cbcfff8](https://github.com/open-feature/dotnet-sdk-contrib/commit/cbcfff8af94b8db98dfe6fd897dc05c2b2d86f7a))

## [0.1.5](https://github.com/open-feature/dotnet-sdk-contrib/compare/OpenFeature.Providers.Ofrep-v0.1.4...OpenFeature.Providers.Ofrep-v0.1.5) (2026-01-23)


### 🐛 Bug Fixes

* Fix bug ResolveStructureValueAsync failing with TypeMismatch ([#556](https://github.com/open-feature/dotnet-sdk-contrib/issues/556)) ([ff202b4](https://github.com/open-feature/dotnet-sdk-contrib/commit/ff202b47b2d2690adabb12d510071094fdb58b13))

## [0.1.4](https://github.com/open-feature/dotnet-sdk-contrib/compare/OpenFeature.Providers.Ofrep-v0.1.3...OpenFeature.Providers.Ofrep-v0.1.4) (2026-01-08)


### 🐛 Bug Fixes

* Add MetadataExtensions for converting metadata to primitive types ([#524](https://github.com/open-feature/dotnet-sdk-contrib/issues/524)) ([617c7de](https://github.com/open-feature/dotnet-sdk-contrib/commit/617c7de724db575f4aa099000493bbf04475a29d))


### ✨ New Features

* Add environment variable support for OFREP configuration ([#525](https://github.com/open-feature/dotnet-sdk-contrib/issues/525)) ([d5484f6](https://github.com/open-feature/dotnet-sdk-contrib/commit/d5484f692a686f0522c3f172fec03f694144aa39))
* Update Target Framework to include net10.0 ([#538](https://github.com/open-feature/dotnet-sdk-contrib/issues/538)) ([bb1304b](https://github.com/open-feature/dotnet-sdk-contrib/commit/bb1304bbf63e3ba60648c5293e9901add305d5c6))

## [0.1.3](https://github.com/open-feature/dotnet-sdk-contrib/compare/OpenFeature.Providers.Ofrep-v0.1.2...OpenFeature.Providers.Ofrep-v0.1.3) (2025-10-17)


### 🐛 Bug Fixes

* Update OpenFeature dependencies and remove unused lifecycle method ([#475](https://github.com/open-feature/dotnet-sdk-contrib/issues/475)) ([1b3af8d](https://github.com/open-feature/dotnet-sdk-contrib/commit/1b3af8da0a78aa3cee181bc44bd8d2a80515cacd))

## [0.1.2](https://github.com/open-feature/dotnet-sdk-contrib/compare/OpenFeature.Providers.Ofrep-v0.1.1...OpenFeature.Providers.Ofrep-v0.1.2) (2025-10-01)


### ✨ New Features

* Add Dependency Injection support ([#459](https://github.com/open-feature/dotnet-sdk-contrib/issues/459)) ([12d6775](https://github.com/open-feature/dotnet-sdk-contrib/commit/12d6775b6cab99a5753fbace7089bfd810def20c))
* Implement OFREP default evaluation response ([#468](https://github.com/open-feature/dotnet-sdk-contrib/issues/468)) ([670f1ca](https://github.com/open-feature/dotnet-sdk-contrib/commit/670f1caef8ddb6deee1ed134442212389cad08e2))


### 🔧 Refactoring

* change to use TimeProvider ([#466](https://github.com/open-feature/dotnet-sdk-contrib/issues/466)) ([ec12f2d](https://github.com/open-feature/dotnet-sdk-contrib/commit/ec12f2df1f5432785472bb7ea21547405db08dcd))

## [0.1.1](https://github.com/open-feature/dotnet-sdk-contrib/compare/OpenFeature.Providers.Ofrep-v0.1.0...OpenFeature.Providers.Ofrep-v0.1.1) (2025-07-03)


### 🐛 Bug Fixes

* Make STJ Conditional ([#435](https://github.com/open-feature/dotnet-sdk-contrib/issues/435)) ([a63d0ec](https://github.com/open-feature/dotnet-sdk-contrib/commit/a63d0ece23d0a21048ea9304770bac3c65780a1e))


### 📚 Documentation

* Ensure README.md is included as PackageReadmeFile in project configuration ([#438](https://github.com/open-feature/dotnet-sdk-contrib/issues/438)) ([f01e8e6](https://github.com/open-feature/dotnet-sdk-contrib/commit/f01e8e651b5c6d2a84a6a1bdb0754d408fbb38a5))

## [0.1.0](https://github.com/open-feature/dotnet-sdk-contrib/compare/OpenFeature.Providers.Ofrep-v0.0.1...OpenFeature.Providers.Ofrep-v0.1.0) (2025-06-24)


### ✨ New Features

* add OpenFeature Remote Evaluation Protocol (OFREP) Provider ([#428](https://github.com/open-feature/dotnet-sdk-contrib/issues/428)) ([aa44ff2](https://github.com/open-feature/dotnet-sdk-contrib/commit/aa44ff2ee3c8af3e0e715f6bac088a2a3cc70a37))
