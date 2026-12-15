using BenchmarkDotNet.Attributes;
using PolyType;
using PolyType.Examples.JsonSerializer;
using PolyType.Examples.CborSerializer;
using PolyType.FastPathCbor;
using PolyType.FastPathJson;
using PolyType.ReflectionProvider;
using System.Buffers;
using System.Formats.Cbor;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

public abstract class JsonBenchmark<T, TConverter>
    where TConverter : IJsonSerializable<T>, ICborSerializable<T>
{
    protected T Value = default!;
    protected byte[] Utf8JsonValue = null!;
    protected JsonTypeInfo<T> StjReflectionInfo = null!;
    protected JsonTypeInfo<T> StjSourceGenInfo = null!;
    protected JsonTypeInfo<T> StjFastPathInfo = null!;
    protected JsonConverter<T> PolyTypeReflection = null!;
    protected JsonConverter<T> PolyTypeSourceGen = null!;
    protected CborConverter<T> CborReflection = null!;
    protected CborConverter<T> CborSourceGen = null!;
    protected byte[] CborValue = null!;
    protected readonly CborWriter CborWriter = new(CborConformanceMode.Lax);
    protected readonly ArrayBufferWriter<byte> Buffer = new();
    protected readonly Utf8JsonWriter Writer;

    protected JsonBenchmark() => Writer = new(Buffer);

    [GlobalSetup]
    public void Setup()
    {
        Value = JsonBenchmarkData.Create<T>();
        StjReflectionInfo = (JsonTypeInfo<T>)JsonSerializerOptions.Default.GetTypeInfo(typeof(T));
        StjSourceGenInfo = (JsonTypeInfo<T>)StjContext.Default.GetTypeInfo(typeof(T))!;
        StjFastPathInfo = (JsonTypeInfo<T>)StjContext_FastPath.Default.GetTypeInfo(typeof(T))!;
        PolyTypeReflection = JsonSerializerTS.CreateConverter<T>(ReflectionTypeShapeProvider.Default);
        PolyTypeSourceGen = JsonSerializerTS.CreateConverter<T>(JsonBenchmarkWitness.GeneratedTypeShapeProvider);
        Utf8JsonValue = JsonSerializer.SerializeToUtf8Bytes(Value, StjReflectionInfo);
        CborReflection = CborSerializer.CreateConverter<T>(ReflectionTypeShapeProvider.Default);
        CborSourceGen = CborSerializer.CreateConverter<T>(JsonBenchmarkWitness.GeneratedTypeShapeProvider);
        CborValue = CborReflection.Encode(Value);

        if ((typeof(T) == typeof(CitmCatalog[]) || typeof(T) == typeof(LargePoco[])) && Utf8JsonValue.Length < 2_000_000)
        {
            throw new InvalidOperationException($"The {typeof(T)} payload must be at least 2 MB.");
        }

        // Validate equivalent output and round trips, and warm the reusable output buffer.
        foreach (JsonTypeInfo<T> info in new[] { StjReflectionInfo, StjSourceGenInfo, StjFastPathInfo })
        {
            JsonSerializer.Serialize(Writer, Value, info);
            ValidateOutput();
        }

        foreach (JsonTypeInfo<T> info in new[] { StjReflectionInfo, StjSourceGenInfo })
        {
            T roundTrip = JsonSerializer.Deserialize(Utf8JsonValue, info)
                ?? throw new InvalidOperationException($"Unexpected null round trip for {typeof(T)}.");
            JsonSerializer.Serialize(Writer, roundTrip, info);
            ValidateOutput();
        }

        foreach (JsonConverter<T> converter in new[] { PolyTypeReflection, PolyTypeSourceGen })
        {
            converter.Serialize(Writer, Value);
            ValidateOutput();
            converter.Serialize(Writer, converter.Deserialize(Utf8JsonValue));
            ValidateOutput();
        }

        FastPathJsonSerializer.Serialize<T, TConverter>(Writer, Value);
        ValidateOutput();
        FastPathJsonSerializer.Serialize<T, TConverter>(Writer, FastPathJsonSerializer.Deserialize<T, TConverter>(Utf8JsonValue));
        ValidateOutput();

        foreach (CborConverter<T> converter in new[] { CborReflection, CborSourceGen })
        {
            converter.Write(CborWriter, Value);
            ValidateCborOutput();
            ValidateCborRoundTrip(converter.Decode(CborValue));
            ValidateCborRoundTrip(converter.Decode(FastPathCborSerializer.Serialize<T, TConverter>(Value)));
        }

        FastPathCborSerializer.Serialize<T, TConverter>(CborWriter, Value);
        ValidateCborOutput();
        ValidateCborRoundTrip(FastPathCborSerializer.Deserialize<T, TConverter>(CborValue));
    }

    private void ValidateCborRoundTrip(T? value)
    {
        // The example CBOR DateTime reader preserves the instant, not DateTimeKind.
        JsonSerializerOptions options = new() { Converters = { new UtcDateTimeValidationConverter() } };
        if (!JsonNode.DeepEquals(JsonSerializer.SerializeToNode(Value, options), JsonSerializer.SerializeToNode(value, options)))
        {
            throw new InvalidOperationException($"CBOR round trip differs for {typeof(T)}.");
        }
    }

    private void ValidateCborOutput()
    {
        if (!CborWriter.Encode().AsSpan().SequenceEqual(CborValue))
        {
            throw new InvalidOperationException($"CBOR encodings differ for {typeof(T)}.");
        }

        CborWriter.Reset();
    }

    private void ValidateOutput()
    {
        Writer.Flush();
        if (!JsonNode.DeepEquals(JsonNode.Parse(Utf8JsonValue), JsonNode.Parse(Buffer.WrittenSpan)))
        {
            throw new InvalidOperationException($"JSON output or round trip differs for {typeof(T)}.");
        }

        Reset();
    }

    protected void Reset()
    {
        Buffer.ResetWrittenCount();
        Writer.Reset();
    }

    [GlobalCleanup]
    public void Cleanup() => Writer.Dispose();

    public int PayloadBytes => Utf8JsonValue.Length;
    public int CborPayloadBytes => CborValue.Length;
}

internal sealed class UtcDateTimeValidationConverter : JsonConverter<DateTime>
{
    public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.GetDateTime();

    public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToUniversalTime());
}

[MemoryDiagnoser(false)]
[HideColumns("Job", "Error", "StdDev", "Median", "RatioSD")]
[GenericTypeArguments(typeof(int), typeof(JsonBenchmarkWitness))]
[GenericTypeArguments(typeof(string), typeof(JsonBenchmarkWitness))]
[GenericTypeArguments(typeof(int[]), typeof(JsonBenchmarkWitness))]
[GenericTypeArguments(typeof(List<int>), typeof(JsonBenchmarkWitness))]
[GenericTypeArguments(typeof(Dictionary<string, int>), typeof(JsonBenchmarkWitness))]
[GenericTypeArguments(typeof(MyPoco), typeof(JsonBenchmarkWitness))]
[GenericTypeArguments(typeof(LargePoco), typeof(JsonBenchmarkWitness))]
[GenericTypeArguments(typeof(CitmCatalog[]), typeof(JsonBenchmarkWitness))]
[GenericTypeArguments(typeof(LargePoco[]), typeof(JsonBenchmarkWitness))]
public class JsonSerializeBenchmark<T, TConverter> : JsonBenchmark<T, TConverter>
    where TConverter : IJsonSerializable<T>, ICborSerializable<T>
{
    [Benchmark(Baseline = true)]
    public void Serialize_StjReflection()
    {
        JsonSerializer.Serialize(Writer, Value, StjReflectionInfo);
        Reset();
    }

    [Benchmark]
    public void Serialize_StjSourceGen()
    {
        JsonSerializer.Serialize(Writer, Value, StjSourceGenInfo);
        Reset();
    }

    [Benchmark]
    public void Serialize_StjSourceGen_FastPath()
    {
        JsonSerializer.Serialize(Writer, Value, StjFastPathInfo);
        Reset();
    }

    [Benchmark]
    public void Serialize_PolyTypeReflection()
    {
        PolyTypeReflection.Serialize(Writer, Value);
        Reset();
    }

    [Benchmark]
    public void Serialize_PolyTypeSourceGen()
    {
        PolyTypeSourceGen.Serialize(Writer, Value);
        Reset();
    }

    [Benchmark(Description = "PolyType fast path")]
    public void Serialize_PolyTypeFastPath()
    {
        FastPathJsonSerializer.Serialize<T, TConverter>(Writer, Value);
        Reset();
    }

    [Benchmark]
    public void Serialize_CborReflection()
    {
        CborReflection.Write(CborWriter, Value);
        CborWriter.Reset();
    }

    [Benchmark]
    public void Serialize_CborSourceGen()
    {
        CborSourceGen.Write(CborWriter, Value);
        CborWriter.Reset();
    }

    [Benchmark(Description = "PolyType fast CBOR")]
    public void Serialize_CborFastPath()
    {
        FastPathCborSerializer.Serialize<T, TConverter>(CborWriter, Value);
        CborWriter.Reset();
    }
}

[MemoryDiagnoser(false)]
[HideColumns("Job", "Error", "StdDev", "Median", "RatioSD")]
[GenericTypeArguments(typeof(int), typeof(JsonBenchmarkWitness))]
[GenericTypeArguments(typeof(string), typeof(JsonBenchmarkWitness))]
[GenericTypeArguments(typeof(int[]), typeof(JsonBenchmarkWitness))]
[GenericTypeArguments(typeof(List<int>), typeof(JsonBenchmarkWitness))]
[GenericTypeArguments(typeof(Dictionary<string, int>), typeof(JsonBenchmarkWitness))]
[GenericTypeArguments(typeof(MyPoco), typeof(JsonBenchmarkWitness))]
[GenericTypeArguments(typeof(LargePoco), typeof(JsonBenchmarkWitness))]
[GenericTypeArguments(typeof(CitmCatalog[]), typeof(JsonBenchmarkWitness))]
[GenericTypeArguments(typeof(LargePoco[]), typeof(JsonBenchmarkWitness))]
public class JsonDeserializeBenchmark<T, TConverter> : JsonBenchmark<T, TConverter>
    where TConverter : IJsonSerializable<T>, ICborSerializable<T>
{
    [Benchmark(Baseline = true)]
    public T? Deserialize_StjReflection()
        => JsonSerializer.Deserialize(Utf8JsonValue, StjReflectionInfo);

    [Benchmark]
    public T? Deserialize_StjSourceGen()
        => JsonSerializer.Deserialize(Utf8JsonValue, StjSourceGenInfo);

    [Benchmark]
    public T? Deserialize_PolyTypeReflection()
        => PolyTypeReflection.Deserialize(Utf8JsonValue);

    [Benchmark]
    public T? Deserialize_PolyTypeSourceGen()
        => PolyTypeSourceGen.Deserialize(Utf8JsonValue);

    [Benchmark(Description = "PolyType fast path")]
    public T? Deserialize_PolyTypeFastPath()
        => FastPathJsonSerializer.Deserialize<T, TConverter>(Utf8JsonValue);

    [Benchmark]
    public T? Deserialize_CborReflection() => CborReflection.Decode(CborValue);

    [Benchmark]
    public T? Deserialize_CborSourceGen() => CborSourceGen.Decode(CborValue);

    [Benchmark(Description = "PolyType fast CBOR")]
    public T? Deserialize_CborFastPath() => FastPathCborSerializer.Deserialize<T, TConverter>(CborValue);
}

public static class JsonBenchmarkData
{
    public static T Create<T>()
    {
        object value = typeof(T) switch
        {
            Type t when t == typeof(int) => 42,
            Type t when t == typeof(string) => "Hello, PolyType!",
            Type t when t == typeof(int[]) => Enumerable.Range(0, 256).ToArray(),
            Type t when t == typeof(List<int>) => Enumerable.Range(0, 256).ToList(),
            Type t when t == typeof(Dictionary<string, int>) => Enumerable.Range(0, 64).ToDictionary(i => $"key{i}", i => i),
            Type t when t == typeof(MyPoco) => new MyPoco(@string: "myString") { List = [1, 2, 3], Dict = new() { ["key1"] = 42, ["key2"] = -1 } },
            Type t when t == typeof(LargePoco) => CreateLargePoco(42),
            Type t when t == typeof(CitmCatalog[]) => CitmCatalog.CreateBatch(),
            Type t when t == typeof(LargePoco[]) => Enumerable.Range(0, 4096).Select(CreateLargePoco).ToArray(),
            _ => throw new NotSupportedException($"No JSON benchmark fixture for {typeof(T)}."),
        };

        return (T)value;
    }

    private static LargePoco CreateLargePoco(int id) => new()
    {
        Id = id,
        Name = $"Record {id}",
        Description = "A representative record with scalar properties and nested collections.",
        IsActive = id % 2 == 0,
        Count = 100 + id,
        Price = 19.95m,
        Rating = 4.5,
        Timestamp = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        CorrelationId = new Guid("12345678-1234-5678-9abc-123456789abc"),
        Category = "benchmark",
        Region = "Europe",
        City = "Oslo",
        Street = "Example Street",
        PostalCode = "0123",
        Latitude = 59.91,
        Longitude = 10.75,
        IsVerified = true,
        Version = 3,
        Priority = 2,
        Owner = "PolyType",
        Tags = ["json", "serialization", "benchmark"],
        Scores = Enumerable.Range(0, 16).ToArray(),
        Metadata = new() { ["first"] = 1, ["second"] = 2, ["third"] = 3 },
        Detail = new MyPoco(@string: "nested") { List = [1, 2, 3], Dict = new() { ["key"] = 42 } },
    };
}

[GenerateShape]
public partial class MyPoco
{
    public MyPoco(bool @bool = true, string @string = "str")
    {
        Bool = @bool;
        String = @string;
    }

    public bool Bool { get; }
    public string String { get; }
    public List<int>? List { get; set; }
    public Dictionary<string, int>? Dict { get; set; }
}

public class LargePoco
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public bool IsActive { get; set; }
    public int Count { get; set; }
    public decimal Price { get; set; }
    public double Rating { get; set; }
    public DateTime Timestamp { get; set; }
    public Guid CorrelationId { get; set; }
    public string Category { get; set; } = "";
    public string Region { get; set; } = "";
    public string City { get; set; } = "";
    public string Street { get; set; } = "";
    public string PostalCode { get; set; } = "";
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public bool IsVerified { get; set; }
    public int Version { get; set; }
    public int Priority { get; set; }
    public string Owner { get; set; } = "";
    public string[] Tags { get; set; } = [];
    public int[] Scores { get; set; } = [];
    public Dictionary<string, int> Metadata { get; set; } = [];
    public MyPoco Detail { get; set; } = new();
}

[GenerateShapeFor<int>]
[GenerateShapeFor<string>]
[GenerateShapeFor<int[]>]
[GenerateShapeFor<List<int>>]
[GenerateShapeFor<Dictionary<string, int>>]
[GenerateShapeFor<MyPoco>]
[GenerateShapeFor<LargePoco>]
[GenerateShapeFor<CitmCatalog[]>]
[GenerateShapeFor<LargePoco[]>]
[GenerateJsonFor<int>]
[GenerateJsonFor<string>]
[GenerateJsonFor<int[]>]
[GenerateJsonFor<List<int>>]
[GenerateJsonFor<Dictionary<string, int>>]
[GenerateJsonFor<MyPoco>]
[GenerateJsonFor<LargePoco>]
[GenerateJsonFor<CitmCatalog[]>]
[GenerateJsonFor<LargePoco[]>]
[GenerateCborFor<int>]
[GenerateCborFor<string>]
[GenerateCborFor<int[]>]
[GenerateCborFor<List<int>>]
[GenerateCborFor<Dictionary<string, int>>]
[GenerateCborFor<MyPoco>]
[GenerateCborFor<LargePoco>]
[GenerateCborFor<CitmCatalog[]>]
[GenerateCborFor<LargePoco[]>]
public readonly partial struct JsonBenchmarkWitness;

[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(int[]))]
[JsonSerializable(typeof(List<int>))]
[JsonSerializable(typeof(Dictionary<string, int>))]
[JsonSerializable(typeof(MyPoco))]
[JsonSerializable(typeof(LargePoco))]
[JsonSerializable(typeof(CitmCatalog[]))]
[JsonSerializable(typeof(LargePoco[]))]
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
public partial class StjContext : JsonSerializerContext;

[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(int[]))]
[JsonSerializable(typeof(List<int>))]
[JsonSerializable(typeof(Dictionary<string, int>))]
[JsonSerializable(typeof(MyPoco))]
[JsonSerializable(typeof(LargePoco))]
[JsonSerializable(typeof(CitmCatalog[]))]
[JsonSerializable(typeof(LargePoco[]))]
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Serialization)]
public partial class StjContext_FastPath : JsonSerializerContext;
