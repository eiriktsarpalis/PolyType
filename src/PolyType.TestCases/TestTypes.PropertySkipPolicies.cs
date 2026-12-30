using System.Runtime.Serialization;
using System.Text.Json.Serialization;

namespace PolyType.Tests;

[GenerateShape]
public partial class PropertySkipPoco
{
    [DataMember(EmitDefaultValue = false)]
    public int Unconfigured { get; set; }

    [PropertyShape(SkipCondition = PropertySkipCondition.Never)]
    public int Never { get; set; }

    [PropertyShape(SkipCondition = PropertySkipCondition.Always)]
    [JsonIgnore]
    public int? Always { get; set; }

    [PropertyShape(SkipCondition = PropertySkipCondition.WhenWritingDefault)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int WhenWritingDefault { get; set; }

    [PropertyShape(SkipCondition = PropertySkipCondition.WhenWritingNull)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WhenWritingNull { get; set; }

    [PropertyShape(SkipCondition = PropertySkipCondition.WhenWriting)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWriting)]
    public int? WhenWriting { get; set; }

    [PropertyShape(SkipCondition = PropertySkipCondition.WhenReading)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenReading)]
    public int WhenReading { get; set; }

    [PropertyShape(SkipCondition = PropertySkipCondition.WhenWritingNull)]
    public int NullOnValueType { get; set; }

    [PropertyShape(SkipCondition = PropertySkipCondition.WhenWritingDefault)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int? OptionalDefault { get; set; }

    [PropertyShape(SkipPolicy = typeof(SkipEmptyStringPolicy))]
    public string? Custom { get; set; } = "initial";

    [PropertyShape(SkipPolicy = typeof(SkipEmptyStringPolicy))]
    public string NonNullableCustom { get; set; } = "initial";
}

[GenerateShape]
public partial record PropertySkipRecord(
    [property: PropertyShape(Name = "value", SkipPolicy = typeof(SkipNegativeIntPolicy))]
    [property: JsonPropertyName("value")]
    int Value = 42)
{
    [PropertyShape(SkipPolicy = typeof(SkipNegativeIntPolicy))]
    public int Initializer { get; init; } = 42;

    [PropertyShape(SkipCondition = PropertySkipCondition.WhenReading)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenReading)]
    public int IgnoredInitializer { get; init; }

    [PropertyShape(SkipCondition = PropertySkipCondition.WhenWritingDefault)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Field;

    [MethodShape]
    public int Echo(int value) => value;
}

[GenerateShape]
public partial class PropertySkipRequired([ParameterShape(IsRequired = true)] int value = 42)
{
    [PropertyShape(IsRequired = true, SkipPolicy = typeof(SkipNegativeIntPolicy))]
    public int Value { get; } = value;
}

[GenerateShape]
public partial class PropertySkipRequiredMember
{
    [PropertyShape(IsRequired = true, SkipPolicy = typeof(SkipNegativeIntPolicy))]
    public int Value { get; set; }
}

[GenerateShape]
[DataContract]
public partial class PropertySkipContract
{
    [DataMember(EmitDefaultValue = false)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Mapped { get; set; }

    [DataMember(EmitDefaultValue = false)]
    [PropertyShape(Name = "renamed", SkipCondition = PropertySkipCondition.WhenWritingDefault)]
    [JsonPropertyName("renamed")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Renamed { get; set; }

    [DataMember(EmitDefaultValue = false)]
    [PropertyShape(SkipCondition = PropertySkipCondition.Never)]
    public int ExplicitNever { get; set; }

    [DataMember(EmitDefaultValue = false)]
    [PropertyShape(SkipPolicy = typeof(SkipNegativeIntPolicy))]
    public int Custom { get; set; }

    [DataMember]
    public int EmitsDefault { get; set; }
}

public sealed class SkipEmptyStringPolicy : IPropertySkipPolicy<string>
{
    public bool ShouldSkipOnWrite(in string? value) => string.IsNullOrEmpty(value);
    public bool ShouldSkipOnRead(in string? value) => string.IsNullOrEmpty(value);
}

public readonly struct SkipNegativeIntPolicy : IPropertySkipPolicy<int>
{
    public bool ShouldSkipOnWrite(in int value) => value < 0;
    public bool ShouldSkipOnRead(in int value) => value < 0;
}

[GenerateShape]
[DataContract]
public partial record PropertySkipOverrideContract(
    [property: DataMember(Name = "ignored", EmitDefaultValue = false)]
    [property: PropertyShape] int Value = 42)
{
    [DataMember(Name = "ignored", EmitDefaultValue = false)]
    [PropertyShape(Name = "renamed")]
    [JsonPropertyName("renamed")]
    public int Renamed { get; init; } = 43;

    [DataMember(EmitDefaultValue = false)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Mapped { get; init; } = 44;

    [DataMember(EmitDefaultValue = false)]
    [PropertyShape]
    public int Field = 45;
}

[GenerateShape]
public partial record PropertySkipGenericRecord(
    [property: PropertyShape(SkipPolicy = typeof(SkipDefaultValuePolicy<>))] int Value = 42)
{
    [PropertyShape(SkipPolicy = typeof(SkipDefaultValuePolicy<>))]
    public string? Text { get; init; } = "initial";

    [PropertyShape(SkipPolicy = typeof(SkipEmptyArrayPolicy<>))]
    public int[] Items { get; init; } = [42];

    [PropertyShape(SkipPolicy = typeof(SkipEmptyDictionaryPolicy<,>))]
    public Dictionary<string, int[]> Mapping { get; init; } = new() { ["entry"] = [42] };

    [PropertyShape(SkipPolicy = typeof(SkipPolicyContainer<>.EmptyValuesPolicy<>))]
    public Dictionary<string, int[]> Nested { get; init; } = new() { ["entry"] = [42] };

    [PropertyShape(SkipPolicy = typeof(InheritedSkipDefaultValuePolicy<>))]
    public int Inherited { get; init; } = 42;
}

public class SkipDefaultValuePolicy<T> : IPropertySkipPolicy<T>
{
    public bool ShouldSkipOnWrite(in T? value) => EqualityComparer<T>.Default.Equals(value!, default!);
    public bool ShouldSkipOnRead(in T? value) => EqualityComparer<T>.Default.Equals(value!, default!);
}

public sealed class InheritedSkipDefaultValuePolicy<T> : SkipDefaultValuePolicy<T>;

public readonly struct SkipEmptyArrayPolicy<T> : IPropertySkipPolicy<T[]>
{
    public bool ShouldSkipOnWrite(in T[]? value) => value is null or { Length: 0 };
    public bool ShouldSkipOnRead(in T[]? value) => value is null or { Length: 0 };
}

public sealed class SkipEmptyDictionaryPolicy<TValue, TKey> : IPropertySkipPolicy<Dictionary<TKey, TValue>>
    where TKey : notnull
{
    public bool ShouldSkipOnWrite(in Dictionary<TKey, TValue>? value) => value is null or { Count: 0 };
    public bool ShouldSkipOnRead(in Dictionary<TKey, TValue>? value) => value is null or { Count: 0 };
}

public static class SkipPolicyContainer<TKey>
    where TKey : class
{
    public sealed class EmptyValuesPolicy<TElement> : IPropertySkipPolicy<Dictionary<TKey, TElement[]>>
    {
        public bool ShouldSkipOnWrite(in Dictionary<TKey, TElement[]>? value) => value is null or { Count: 0 };
        public bool ShouldSkipOnRead(in Dictionary<TKey, TElement[]>? value) => value is null or { Count: 0 };
    }
}
