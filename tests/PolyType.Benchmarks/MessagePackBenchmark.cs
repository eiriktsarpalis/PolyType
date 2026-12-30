using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using PolyType;
using PolyType.Abstractions;
using PolyType.Examples.MessagePackSerializer;
using PolyType.FastPathMessagePack;
using SerializerFoundation;
using System.Text.Json;
using System.Text.Json.Nodes;
using CysharpSerializer = MessagePack.MessagePackSerializer;
using NerdbankSerializer = Nerdbank.MessagePack.MessagePackSerializer;

[MemoryDiagnoser(false)]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
[CategoriesColumn]
[GenericTypeArguments(typeof(int), typeof(MessagePackBenchmarkWitness))]
[GenericTypeArguments(typeof(string), typeof(MessagePackBenchmarkWitness))]
[GenericTypeArguments(typeof(MessagePackSmallPoco), typeof(MessagePackBenchmarkWitness))]
[GenericTypeArguments(typeof(MessagePackImmutablePoco), typeof(MessagePackBenchmarkWitness))]
[GenericTypeArguments(typeof(MessagePackWidePoco), typeof(MessagePackBenchmarkWitness))]
[GenericTypeArguments(typeof(MessagePackSmallPoco[]), typeof(MessagePackBenchmarkWitness))]
[GenericTypeArguments(typeof(MessagePackWidePoco[]), typeof(MessagePackBenchmarkWitness))]
[GenericTypeArguments(typeof(MessagePackEnvelope), typeof(MessagePackBenchmarkWitness))]
[GenericTypeArguments(typeof(CitmCatalog[]), typeof(MessagePackBenchmarkWitness))]
public class MessagePackBenchmark<T, TWitness> where TWitness : IShapeable<T>, IMessagePackSerializable<T>
{
    private static readonly MessagePack.MessagePackSerializerOptions s_cysharpOptions = new(
        [new MessagePack.Formatters.ArrayFormatterFactory<int>(), MessagePack.MessagePackFormatterFactory.DefaultAot])
    {
        MaxDepth = 100,
        RejectTrailingData = true,
    };

    private readonly NerdbankSerializer _nerdbank = new()
    {
        SerializeDefaultValues = Nerdbank.MessagePack.SerializeDefaultValuesPolicy.Always,
        StartingContext = new() { MaxDepth = 100 },
    };
    private readonly ITypeShape<T> _shape = TWitness.GetTypeShape();
    private MessagePackConverter<T> _polytype = null!;
    private T _value = default!;
    private byte[] _payload = null!;

    public int PayloadBytes => _payload.Length;

    [GlobalSetup]
    public void Setup()
    {
        if (s_cysharpOptions.Resolver.GetFormatter<ArrayPoolListWriteBuffer, ReadOnlySpanReadBuffer, int[]>() is not
            MessagePack.Formatters.ArrayFormatter<ArrayPoolListWriteBuffer, ReadOnlySpanReadBuffer, int>)
        {
            throw new InvalidOperationException("The Cysharp integer-array formatter must serialize elements individually.");
        }

        _value = MessagePackBenchmarkData.Create<T>();
        _polytype = MessagePackSerializer.CreateConverter(_shape);
        _payload = CysharpOwned();
        JsonNode? expected = Parse(_payload);
        JsonNode? expectedModel = JsonSerializer.SerializeToNode(_value);
        if (!JsonNode.DeepEquals(expectedModel, expected))
        {
            throw new InvalidOperationException($"MessagePack output does not match the original object model for '{typeof(T)}'.");
        }

        if (typeof(T) == typeof(MessagePackWidePoco[]) && _payload.Length < 2_000_000)
        {
            throw new InvalidOperationException("The bulk workload must produce at least 2 MB of MessagePack.");
        }

        Func<T, byte[]>[] writers =
        [
            value => CysharpSerializer.Serialize(value, s_cysharpOptions),
            value => _nerdbank.Serialize(value, _shape),
            _polytype.Serialize,
            FastPathMessagePackSerializer.Serialize<T, TWitness>,
        ];
        Func<byte[], T>[] readers =
        [
            payload => CysharpSerializer.Deserialize<T>(payload, s_cysharpOptions),
            payload => _nerdbank.Deserialize(payload, _shape)!,
            payload => _polytype.Deserialize(payload),
            payload => FastPathMessagePackSerializer.Deserialize<T, TWitness>(payload),
        ];
        foreach (Func<T, byte[]> write in writers)
        {
            ValidatePayload(write(_value));
        }

        void ValidatePayload(ReadOnlySpan<byte> payload)
        {
            ValidateWire(payload);
            byte[] copy = payload.ToArray();
            foreach (Func<byte[], T> read in readers)
            {
                ValidateWire(CysharpSerializer.Serialize(read(copy), s_cysharpOptions));
            }
        }

        void ValidateWire(ReadOnlySpan<byte> payload)
        {
            if (!JsonNode.DeepEquals(expected, Parse(payload)))
            {
                throw new InvalidOperationException($"MessagePack output or cross-serializer round trip differs for '{typeof(T)}'.");
            }
        }
    }

    [Benchmark(Baseline = true), BenchmarkCategory("Serialization")]
    public byte[] CysharpOwned() => CysharpSerializer.Serialize(_value, s_cysharpOptions);

    [Benchmark, BenchmarkCategory("Serialization")]
    public byte[] NerdbankOwned() => _nerdbank.Serialize(_value, _shape);

    [Benchmark, BenchmarkCategory("Serialization")]
    public byte[] PolyTypeOwned() => _polytype.Serialize(_value);

    [Benchmark, BenchmarkCategory("Serialization")]
    public byte[] FastPathOwned() => FastPathMessagePackSerializer.Serialize<T, TWitness>(_value);

    [Benchmark(Baseline = true), BenchmarkCategory("Deserialization")]
    public T CysharpRead() => CysharpSerializer.Deserialize<T>(_payload, s_cysharpOptions);

    [Benchmark, BenchmarkCategory("Deserialization")]
    public T NerdbankRead() => _nerdbank.Deserialize(_payload, _shape)!;

    [Benchmark, BenchmarkCategory("Deserialization")]
    public T PolyTypeRead() => _polytype.Deserialize(_payload);

    [Benchmark, BenchmarkCategory("Deserialization")]
    public T FastPathRead() => FastPathMessagePackSerializer.Deserialize<T, TWitness>(_payload);

    private static JsonNode? Parse(ReadOnlySpan<byte> payload) =>
        JsonNode.Parse(CysharpSerializer.ConvertToJson(payload.ToArray()));
}
