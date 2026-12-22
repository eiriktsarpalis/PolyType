using PolyType.Examples.JsonSerializer;
using System.Runtime.Serialization;

namespace PolyType.Tests.NativeAOT;

public partial class PropertySkipPolicyTests
{
    [Test]
    [Arguments(-1, 42)]
    [Arguments(43, 43)]
    public async Task PoliciesApplyToConstructorArgumentsAndInitializers(int incoming, int expected)
    {
        SkipData value = JsonSerializerTS.Deserialize<SkipData>($$"""{"Count":0,"Value":{{incoming}},"Initializer":{{incoming}}}""")!;
        await Assert.That(value.Value).IsEqualTo(expected);
        await Assert.That(value.Initializer).IsEqualTo(expected);
        await Assert.That(JsonSerializerTS.Serialize(value)).IsEqualTo($$"""{"Value":{{expected}},"Initializer":{{expected}}}""");
    }

    [GenerateShape]
    [DataContract]
    public partial record SkipData(
        [property: DataMember(EmitDefaultValue = false)] int Count = 0,
        [property: DataMember]
        [property: PropertyShape(SkipPolicy = typeof(SkipNegativePolicy))] int Value = 42)
    {
        [DataMember]
        [PropertyShape(SkipPolicy = typeof(SkipNegativePolicy))]
        public int Initializer { get; init; } = 42;
    }

    public sealed class SkipNegativePolicy : IPropertySkipPolicy<int>
    {
        public bool ShouldSkipOnWrite(in int value) => value < 0;
        public bool ShouldSkipOnRead(in int value) => value < 0;
    }

    [Test]
    [Arguments(0, 42)]
    [Arguments(43, 43)]
    public async Task OpenGenericPoliciesApplyToConstructorArgumentsAndInitializers(int incoming, int expected)
    {
        GenericSkipData value = JsonSerializerTS.Deserialize<GenericSkipData>($$"""{"Value":{{incoming}},"Items":[]}""")!;
        await Assert.That(value.Value).IsEqualTo(expected);
        await Assert.That(value.Items.Length).IsEqualTo(1);
        await Assert.That(JsonSerializerTS.Serialize(new GenericSkipData(0) { Items = [] })).IsEqualTo("{}");
    }

    [GenerateShape]
    public partial record GenericSkipData(
        [property: PropertyShape(SkipPolicy = typeof(SkipDefaultPolicy<>))] int Value = 42)
    {
        [PropertyShape(SkipPolicy = typeof(SkipEmptyArrayPolicy<>))]
        public string[] Items { get; init; } = ["initial"];
    }

    public sealed class SkipDefaultPolicy<T> : IPropertySkipPolicy<T>
    {
        public bool ShouldSkipOnWrite(in T? value) => EqualityComparer<T>.Default.Equals(value!, default!);
        public bool ShouldSkipOnRead(in T? value) => EqualityComparer<T>.Default.Equals(value!, default!);
    }

    public readonly struct SkipEmptyArrayPolicy<T> : IPropertySkipPolicy<T[]>
    {
        public bool ShouldSkipOnWrite(in T[]? value) => value is null or { Length: 0 };
        public bool ShouldSkipOnRead(in T[]? value) => value is null or { Length: 0 };
    }

    [Test]
    [Arguments(0, """{"Never":0,"Reading":42}""")]
    [Arguments(43, """{"Never":43,"Default":43,"Reading":42}""")]
    public async Task BuiltInPoliciesApplyToConstructorArguments(int incoming, string expectedJson)
    {
        BuiltInSkipData value = JsonSerializerTS.Deserialize<BuiltInSkipData>(
            $$"""{"Never":{{incoming}},"Always":{{incoming}},"Default":{{incoming}},"Null":null,"Writing":{{incoming}},"Reading":{{incoming}}}""")!;

        await Assert.That(value.Never).IsEqualTo(incoming);
        await Assert.That(value.Always).IsEqualTo(42);
        await Assert.That(value.Default).IsEqualTo(incoming);
        await Assert.That(value.Null).IsNull();
        await Assert.That(value.Writing).IsEqualTo(incoming);
        await Assert.That(value.Reading).IsEqualTo(42);
        await Assert.That(JsonSerializerTS.Serialize(value)).IsEqualTo(expectedJson);
    }

    [GenerateShape]
    public partial record BuiltInSkipData(
        [property: PropertyShape(SkipCondition = PropertySkipCondition.Never)] int Never = 42,
        [property: PropertyShape(SkipCondition = PropertySkipCondition.Always)] int Always = 42,
        [property: PropertyShape(SkipCondition = PropertySkipCondition.WhenWritingDefault)] int Default = 42,
        [property: PropertyShape(SkipCondition = PropertySkipCondition.WhenWritingNull)] string? Null = "initial",
        [property: PropertyShape(SkipCondition = PropertySkipCondition.WhenWriting)] int Writing = 42,
        [property: PropertyShape(SkipCondition = PropertySkipCondition.WhenReading)] int Reading = 42);
}
