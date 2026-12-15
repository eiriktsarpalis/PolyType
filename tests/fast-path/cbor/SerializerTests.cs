using PolyType.Examples.CborSerializer;
using PolyType.Tests;
using PolyType.ReflectionProvider;
using System.Formats.Cbor;
using System.Numerics;
using System.Reflection;
using System.Text;
using Xunit;

namespace PolyType.FastPathCbor.Tests;

public static class SerializerTests
{
    public static IEnumerable<object[]> TestCases()
    {
        HashSet<Type> supported =
        [
            typeof(bool), typeof(sbyte), typeof(short), typeof(int), typeof(long), typeof(byte), typeof(ushort), typeof(uint),
            typeof(ulong), typeof(float), typeof(double), typeof(decimal), typeof(char), typeof(string), typeof(byte[]),
            typeof(Guid), typeof(DateTime), typeof(DateTimeOffset), typeof(TimeSpan), typeof(DateOnly), typeof(TimeOnly),
            typeof(Int128), typeof(UInt128), typeof(Half), typeof(Uri), typeof(Version), typeof(BigInteger), typeof(Rune),
            typeof(BindingFlags), typeof(int?), typeof(BindingFlags?), typeof(int[]), typeof(int[][]), typeof(List<string>),
            typeof(List<byte>), typeof(Dictionary<string, int>), typeof(Dictionary<int, string>), typeof(SimplePoco),
            typeof(PocoWithListAndDictionaryProps), typeof(MyLinkedList<int>), typeof(ComplexStruct),
            typeof(ComplexStructWithProperties), typeof(StructWithDefaultCtor), typeof(SimpleRecord),
            typeof(GenericRecord<int>), typeof(GenericRecord<string>), typeof(GenericRecordStruct<int>),
            typeof(ClassWithDefaultConstructorAndSingleRequiredProperty),
            typeof(PropertyRequiredByAttribute), typeof(CtorParameterRequiredByAttribute), typeof(CtorParameterNotRequiredByAttribute),
            typeof(ClassWithPropertyAnnotations), typeof(ClassWithConstructorAndAnnotations),
            typeof(ClassWithParameterizedConstructorAnd70Setters),
        ];
        return TestTypes.GetTestCasesWithExpandedValues().Where(t => supported.Contains(t.Type))
            .Select(t => new object[] { t, new TestCasesWitness() });
    }

    [Theory]
    [MemberData(nameof(TestCases))]
    public static void BidirectionalCompatibility<T, TWitness>(TestCase<T> testCase, TWitness witness)
        where TWitness : ICborSerializable<T>
    {
        _ = witness;
        foreach (var shape in new[] { testCase.DefaultShape, ReflectionTypeShapeProvider.Default.GetTypeShapeOrThrow<T>() })
        {
            CborConverter<T> reference = CborSerializer.CreateConverter(shape);
            byte[] expected = reference.Encode(testCase.Value);
            byte[] actual = FastPathCborSerializer.Serialize<T, TWitness>(testCase.Value);
            Assert.Equal(expected, actual);
            T? referenceRoundTrip = reference.Decode(actual);
            T? fastRoundTrip = FastPathCborSerializer.Deserialize<T, TWitness>(expected);
            Assert.Equal(reference.Encode(referenceRoundTrip), reference.Encode(fastRoundTrip));
            Assert.Equal(reference.Encode(referenceRoundTrip), FastPathCborSerializer.Serialize<T, TWitness>(fastRoundTrip));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public static void IndefiniteCollectionsAndCallerOwnedReadersCompose(bool indefinite)
    {
        CborWriter writer = new(CborConformanceMode.Lax);
        writer.WriteStartArray(2);
        writer.WriteStartArray(indefinite ? null : 2);
        writer.WriteInt32(1);
        writer.WriteInt32(2);
        writer.WriteEndArray();
        FastPathCborSerializer.Serialize<Dictionary<int, string>, TestCasesWitness>(writer, new() { [42] = "answer" });
        writer.WriteEndArray();
        CborReader reader = new(writer.Encode(), CborConformanceMode.Lax);
        reader.ReadStartArray();
        Assert.Equal([1, 2], FastPathCborSerializer.Deserialize<int[], TestCasesWitness>(reader)!);
        Assert.Equal("answer", FastPathCborSerializer.Deserialize<Dictionary<int, string>, TestCasesWitness>(reader)![42]);
        reader.ReadEndArray();
        Assert.Equal(0, reader.BytesRemaining);
    }

    [Theory]
    [InlineData("A0", false)]
    [InlineData("BF6556616C7565182A6769676E6F726564820102FF", true)]
    public static void OmittedAndUnknownPropertiesPreserveInitializers(string hex, bool hasValue)
    {
        var result = FastPathCborSerializer.Deserialize<Initialized>(Convert.FromHexString(hex))!;
        Assert.Equal(hasValue ? 42 : 17, result.Value);
    }

    [Theory]
    [InlineData("A26556616C7565016556616C756502", typeof(InvalidOperationException))]
    [InlineData("80", typeof(InvalidOperationException))]
    [InlineData("A16556616C7565", typeof(CborContentException))]
    [InlineData("A000", typeof(CborContentException))]
    public static void InvalidDocumentsFail(string hex, Type exceptionType)
    {
        Assert.Throws(exceptionType, () => FastPathCborSerializer.Deserialize<Initialized>(Convert.FromHexString(hex)));
    }

    [Theory]
    [InlineData("A17F6356616C627565FF182A")]
    [InlineData("BF7F6356616C627565FF182AFF")]
    public static void IndefiniteLengthPropertyNamesAreMatched(string hex)
    {
        Assert.Equal(42, FastPathCborSerializer.Deserialize<Initialized>(Convert.FromHexString(hex))!.Value);
    }

    [Theory]
    [InlineData("A101182A", typeof(InvalidOperationException))]
    [InlineData("A16556616C7565", typeof(CborContentException))]
    [InlineData("A16556616C7565182A00", typeof(CborContentException))]
    public static void FailedDeserializationDoesNotAffectSubsequentCalls(string hex, Type exceptionType)
    {
        byte[] valid = FastPathCborSerializer.Serialize(new Initialized { Value = 42 });
        Assert.Throws(exceptionType, () => FastPathCborSerializer.Deserialize<Initialized>(Convert.FromHexString(hex)));
        Assert.Equal(42, FastPathCborSerializer.Deserialize<Initialized>(valid)!.Value);
        Assert.Equal(valid, FastPathCborSerializer.Serialize(new Initialized { Value = 42 }));
    }

    [Theory]
    [InlineData("A0")]
    [InlineData("A164546578746568656C6C6F")]
    public static void MissingRequiredConstructorArgumentsFail(string hex)
    {
        Assert.Throws<KeyNotFoundException>(() => FastPathCborSerializer.Deserialize<RequiredRecord>(Convert.FromHexString(hex)));
    }

    [Theory]
    [InlineData("BF01636F6E65FF", false)]
    [InlineData("BF01636F6E65016374776FFF", true)]
    public static void IndefiniteDictionariesRejectDuplicateKeys(string hex, bool duplicate)
    {
        byte[] bytes = Convert.FromHexString(hex);
        if (duplicate)
        {
            Assert.Throws<ArgumentException>(() => FastPathCborSerializer.Deserialize<Dictionary<int, string>, TestCasesWitness>(bytes));
        }
        else
        {
            Assert.Equal("one", FastPathCborSerializer.Deserialize<Dictionary<int, string>, TestCasesWitness>(bytes)![1]);
        }
    }
}

[GenerateCbor]
public partial class Initialized
{
    public int Value { get; set; } = 17;
}

[GenerateCbor]
public partial record RequiredRecord(int Number, string Text);
