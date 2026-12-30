# MessagePack performance

This benchmark compares four serializers: PolyType fast path, the PolyType
shape-based example with generated shapes, Nerdbank.MessagePack 1.5.70-alpha,
and MessagePack-CSharp 4.1.1 with generated formatters. Both PolyType examples
use MessagePack-CSharp v4's tokenizers. The fast path is an unpackaged prototype.

All four serializers write objects as string-keyed maps. The benchmark excludes
binary arrays and uses Cysharp's element-by-element `int[]` formatter in place of
its vectorized formatter, including for arrays nested in the CITM graph.
Serialization includes the allocation of an owned byte array. Deserialization
consumes common precomputed input and includes object construction. Setup
checks the wire values and cross-reads every writer's output with every reader.

PolyType and Cysharp use the same 1 KiB stack scratch buffer and pooled overflow
for owned output. Cysharp's generated writers use unchecked writes for some
tokens; the PolyType fast path retains bounds checks and marks generated object
writers `NoInlining` to keep them out of collection loops.

## Reading the charts

Serialization is on the left and deserialization on the right. **PolyType fast
path is 1.00x** for each payload and operation. Lower is better. Labels show mean
elapsed time and managed allocation per operation; whiskers show one standard
error in either direction.

The [dataset](../images/performance-messagepack/results.json) contains **72
measurements** recorded on **December 15, 2026**. The run used BenchmarkDotNet
0.16.0-preview.2 on an Apple M4 Pro with .NET 11.0.1 and SDK 11.0.101, Release,
concurrent server GC, two launches, six warmup and twelve measurement iterations
per launch, targeting 100 ms per iteration. Process priority could not be
elevated; small differences should not be treated as reliable rankings.

PolyType fast path and MessagePack-CSharp serialized a single small POCO in
**15.3 ns vs 19.2 ns**, 256 small POCOs in **2.02 µs vs 2.14 µs**, and 8,192 wide
objects in **639 µs vs 619 µs**, respectively.

### Primitives

![MessagePack benchmarks for an integer and a short string.](../images/performance-messagepack/primitives.svg)

### Objects

![MessagePack benchmarks for small, immutable, and wide objects.](../images/performance-messagepack/pocos.svg)

### Nested payloads

![MessagePack benchmarks for 256 small objects and an envelope with a nested list and dictionary.](../images/performance-messagepack/nested.svg)

### Megabyte-scale payloads

![MessagePack benchmarks for five CITM event catalogs and 8,192 wide objects.](../images/performance-messagepack/megabyte.svg)

## Running the benchmarks

From the repository root, choose an unused artifacts directory and run without
concurrent builds or tests.

```bash
artifacts='artifacts/messagepack-benchmarks'
dotnet run -c Release --project tests/PolyType.Benchmarks -- --validate-messagepack
dotnet run -c Release --no-build --project tests/PolyType.Benchmarks -- \
  --filter '*MessagePackBenchmark*' --launchCount 2 --warmupCount 6 \
  --iterationCount 12 --iterationTime 100 --exporters json --artifacts "$artifacts"
dotnet run --file eng/generate-serializer-benchmark-charts.cs -- "$artifacts/results" \
  --target messagepack
```

The chart command also accepts the linked `results.json` in place of the
BenchmarkDotNet results directory.
