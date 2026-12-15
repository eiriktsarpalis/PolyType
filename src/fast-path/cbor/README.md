# PolyType.FastPathCbor

A **proof of concept, not a production serializer or package**. Like
[`PolyType.FastPathJson`](../json), it uses the source-only
`PolyType.Roslyn` models to generate direct member access, construction, and
serialization traversal. Neither project references `PolyType.dll`, the built-in
shape generator, the fast JSON projects, or the example serializer.

| Project | Target | Role |
|---------|--------|------|
| `PolyType.FastPathCbor` | `net10.0` | Static contract, registration attributes, facade, tag validation |
| `PolyType.FastPathCbor.SourceGenerator` | `netstandard2.0` | Incremental parser, immutable symbol-free model, `SourceWriter` emitter |

Reference the runtime normally and the generator with `OutputItemType="Analyzer"`
and `ReferenceOutputAssembly="false"`.

```csharp
using PolyType.FastPathCbor;

[GenerateCbor]
public partial record Person(string Name, int Age);

[GenerateCborFor<List<Person>>]
public partial struct CborWitness;

// At a call site:
byte[] bytes = FastPathCborSerializer.Serialize(new Person("Ada", 37));
Person? person = FastPathCborSerializer.Deserialize<Person>(bytes);
byte[] people = FastPathCborSerializer.Serialize<List<Person>, CborWitness>([person!]);
```

`ICborSerializable<T>` has static `Write(CborWriter, T?)` and `Read(CborReader)`
operations. The facade also accepts caller-owned readers and writers for nesting
inside larger documents. Memory-based deserialization rejects trailing data.
The `byte[]` and memory-based facade overloads reuse a per-thread `CborWriter` and
`CborReader`. Generated readers match property keys against UTF-8 literals without
allocating strings, and count down definite-length containers instead of peeking
for end markers.

## Semantics and scope

The wire representation follows `PolyType.Examples.CborSerializer`: objects are
maps with text property keys, collections are arrays, dictionaries are maps with
typed CBOR keys, and `byte[]` is a byte string. Nulls, definite and indefinite
containers, unknown-property skipping, duplicate recognized-property/key
rejection, constructor defaults, required arguments, and omitted mutable-member
initializers are supported.

Supported scalars are booleans, integer and floating-point types (including
128-bit integers and `Half`), decimal, char, string, `Rune`, `BigInteger`, GUID,
date/time types, URI, and Version. Tags and encodings match the example, including
tag 1002 with .NET GUID byte order, tag 37 for durations, and tagged null URIs.
The example's `DateTime` reader preserves the represented instant but can change
`DateTimeKind`; this prototype deliberately uses the same parsing behavior.
Int-backed enums without aliases use names for known values and integers for
unknown values, just like the example. Nullable values compose transitively.

The collection scope is deliberately limited to one-dimensional/jagged arrays,
`List<T>`, and `Dictionary<TKey,TValue>`. Objects must be concrete, with accessible
constructors and public properties/fields. Recursive closed graphs and nested
non-generic partial witnesses are supported. Optional init-only members must be
constructor-bound so omitted values retain their initializers.

`PropertyShape` names, order, ignore and requiredness, `ParameterShape` names and
requiredness, `ConstructorShape`, and `EnumMemberShape` names are understood
without requiring a runtime reference to PolyType. JSON annotations are ignored.
Other shape overrides, DataContract types, custom converters, polymorphism,
unions, open `object` dispatch, F# types, tuples, multidimensional arrays, and
other collection construction strategies are outside this POC. Unsupported
contracts report `FC0002`; invalid witness declarations report `FC0001`.

The runtime delegates CBOR validation and encoding to `System.Formats.Cbor`.
This is not a hardened untrusted-input reader: it does not add depth, input-size,
or collection-allocation limits beyond those of the underlying reader/writer.

Generated converter and witness filenames identify their types, for example
`FastPathCbor.Converters.List_PersonConverter.g.cs` and
`FastPathCbor.Witnesses.CborWitness.List_Person.g.cs`.
Generated-source snapshots can be refreshed in both configurations with
`dotnet msbuild tests/fast-path/cbor/PolyType.FastPathCbor.Tests.csproj -t:UpdateSnapshots`.

## Comparison

The benchmark harness runs nine payloads through all three CBOR implementations.
Setup checks byte-identical output, cross-reads, and complete object content,
normalizing date/time instants where needed. Serialization reuses each writer
and buffers; deserialization includes result construction and the facade's
per-thread reader reset. The
convenience API's final `byte[]` copy is not included in serialization timing.

See [CBOR performance documentation](../../../docs/docs/performance-cbor.md) for standalone CBOR results,
environment details, and chart regeneration commands:

```bash
dotnet run --file eng/generate-serializer-benchmark-charts.cs -- docs/images/performance-cbor/results.json \
  --target cbor --output docs/images/performance-cbor
```
