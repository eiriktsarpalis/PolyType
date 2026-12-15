# AGENTS.md

PolyType is a practical generic programming library for .NET. It provides a type model that describes the structure of .NET types, enabling the rapid development of high-performance libraries such as serializers, validators, parsers, and mappers. The type model can be populated either by a runtime **reflection provider** or by a **source generator** (for Native AOT and trimming support).

## Core Requirements

- **Any code you commit MUST compile, and new and existing tests related to the change MUST pass.**
- Make your best effort to verify changes build and pass tests before committing. If for any reason you were unable to build or test code changes, you MUST report that. You MUST NOT claim success unless all builds and tests pass.
- Do not finish a code change without building and running the relevant tests after your last edits. Do not simply assume that your changes fix test failures you see — actually build and run those tests again to confirm.
- Follow all code-formatting and naming conventions defined in [`.editorconfig`](.editorconfig).

## Building & Testing

```bash
dotnet build
dotnet test                        # add --framework net10.0 for fast single-TFM iteration
```

`dotnet test` is fine for quick feedback, but a full `make test` must pass before finalizing a change. The [`Makefile`](Makefile) defines every step CI enforces:

| Target | Description |
|--------|-------------|
| `make build` | Restore tools + NuGet packages, then build the solution |
| `make test-clr` | Run CLR tests with coverage, crash dumps, and hang dumps |
| `make test-aot` | Publish and run Native AOT smoke tests |
| `make test-source-package` | Pack PolyType.Roslyn and compile a standalone consumer using TypeDataModelGenerator |
| `make test` | Run CLR, AOT, and the source-package compilation smoke test (default target) |
| `make test-aot-size` | Publish the canonical AOT app and check its binary size against the committed per-RID baselines |
| `make pack` | Create NuGet packages |
| `make generate-docs` / `make serve-docs` | Build / serve the DocFX site (port 8080) |
| `make release [VERSION=x.y]` | Commit the version change, tag, push, and create a GitHub release using `version.json` or an explicit `VERSION` |

Test conventions:

- Add new type scenarios to **`PolyType.TestCases`** so they get coverage across every test configuration. Concretely, `yield return` a `TestCase.Create(value, ...)` with representative values for each new type from `TestTypes.GetTestCasesCore()`, which feeds the `MemberData` theories throughout the test suite.
- The **`ProviderUnderTest`** abstraction runs the same test logic against both the reflection and source-generated providers.
- Example-component suites provide sanity checks, not exhaustive specifications. Prefer shared `TestCases` theories and keep kind-specific corner-case tests to at most five per suite.
- Shared C# union and closed-class fixtures run on every managed test target; Native AOT smoke tests use a small independent fixture set. `PolyType.TestCases` supplies `UnionAttribute`, `IUnion`, and `IsClosedTypeAttribute` polyfills below .NET 11; newer targets use the framework contracts. Static interface factory tests retain runtime guards; System.Text.Json union comparisons use the .NET 11 shared framework.

## Coding Conventions

In addition to the rules enforced by `.editorconfig`, you SHOULD:

- Prefer file-scoped namespace declarations.
- Use `is null` or `is not null` instead of `== null` or `!= null`.
- Use `nameof` instead of string literals when referring to member names.
- Use pattern matching and switch expressions wherever possible.
- Trust the C# null annotations and don't add null checks when the type system says a value cannot be null.
- Prefer `?.` if applicable (e.g., `scope?.Dispose()`).
- Ensure that the final return statement of a method is on its own line.
- When adding new unit tests, prefer `[Theory]` with multiple data sources (like `[InlineData]` or `[MemberData]`) over multiple duplicative `[Fact]` methods.
- Do not emit "Arrange", "Act", or "Assert" comments in tests.
- Include XML documentation comments on new public APIs.
- For markdown (`.md`) files, ensure there is no trailing whitespace at the end of any line.

## Architecture

PolyType's type model is a small set of core abstractions populated by either provider. Key vocabulary:

- **Type shapes** — abstractions (`ITypeShape`, `IObjectTypeShape`, `IEnumerableTypeShape`, etc.) that describe a type's structure: properties, constructors, collection semantics, enum values, and more.
- **Visitor pattern** — `TypeShapeVisitor` traverses the model to build functionality generically over arbitrary types.
- **`IShapeable<T>`** — types advertise their own shape through this interface (typically via source generation).
- **Attributes** — `[GenerateShape]`, `[PropertyShape]`, `[ConstructorShape]`, etc. drive the source generator.

For deeper, scoped detail see the nested files: [`src/PolyType/AGENTS.md`](src/PolyType/AGENTS.md) (core library components) and [`src/PolyType.SourceGenerator/AGENTS.md`](src/PolyType.SourceGenerator/AGENTS.md) (source generator architecture and incremental-safety rules).

## Project Layout

- **`.github/skills/`** — canonical agent skills, including `author-polytype-library` and `author-polytype-generator`. The `PolyType` and `PolyType.Roslyn` projects respectively pack those same `SKILL.md` files under `skills/<skill-name>/SKILL.md`; do not maintain duplicate copies in the project directories.
- **`src/`** — `PolyType` (core library: both providers, abstractions, attributes), `PolyType.Roslyn` (source-only package for general-purpose `ITypeSymbol` → model extraction, reusable by third-party generators), `PolyType.SourceGenerator` (built-in incremental generator), `PolyType.Examples` (reference serializers/binders/mappers built on PolyType), `PolyType.TestCases` (+ `.FSharp`, shared test types), and `Shared` (polyfills/helpers).
- **`src/fast-path/<format>/`** — `json` contains `PolyType.FastPathJson` (net10.0 static JSON serialization contract, facade, and reusable converter witnesses) and its netstandard2.0 `PolyType.FastPathJson.SourceGenerator`, which demonstrates direct code generation from `PolyType.Roslyn` models. `cbor` contains the corresponding `PolyType.FastPathCbor` contract/facade and `PolyType.FastPathCbor.SourceGenerator`. These un-packaged prototypes do not depend on PolyType runtime shapes; their curtailed scopes are documented in their READMEs.
- **`tests/`** — `PolyType.Tests` (main xUnit suite), `PolyType.Tests.NativeAOT` (AOT smoke tests, TUnit), `PolyType.SourceGenerator.UnitTests` (generator + snapshot tests), `PolyType.Roslyn.Tests`, `PolyType.Benchmarks` (BenchmarkDotNet; not a test project), and `SizeTrackingApp.AOT` (canonical .NET 11 JSON/configuration-binding app whose published size is tracked per-RID in `aot-size-baselines.json` via `make test-aot-size`).
- **`applications/`** — five Native AOT sample apps plus one reflection-based app.
- **`tests/fast-path/<format>/`** — `json` contains representative JSON compatibility and generator diagnostics/incrementality tests. `cbor` contains shared-fixture compatibility with both example providers, caller-owned reader/writer composition, malformed input, and generator diagnostics/incrementality tests. Both include generated-source snapshots under `Snapshots/{TFM}-{Configuration}`, refreshed with each project's `UpdateSnapshots` target. CBOR benchmark charts show all three CBOR implementations in adjacent serialization/deserialization panels.
- **`eng/AotSizeCheck/`** — internal CLI that backs `make test-aot-size`.
- **`eng/SourcePackageTests/`** — internal CLI that backs `make test-source-package`. It packs PolyType.Roslyn and compiles one isolated `netstandard2.0` consumer that constructs `TypeDataModelGenerator`. Successful runs remove their own temporary fixture directory; failed runs retain it under `artifacts/source-package-tests/`.

## Things to Avoid / Common Gotchas

- **Multi-targeting** — the core library targets net10.0/net472/netstandard2.0; watch for API availability differences across TFMs.
- **Strong naming** — assemblies under `src/` are signed with `OpenKey.snk`; test and build-tooling projects are not.
- **Versioning** — Nerdbank.GitVersioning (nbgv) manages versions from `version.json`; don't manually edit assembly versions.
- **Package validation** — runs against the **v1.0.0** baseline, so breaking public API changes will fail the build.
- **Roslyn source package** — package consumers need C# 14. Older target frameworks require compiler-support polyfills; PolySharp is recommended but is not a package dependency, and equivalent definitions are supported. The package supplies a Microsoft.CodeAnalysis.CSharp 3.11.0 baseline dependency; consumers can select a newer Roslyn version with a direct reference. `build/PolyType.Roslyn.targets` is intentionally non-transitive. The generators reuse it locally with `PolyTypeRoslynPublic=true`; the Roslyn project's public development assembly is retained for tests and DocFX but is not packaged.

## Keeping This Document Current

**Any change that invalidates something stated in an `AGENTS.md` file — root or nested — must update the affected file(s) as part of the same change.** Treat these files as living documentation: if you add, remove, or rename a project, component, or folder; change target frameworks; alter the build/test pipeline; or otherwise make a description here inaccurate, fix the corresponding `AGENTS.md` in the same commit/PR so it never drifts from the code.

This repository uses nested `AGENTS.md` files for subproject-specific guidance:

- [`src/PolyType/AGENTS.md`](src/PolyType/AGENTS.md) — core library structure and components.
- [`src/PolyType.SourceGenerator/AGENTS.md`](src/PolyType.SourceGenerator/AGENTS.md) — source generator architecture and incremental-safety rules.

Agents read the file closest to the code being edited, so keep scoped guidance in the nearest `AGENTS.md` and reserve this root file for repository-wide concerns.
