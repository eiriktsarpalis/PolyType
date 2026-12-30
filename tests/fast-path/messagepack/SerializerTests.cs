using MessagePack;
using PolyType.Abstractions;
using PolyType.Examples.MessagePackSerializer;
using PolyType.ReflectionProvider;
using System.Buffers;
using System.Collections.ObjectModel;
using Xunit;
using ShapeSerializer = PolyType.Examples.MessagePackSerializer.MessagePackSerializer;

namespace PolyType.FastPathMessagePack.Tests;

public static class SerializerTests
{
    [Fact]
    public static void ShapeEmptyArraysAreShared()
    {
        var converter = ShapeSerializer.CreateConverter<int[], Witness>();
        Assert.Same(Array.Empty<int>(), converter.Deserialize(converter.Serialize([])));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public static void ShapeSequenceConvertersPreserveArrayEncoding(bool useReflection)
    {
        byte[] expected = [0x93, 1, 2, 1];
        AssertRoundTrip<int[]>([1, 2, 1]);
        AssertRoundTrip<List<int>>([1, 2, 1]);
        AssertRoundTrip<Collection<int>>([1, 2, 1]);
        AssertRoundTrip<ReadOnlyCollection<int>>(new([1, 2, 1]));
        AssertRoundTrip<IEnumerable<int>>(new[] { 0, 1, 2, 1 }.Where(static i => i != 0));

        void AssertRoundTrip<T>(T value) where T : class, IEnumerable<int>
        {
            MessagePackConverter<T> converter = GetShapeConverter<T>(useReflection);
            Assert.Equal(expected, converter.Serialize(value));
            Assert.Equal<int>([1, 2, 1], converter.Deserialize(expected));
            Assert.Null(converter.Deserialize([0xc0]));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public static void ShapeDictionaryConvertersPreserveMapEncoding(bool useReflection)
    {
        byte[] expected = [0x81, 1, 2];
        Dictionary<int, int> value = new() { [1] = 2 };
        AssertRoundTrip(value);
        AssertRoundTrip(new ReadOnlyDictionary<int, int>(value));

        void AssertRoundTrip<T>(T dictionary) where T : IReadOnlyDictionary<int, int>
        {
            MessagePackConverter<T> converter = GetShapeConverter<T>(useReflection);
            Assert.Equal(expected, converter.Serialize(dictionary));
            Assert.Equal(2, Assert.Single(converter.Deserialize(expected)).Value);
        }
    }

    [Theory]
    [InlineData(3)]
    [InlineData(16_384)]
    public static void ShapeBufferWriterOutputAppendsTheOwnedPayload(int length)
    {
        var converter = ShapeSerializer.CreateConverter<int[], Witness>();
        int[] value = Enumerable.Range(0, length).ToArray();
        ArrayBufferWriter<byte> output = new();
        output.Write<byte>([0xc0]);

        converter.Serialize(output, value);

        byte[] owned = converter.Serialize(value);
        Assert.Equal([0xc0, .. owned], output.WrittenSpan.ToArray());
        Assert.Equal(value, converter.Deserialize(owned));
    }
    [Fact]
    public static void EmptyArraysAreSharedAcrossFastPathReads()
    {
        byte[] bytes = FastPathMessagePackSerializer.Serialize<int[], Witness>([]);
        Assert.Same(Array.Empty<int>(), FastPathMessagePackSerializer.Deserialize<int[], Witness>(bytes));
    }

    [Theory]
    [InlineData(int.MinValue, long.MaxValue, true)]
    [InlineData(0, -1, false)]
    public static void BatchedMapWritesPreserveScalarTokensAndLongUtf8Keys(int number, long total, bool active)
    {
        var value = new BatchedPayload(number, total, active, "東京");
        byte[] bytes = FastPathMessagePackSerializer.Serialize<BatchedPayload, Witness>(value);
        Assert.Equal(value, FastPathMessagePackSerializer.Deserialize<BatchedPayload, Witness>(bytes));

        var reader = new MessagePackReader(bytes.AsSpan());
        try
        {
            Assert.Equal(4, reader.ReadMapHeader());
            Assert.Equal(nameof(BatchedPayload.Number), reader.ReadString());
            Assert.Equal(number, reader.ReadInt32());
            Assert.Equal(BatchedPayload.TotalKey, reader.ReadString());
            Assert.Equal(total, reader.ReadInt64());
            Assert.Equal(nameof(BatchedPayload.Active), reader.ReadString());
            Assert.Equal(active, reader.ReadBoolean());
            Assert.Equal(nameof(BatchedPayload.Text), reader.ReadString());
            Assert.Equal(value.Text, reader.ReadString());
            Assert.True(reader.End);
        }
        finally
        {
            reader.Dispose();
        }
    }

    [Theory]
    [InlineData(3)]
    [InlineData(16_384)]
    public static void OwnedSerializationMatchesDirectWritesAndKeepsResultsIndependent(int length)
    {
        int[] value = Enumerable.Range(0, length).ToArray();
        ArrayBufferWriter<byte> direct = new();
        FastPathMessagePackSerializer.Serialize<int[], Witness>(direct, value);

        byte[] first = FastPathMessagePackSerializer.Serialize<int[], Witness>(value);
        Assert.Equal(direct.WrittenSpan.ToArray(), first);
        value[0] = -1;
        byte[] second = FastPathMessagePackSerializer.Serialize<int[], Witness>(value);

        Assert.Equal(direct.WrittenSpan.ToArray(), first);
        Assert.Equal(value, FastPathMessagePackSerializer.Deserialize<int[], Witness>(second));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public static void WritesStringKeyedMapsAndRoundTripsRecursiveValues(bool fastPath)
    {
        var value = new Payload
        {
            Number = -129,
            Child = new() { Number = 256 },
            Data = new() { ["café"] = [[-1, 0, 256], []] },
        };
        ArrayBufferWriter<byte> output = new();
        if (fastPath)
        {
            FastPathMessagePackSerializer.Serialize<Payload, Witness>(output, value);
        }
        else
        {
            ShapeSerializer.CreateConverter<Payload, Witness>().Serialize(output, value);
        }

        var reader = new MessagePackReader(output.WrittenSpan);
        try
        {
            Assert.Equal(4, reader.ReadMapHeader());
            string[] keys = new string[4];
            for (int i = 0; i < keys.Length; i++)
            {
                keys[i] = reader.ReadString()!;
                reader.Skip();
            }

            Assert.Equal(["Child", "Data", "Number", "State"], keys.Order(StringComparer.Ordinal).ToArray());
            Assert.True(reader.End);
        }
        finally
        {
            reader.Dispose();
        }

        Payload roundTrip = Deserialize<Payload, Witness>(!fastPath, output.WrittenSpan.ToArray());
        Assert.Equal(-129, roundTrip.Number);
        Assert.Equal(256, roundTrip.Child?.Number);
        Assert.Null(roundTrip.Child?.Child);
        Assert.Equal([-1, 0, 256], roundTrip.Data!["café"][0]);
        Assert.Empty(roundTrip.Data["café"][1]);
        Assert.Equal(State.Unknown, roundTrip.State);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public static void SkipsUnknownFieldsAndKeepsMissingMutableDefaults(bool fastPath)
    {
        using var writer = new MessagePackWriter();
        writer.WriteMapHeader(2);
        writer.WriteString("Future");
        writer.WriteArrayHeader(1);
        writer.WriteMapHeader(1);
        writer.WriteString("stuff");
        writer.WriteBinary([0, 128, 255]);
        writer.WriteString("State");
        writer.WriteUInt16(500);
        Payload value = Deserialize<Payload, Witness>(fastPath, writer.ToArray());
        Assert.Equal(42, value.Number);
        Assert.Equal(State.Ready, value.State);
    }

    [Theory]
    [InlineData(false, "dd7fffffff")]
    [InlineData(true, "dd7fffffff")]
    [InlineData(false, "910000")]
    [InlineData(true, "910000")]
    [InlineData(false, "9200")]
    [InlineData(true, "9200")]
    public static void RejectsImpossibleCountsTruncationAndTrailingData(bool fastPath, string hex) =>
        Assert.Throws<MessagePackSerializationException>(() => Deserialize<int[], Witness>(fastPath, Convert.FromHexString(hex)));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public static void BindsConstructorMembersIndependentlyOfWireOrder(bool fastPath)
    {
        using var writer = new MessagePackWriter();
        writer.WriteMapHeader(2);
        writer.WriteString("Name");
        writer.WriteString("東京");
        writer.WriteString("Id");
        writer.WriteInt32(42);
        Assert.Equal(new ImmutablePayload(42, "東京"), Deserialize<ImmutablePayload, Witness>(fastPath, writer.ToArray()));
        Assert.Throws<MessagePackSerializationException>(() => Deserialize<ImmutablePayload, Witness>(fastPath, [0x80]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public static void BoundsRecursionForCyclicValues(bool fastPath)
    {
        var value = new Payload();
        value.Child = value;
        Assert.Throws<MessagePackSerializationException>(() => fastPath
            ? FastPathMessagePackSerializer.Serialize<Payload, Witness>(value)
            : ShapeSerializer.CreateConverter<Payload, Witness>().Serialize(value));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public static void RenamedPropertyUsesTheSameMapKey(bool fastPath)
    {
        var value = new NamedPayload { Value = 123 };
        byte[] bytes = fastPath
            ? FastPathMessagePackSerializer.Serialize<NamedPayload, NamedWitness>(value)
            : ShapeSerializer.CreateConverter<NamedPayload, NamedWitness>().Serialize(value);
        var reader = new MessagePackReader(bytes.AsSpan());
        try
        {
            Assert.Equal(1, reader.ReadMapHeader());
            Assert.Equal("renamed", reader.ReadString());
            Assert.Equal(123, reader.ReadInt32());
            Assert.True(reader.End);
        }
        finally
        {
            reader.Dispose();
        }

        Assert.Equal(123, Deserialize<NamedPayload, NamedWitness>(!fastPath, bytes).Value);
    }

    private static T Deserialize<T, TWitness>(bool fastPath, byte[] payload) where TWitness : IShapeable<T>, IMessagePackSerializable<T> =>
        fastPath ? FastPathMessagePackSerializer.Deserialize<T, TWitness>(payload) : ShapeSerializer.CreateConverter<T, TWitness>().Deserialize(payload);

    private static MessagePackConverter<T> GetShapeConverter<T>(bool useReflection) =>
        ShapeSerializer.CreateConverter(useReflection
            ? ReflectionTypeShapeProvider.Default.GetTypeShape<T>()
            : Witness.GeneratedTypeShapeProvider.GetTypeShapeOrThrow<T>());

    public sealed class Payload
    {
        public int Number { get; set; } = 42;
        public State State { get; set; }
        public Payload? Child { get; set; }
        public Dictionary<string, int[][]>? Data { get; set; }
    }

    public enum State : ushort
    {
        Unknown = 0,
        Ready = 500,
    }

    public sealed record ImmutablePayload(int Id, string Name);

    public sealed record BatchedPayload(
        int Number,
        [property: System.Text.Json.Serialization.JsonPropertyName(BatchedPayload.TotalKey)] long Total,
        bool Active,
        string Text)
    {
        public const string TotalKey = "total-for-東京-and-a-very-long-property-name";
    }

    public sealed class NamedPayload
    {
        [System.Text.Json.Serialization.JsonPropertyName("renamed"), PropertyShape(Name = "renamed")]
        public int Value { get; set; }
    }
}

[GenerateShapeFor<SerializerTests.Payload>]
[GenerateShapeFor<SerializerTests.ImmutablePayload>]
[GenerateShapeFor<int[]>]
[GenerateShapeFor<List<int>>]
[GenerateShapeFor<Collection<int>>]
[GenerateShapeFor<ReadOnlyCollection<int>>]
[GenerateShapeFor<IEnumerable<int>>]
[GenerateShapeFor<Dictionary<int, int>>]
[GenerateShapeFor<ReadOnlyDictionary<int, int>>]
[GenerateMessagePackFor(typeof(SerializerTests.Payload))]
[GenerateMessagePackFor(typeof(SerializerTests.ImmutablePayload))]
[GenerateMessagePackFor(typeof(SerializerTests.BatchedPayload))]
[GenerateMessagePackFor(typeof(int[]))]
internal partial class Witness;

[GenerateShapeFor<SerializerTests.NamedPayload>]
[GenerateMessagePackFor(typeof(SerializerTests.NamedPayload))]
internal partial class NamedWitness;
