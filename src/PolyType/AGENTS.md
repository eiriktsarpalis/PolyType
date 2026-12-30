# AGENTS.md — PolyType

Scoped guidance for working inside the core PolyType library. This complements the repository-root [`AGENTS.md`](../../AGENTS.md): the root rules still apply, and this file takes precedence for files under `src/PolyType/`.

## What This Project Is

`PolyType` is the core, packable runtime library and the single assembly that consumers reference. It defines the type-model abstractions, the attributes that drive source generation, the runtime reflection provider, and the runtime model types that the source generator targets. It targets **net10.0;net472;netstandard2.0** and is AOT-compatible on net10.0 and newer.

A few cross-cutting facts:

- The project references `PolyType.SourceGenerator` as an analyzer and packs that generator into the NuGet package (under `analyzers/dotnet/cs`), so installing PolyType brings the generator along.
- The package also includes `skills/author-polytype-library/SKILL.md`, packed directly from the canonical [repository skill](../../.github/skills/author-polytype-library/SKILL.md). Edit that source rather than creating a project-local copy.
- `IShapeable<T>` and other static-abstract-interface features only exist on **net10.0+** targets; guard such APIs accordingly when touching multi-targeted code.
- Package validation runs against the **v1.0.0** baseline, so avoid breaking public API changes. Include XML docs on new public APIs.
- Some helpers and polyfills are linked in from [`../Shared/`](../Shared); they are not defined in this project. Internal extension blocks in `Shared/Polyfills/` provide missing framework static members and properties while preserving framework API spelling at call sites.

## Project Structure

### The public type model — two namespaces, two audiences

The public abstractions are split across two namespaces, distinguished by **who consumes them**, not by which folder they live in. Both are "abstractions" conceptually; the difference is the intended caller.

#### `PolyType` namespace — end-user facing

These types live in the **root namespace** because they are consumed directly by *end users*: the developers who use a library built on PolyType and annotate their own types so that library can understand them. They are mostly defined in the top-level `*.cs` files:

- **Attributes** end users apply to their own types, honoured by both providers — `GenerateShapeAttribute`, `PropertyShapeAttribute`, `ConstructorShapeAttribute`, and friends.
- **Property skip configuration** — `PropertySkipCondition` and the invariant `IPropertySkipPolicy<TProperty>` interface, whose checks accept values by readonly reference.
- **Entry-point types**: `ITypeShape`, `ITypeShapeProvider`, `IShapeable<T>` (`IShapeableOfT.cs`), `TypeShapeKind`, and similar. (`TypeShapeRequirements` also belongs to this root namespace even though its file sits under `Abstractions/` — folder and namespace are not 1:1 here.)

#### `PolyType.Abstractions` namespace — library-author facing

These types live under `Abstractions/` and are meant to be consumed by *libraries that depend on PolyType* to build functionality generically over user-defined types — not by end users directly. This is the heart of the type model:

- **Shape interfaces** that describe a type's structure, one per `TypeShapeKind` — e.g. `IObjectTypeShape`, `IEnumerableTypeShape`, `IDictionaryTypeShape`, `IUnionTypeShape` — down to member-level shapes such as `IPropertyShape` and `IConstructorShape`.
- **`TypeShapeVisitor`** — the visitor a consuming library subclasses to build functionality generically over arbitrary types.
- **Supporting model types** — resolvers, extension helpers, collection-construction descriptors, and small primitives (`Unit`, `ParameterKind`, etc.).

Typed property shapes expose only a nullable skip policy, not the resolved enum. Unconfigured properties and `Never` both return `null`. Constructor parameters and member initializers inherit the associated property's policy; unrelated parameters do not. Open generic policy annotations are closed by unifying their `IPropertySkipPolicy<TProperty>` implementation with the property type, reusing the derived-type resolvers in both providers. Consumers apply checks after obtaining or decoding values and before validation or assignment; skipped required arguments remain unset.

The `DataMember.EmitDefaultValue` skip mapping is resolved alongside the other data-member property settings. A `PropertyShapeAttribute` annotation suppresses this mapping, even if it leaves skip settings unspecified.

> **The split is by audience, not folder.** End users interact with the `PolyType` namespace (mostly the attributes); libraries built on PolyType program against `PolyType.Abstractions`. Keep new APIs in the namespace that matches their intended consumer.

### `ReflectionProvider/`

The **runtime reflection-based provider**: `ReflectionTypeShapeProvider` uses `System.Reflection` to build shapes on the fly, with no build-time step. Where available it uses `Reflection.Emit`-based member accessors (under `MemberAccessors/`) for performance, falling back to plain reflection otherwise. These implementations are **not trimming- or AOT-safe** — they depend on unreferenced/dynamic code — so the source-generated provider is the path for those scenarios.

`ClosedTypeReflectionHelpers` reads compiler-provided `IsClosedTypeAttribute` metadata for opted-in closed-class hierarchies. It recursively expands closed branches in metadata order and validates terminal-case visibility using the shared `TypeVisibilityHelpers` comparison. Empty inferred hierarchies remain union shapes.

### `SourceGenModel/`

The runtime model types that source-generated code targets — not a provider itself, but the model a source-generated provider instantiates. The source generator (`src/PolyType.SourceGenerator/`) emits code that creates these types at compile time, underpinning the trimming- and AOT-safe path.

Built-in property skip policies have distinct classes with independent singletons in `Helpers/PropertySkipPolicies.cs`. Generated models reference the selected singleton directly; keep enum-based selection confined to the reflection provider so unused policies are not rooted by generated code.

> When changing the shape of generated code in the source generator, the `SourceGenModel/` types here usually need matching updates — the two evolve together.

### `Utilities/`

Cross-cutting runtime helpers for library authors building on PolyType:

- **`Caching/`** — `TypeCache`, `MultiProviderTypeCache`, and `TypeGenerationContext` cache generated results for ordinary shapes by CLR type, while evaluating `IsContextual` views without caching their results; `DelayedValue` / `IDelayedValueFactory` break cycles when resolving recursive type graphs.
- `AggregatingTypeShapeProvider` composes multiple providers; `ReflectionUtilities` holds shared reflection helpers.

### `Debugging/`

`DebuggerProxies.cs` — debugger display proxies that make the type model easier to inspect in the debugger.
