# MessagePack examples and benchmarks

The shape-based implementation in `PolyType.Examples` builds and caches typed converters from `ITypeShape<T>`. The standalone fast path uses `PolyType.Roslyn` at build time and emits typed calls to the same MessagePack-CSharp v4 buffer/token APIs. It pre-encodes object map headers and keys, batches them with bounded-size scalar tokens, and reuses shared empty arrays on reads. It does not use PolyType runtime shapes or MessagePack-CSharp formatters. Both examples target .NET 10 or later.

Objects are always string-keyed maps. The examples write defaults and nulls, match object keys as UTF-8, and skip unknown fields. Collection sequences use MessagePack arrays; `byte[]` uses binary. The fast path uses `JsonPropertyName` on properties when present; configure shape-based names separately via `PropertyShape`. The shared subset includes primitive scalars, numeric enums, nullable values, mutable DTOs, constructor-bound DTOs, vectors, `List<T>`, and `Dictionary<TKey, TValue>`. The shape-based example additionally supports suitable shape-provided collection constructors and surrogate shapes. These are examples: no open polymorphism, custom extensions, rectangular arrays, or async/streaming support. The fast path rejects unsupported contracts at build time rather than falling back to reflection.

Use `MessagePackSerializer.CreateConverter<T>()` with a generated shape or supply a shape explicitly. For the fast path, register `typeof(T)` with `[GenerateMessagePackFor]` on a top-level partial class and pass that witness to `FastPathMessagePackSerializer.Serialize<T, TWitness>` and `Deserialize<T, TWitness>`.

Refresh the generated-source baselines with `dotnet msbuild tests/fast-path/messagepack/PolyType.FastPathMessagePack.Tests.csproj -t:UpdateSnapshots`.

## Benchmark methodology

See the [MessagePack performance page](../../../docs/docs/performance-messagepack.md) for the recorded results and shared chart generation command.

```sh
dotnet run -c Release --project tests/PolyType.Benchmarks -- --validate-messagepack
dotnet run -c Release --project tests/PolyType.Benchmarks -- --filter '*MessagePackBenchmark*'
```

- The suite starts with an integer and a string, followed by small, immutable and wide objects, nested graphs, arrays of objects and the JSON suite's same five independently loaded real-world CITM catalogs. The small POCO matches the [upstream map fixture](https://github.com/Cysharp/MessagePack-CSharp/blob/v4.1.1/sandbox/DisassembleBenchmark/NerdbankOfficialBenchmark.cs). The synthetic bulk case must exceed 2 MB. No object is serialized as an array.
- Cysharp 4.1.1 uses generated formatters and `DefaultAot`, preceded by its public `ArrayFormatterFactory<int>`. This replaces the vectorized primitive-array formatter with the standard per-element formatter for every `int[]`, including those nested inside the CITM graph. The suite checks that the override is selected. `int[]` is the only numeric primitive collection in these fixtures; binary-array workloads are excluded.
- Nerdbank.MessagePack 1.5.70-alpha is pinned because it supports the PolyType 2 API used here; it and the shape-based example use the same generated shape. Cysharp's published benchmark pins Nerdbank 1.4.82, so this is not a reproduction of its version matrix.
- Serialization returns an owned byte array through each library's public API, including its buffering and allocation costs. Both examples and Cysharp stage output in an uninitialized (`[SkipLocalsInit]`) 1 KiB stack scratch buffer backed by `ArrayPoolListWriteBuffer` for pooled overflow; Nerdbank uses its own strategy. The shape-based example's `IBufferWriter<byte>` overload stages the same way and copies the completed message to the caller's writer. Deserialization receives the same precomputed bytes and includes construction.
- Outside timed code, setup warms each path, compares the baseline wire data with the original model and all writers' outputs regardless of key order, and cross-deserializes every writer's output using each reader. Options and converter construction are not timed. `DotNetOptimized` formats are not enabled.

### Known differences from MessagePack-CSharp

- Cysharp's generated formatters reserve one region per run of fixed-size tokens with `GetReference` and write through `Unsafe.Add` and `UnsafeWrite*`, without bounds checks. Its v4.1.1 generator offers no option to disable this. The fast path emits the same batched layout through bounds-checked `GetSpan` and `TryWrite*` calls. Unchecked writes did not close the small-object array gap in an experiment. Instead, the fast path marks generated object writers `NoInlining`, as Cysharp does, to keep those writers out of collection loops. Scalar writers and readers are unchanged.
- Cysharp populates collection properties initialized by the object, such as `Dictionary<,> X { get; set; } = []`, whereas both examples replace them. This accounts for the CITM reads' 800 B/catalog difference in managed allocation.
- The shape-based example selects dedicated array and list converters when building the converter graph. It calls typed converter methods directly but still uses shape-provided accessors and per-member delegates for objects. The generated fast path can emit direct member access.
