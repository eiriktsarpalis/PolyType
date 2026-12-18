using PolyType.Examples.JsonSerializer;
using System.Text.Json;

namespace PolyType.Tests;

public abstract class PropertySkipPolicyTests(ProviderUnderTest providerUnderTest)
{
    [Theory]
    [InlineData(nameof(PropertySkipPoco.Unconfigured), 0, null, null)]
    [InlineData(nameof(PropertySkipPoco.Never), 0, null, null)]
    [InlineData(nameof(PropertySkipPoco.Always), 42, true, true)]
    [InlineData(nameof(PropertySkipPoco.WhenWritingDefault), 0, true, false)]
    [InlineData(nameof(PropertySkipPoco.WhenWritingDefault), 42, false, false)]
    [InlineData(nameof(PropertySkipPoco.WhenWritingNull), null, true, false)]
    [InlineData(nameof(PropertySkipPoco.WhenWritingNull), "", false, false)]
    [InlineData(nameof(PropertySkipPoco.WhenWriting), 42, true, false)]
    [InlineData(nameof(PropertySkipPoco.WhenReading), 42, false, true)]
    [InlineData(nameof(PropertySkipPoco.NullOnValueType), 0, false, false)]
    [InlineData(nameof(PropertySkipPoco.OptionalDefault), null, true, false)]
    [InlineData(nameof(PropertySkipPoco.OptionalDefault), 0, false, false)]
    [InlineData(nameof(PropertySkipPoco.Custom), null, true, true)]
    [InlineData(nameof(PropertySkipPoco.Custom), "", true, true)]
    [InlineData(nameof(PropertySkipPoco.Custom), "text", false, false)]
    public void PropertyPolicies_MatchConfiguredConditions(string propertyName, object? value, bool? skipWrite, bool? skipRead)
    {
        var shape = (IObjectTypeShape<PropertySkipPoco>)providerUnderTest.Provider.GetTypeShapeOrThrow<PropertySkipPoco>();
        IPropertyShape property = shape.Properties.Single(p => p.Name == propertyName);
        property.Accept(new PolicyAssertionVisitor(value, skipWrite, skipRead));
    }

    [Theory]
    [InlineData(0, """{"Unconfigured":0,"Never":0,"WhenReading":0,"NullOnValueType":0,"Custom":"initial","NonNullableCustom":"initial"}""")]
    [InlineData(42, """{"Unconfigured":42,"Never":42,"WhenWritingDefault":42,"WhenWritingNull":"text","WhenReading":42,"NullOnValueType":42,"OptionalDefault":0,"Custom":"initial","NonNullableCustom":"initial"}""")]
    public void JsonPolicies_ApplyBuiltInConditions(int value, string expectedJson)
    {
        var converter = JsonSerializerTS.CreateConverter<PropertySkipPoco>(providerUnderTest.Provider);
        PropertySkipPoco original = new()
        {
            Unconfigured = value,
            Never = value,
            Always = value,
            WhenWritingDefault = value,
            WhenWritingNull = value == 0 ? null : "text",
            WhenWriting = value,
            WhenReading = value,
            NullOnValueType = value,
            OptionalDefault = value == 0 ? null : 0,
        };

        Assert.Equal(expectedJson, converter.Serialize(original));

        PropertySkipPoco decoded = converter.Deserialize($$"""
            {"Unconfigured":{{value}},"Never":{{value}},"Always":{{value}},"WhenWritingDefault":{{value}},"WhenWritingNull":null,"WhenWriting":{{value}},"WhenReading":{{value}},"NullOnValueType":{{value}},"OptionalDefault":0}
            """)!;
        Assert.Equal(value, decoded.Unconfigured);
        Assert.Equal(value, decoded.Never);
        Assert.Null(decoded.Always);
        Assert.Equal(value, decoded.WhenWritingDefault);
        Assert.Null(decoded.WhenWritingNull);
        Assert.Equal(value, decoded.WhenWriting);
        Assert.Equal(0, decoded.WhenReading);
        Assert.Equal(value, decoded.NullOnValueType);
        Assert.Equal(0, decoded.OptionalDefault);

        Assert.Throws<InvalidOperationException>(() => converter.Deserialize("""{"Always":"not an integer"}"""));
        Assert.Throws<InvalidOperationException>(() => converter.Deserialize("""{"WhenReading":"not an integer"}"""));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("retained")]
    public void JsonPolicies_CustomChecksPrecedeNullabilityValidation(string? value)
    {
        var converter = JsonSerializerTS.CreateConverter<PropertySkipPoco>(providerUnderTest.Provider);
        PropertySkipPoco original = new() { Custom = value, NonNullableCustom = value! };
        using JsonDocument document = JsonDocument.Parse(converter.Serialize(original));
        bool skipped = string.IsNullOrEmpty(value);
        Assert.Equal(!skipped, document.RootElement.TryGetProperty(nameof(PropertySkipPoco.Custom), out _));
        Assert.Equal(!skipped, document.RootElement.TryGetProperty(nameof(PropertySkipPoco.NonNullableCustom), out _));

        string encodedValue = System.Text.Json.JsonSerializer.Serialize(value);
        PropertySkipPoco decoded = converter.Deserialize($$"""{"Custom":{{encodedValue}},"NonNullableCustom":{{encodedValue}}}""")!;
        Assert.Equal(skipped ? "initial" : value, decoded.Custom);
        Assert.Equal(skipped ? "initial" : value, decoded.NonNullableCustom);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(43)]
    public void ConstructorPolicies_LeaveSkippedArgumentsUnset(int value)
    {
        var converter = JsonSerializerTS.CreateConverter<PropertySkipRecord>(providerUnderTest.Provider);
        PropertySkipRecord decoded = converter.Deserialize($$"""{"value":{{value}},"Initializer":{{value}},"IgnoredInitializer":{{value}},"Field":0}""")!;
        Assert.Equal(value < 0 ? 42 : value, decoded.Value);
        Assert.Equal(value < 0 ? 42 : value, decoded.Initializer);
        Assert.Equal(0, decoded.IgnoredInitializer);
        Assert.DoesNotContain("\"Field\"", converter.Serialize(decoded));

        var shape = (IObjectTypeShape<PropertySkipRecord>)providerUnderTest.Provider.GetTypeShapeOrThrow<PropertySkipRecord>();
        foreach (IParameterShape parameter in shape.Constructor!.Parameters.Where(p => p.Name is "value" or nameof(PropertySkipRecord.Initializer)))
        {
            parameter.Accept(new PolicyAssertionVisitor(value, value < 0, value < 0));
        }

        shape.Methods.Single(m => m.Name == nameof(PropertySkipRecord.Echo)).Parameters[0]
            .Accept(new PolicyAssertionVisitor(value, null, null));

        var requiredConstructor = JsonSerializerTS.CreateConverter<PropertySkipRequired>(providerUnderTest.Provider);
        var requiredMember = JsonSerializerTS.CreateConverter<PropertySkipRequiredMember>(providerUnderTest.Provider);
        string input = $$"""{"Value":{{value}}}""";
        if (value < 0)
        {
            Assert.Throws<KeyNotFoundException>(() => requiredConstructor.Deserialize(input));
            Assert.Throws<KeyNotFoundException>(() => requiredMember.Deserialize(input));
        }
        else
        {
            Assert.Equal(value, requiredConstructor.Deserialize(input)!.Value);
            Assert.Equal(value, requiredMember.Deserialize(input)!.Value);
        }
    }

    [Theory]
    [InlineData(0, """{"ExplicitNever":0,"Custom":0,"EmitsDefault":0}""")]
    [InlineData(42, """{"Mapped":42,"renamed":42,"ExplicitNever":42,"Custom":42,"EmitsDefault":42}""")]
    [InlineData(-1, """{"Mapped":-1,"renamed":-1,"ExplicitNever":-1,"EmitsDefault":-1}""")]
    public void DataContractPolicies_RespectExplicitOverrides(int value, string expectedJson)
    {
        var converter = JsonSerializerTS.CreateConverter<PropertySkipContract>(providerUnderTest.Provider);
        PropertySkipContract original = new() { Mapped = value, Renamed = value, ExplicitNever = value, Custom = value, EmitsDefault = value };
        Assert.Equal(expectedJson, converter.Serialize(original));

        PropertySkipContract decoded = converter.Deserialize($$"""{"Mapped":{{value}},"renamed":{{value}},"ExplicitNever":{{value}},"Custom":{{value}},"EmitsDefault":{{value}}}""")!;
        Assert.Equal(value, decoded.Mapped);
        Assert.Equal(value, decoded.Renamed);
        Assert.Equal(value, decoded.ExplicitNever);
        Assert.Equal(value < 0 ? 0 : value, decoded.Custom);
        Assert.Equal(value, decoded.EmitsDefault);

        var shape = (IObjectTypeShape<PropertySkipContract>)providerUnderTest.Provider.GetTypeShapeOrThrow<PropertySkipContract>();
        shape.Properties.Single(p => p.Name == nameof(PropertySkipContract.ExplicitNever)).Accept(new PolicyAssertionVisitor(0, null, null));
        shape.Properties.Single(p => p.Name == nameof(PropertySkipContract.EmitsDefault)).Accept(new PolicyAssertionVisitor(0, null, null));
    }

    private sealed class PolicyAssertionVisitor(object? value, bool? skipWrite, bool? skipRead) : TypeShapeVisitor
    {
        public override object? VisitProperty<TDeclaringType, TPropertyType>(IPropertyShape<TDeclaringType, TPropertyType> property, object? state)
        {
            Check(property.SkipPolicy);
            return null;
        }

        public override object? VisitParameter<TArgumentState, TParameter>(IParameterShape<TArgumentState, TParameter> parameter, object? state)
        {
            Check(parameter.SkipPolicy);
            return null;
        }

        private void Check<T>(IPropertySkipPolicy<T>? policy)
        {
            if (skipWrite is null)
            {
                Assert.Null(policy);
                return;
            }

            Assert.NotNull(policy);
            T? typedValue = (T?)value;
            Assert.Equal(skipWrite, policy.ShouldSkipOnWrite(in typedValue));
            Assert.Equal(skipRead, policy.ShouldSkipOnRead(in typedValue));
        }
    }

    public sealed class Reflection() : PropertySkipPolicyTests(ReflectionProviderUnderTest.NoEmit);
    public sealed class ReflectionEmit() : PropertySkipPolicyTests(ReflectionProviderUnderTest.Emit);
    public sealed class SourceGen() : PropertySkipPolicyTests(SourceGenProviderUnderTest.Default);
}

public abstract class OpenGenericPropertySkipPolicyTests(ProviderUnderTest providerUnderTest)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OpenGenericPolicies_ApplyToPropertiesAndConstructorArguments(bool skip)
    {
        var converter = JsonSerializerTS.CreateConverter<PropertySkipGenericRecord>(providerUnderTest.Provider);
        PropertySkipGenericRecord defaults = new();
        string retainedJson = """{"Value":42,"Text":"initial","Items":[42],"Mapping":{"entry":[42]},"Nested":{"entry":[42]},"Inherited":42}""";
        string skippedJson = """{"Value":0,"Text":null,"Items":[],"Mapping":{},"Nested":{},"Inherited":0}""";
        PropertySkipGenericRecord original = skip
            ? new(0) { Text = null, Items = [], Mapping = new(), Nested = new(), Inherited = 0 }
            : defaults;

        Assert.Equal(skip ? "{}" : retainedJson, converter.Serialize(original));

        PropertySkipGenericRecord decoded = converter.Deserialize(skip ? skippedJson : retainedJson)!;
        Assert.Equal(defaults.Value, decoded.Value);
        Assert.Equal(defaults.Text, decoded.Text);
        Assert.Equal(defaults.Items, decoded.Items);
        Assert.Equal(defaults.Mapping["entry"], decoded.Mapping["entry"]);
        Assert.Equal(defaults.Nested["entry"], decoded.Nested["entry"]);
        Assert.Equal(defaults.Inherited, decoded.Inherited);
        Assert.Equal(retainedJson, converter.Serialize(decoded));
    }

    public sealed class Reflection() : OpenGenericPropertySkipPolicyTests(ReflectionProviderUnderTest.NoEmit);
    public sealed class ReflectionEmit() : OpenGenericPropertySkipPolicyTests(ReflectionProviderUnderTest.Emit);
    public sealed class SourceGen() : OpenGenericPropertySkipPolicyTests(SourceGenProviderUnderTest.Default);
}

public abstract class DataMemberPropertySkipResolutionTests(ProviderUnderTest providerUnderTest)
{
    [Theory]
    [InlineData(0, """{"Value":0,"renamed":0,"Field":0}""")]
    [InlineData(42, """{"Value":42,"renamed":42,"Mapped":42,"Field":42}""")]
    public void DataMemberSkipping_IsConsultedOnlyWithOtherDataMemberSettings(int value, string expectedJson)
    {
        var converter = JsonSerializerTS.CreateConverter<PropertySkipOverrideContract>(providerUnderTest.Provider);
        PropertySkipOverrideContract original = new(value) { Renamed = value, Mapped = value, Field = value };
        Assert.Equal(expectedJson, converter.Serialize(original));

        PropertySkipOverrideContract decoded = converter.Deserialize($$"""{"Value":{{value}},"renamed":{{value}},"Mapped":{{value}},"Field":{{value}}}""")!;
        Assert.Equal(value, decoded.Value);
        Assert.Equal(value, decoded.Renamed);
        Assert.Equal(value, decoded.Mapped);
        Assert.Equal(value, decoded.Field);

        var shape = (IObjectTypeShape<PropertySkipOverrideContract>)providerUnderTest.Provider.GetTypeShapeOrThrow<PropertySkipOverrideContract>();
        foreach (IPropertyShape property in shape.Properties.Where(p => p.Name != nameof(PropertySkipOverrideContract.Mapped)))
        {
            Assert.Null(((IPropertyShape<PropertySkipOverrideContract, int>)property).SkipPolicy);
        }

        foreach (IParameterShape parameter in shape.Constructor!.Parameters.Where(p => p.Name != nameof(PropertySkipOverrideContract.Mapped)))
        {
            parameter.Accept(new AssertNoPolicyVisitor());
        }
    }

    private sealed class AssertNoPolicyVisitor : TypeShapeVisitor
    {
        public override object? VisitParameter<TArgumentState, TParameter>(IParameterShape<TArgumentState, TParameter> parameter, object? state)
        {
            Assert.Null(parameter.SkipPolicy);
            return null;
        }
    }

    public sealed class Reflection() : DataMemberPropertySkipResolutionTests(ReflectionProviderUnderTest.NoEmit);
    public sealed class ReflectionEmit() : DataMemberPropertySkipResolutionTests(ReflectionProviderUnderTest.Emit);
    public sealed class SourceGen() : DataMemberPropertySkipResolutionTests(SourceGenProviderUnderTest.Default);
}

public class InvalidPropertySkipPolicyTests
{
    [Theory]
    [InlineData(typeof(ConflictingConfiguration))]
    [InlineData(typeof(InvalidCondition))]
    [InlineData(typeof(MismatchedPolicy))]
    [InlineData(typeof(PolicyWithoutDefaultConstructor))]
    [InlineData(typeof(AbstractPolicy))]
    public void ReflectionProviders_RejectInvalidConfigurations(Type type)
    {
        foreach (ProviderUnderTest provider in new[] { ReflectionProviderUnderTest.NoEmit, ReflectionProviderUnderTest.Emit })
        {
            var shape = (IObjectTypeShape)provider.Provider.GetTypeShapeOrThrow(type);
            Assert.Throws<InvalidOperationException>(() => shape.Properties);
        }
    }

    public class ConflictingConfiguration
    {
        [PropertyShape(SkipCondition = PropertySkipCondition.Never, SkipPolicy = typeof(SkipNegativeIntPolicy))]
        public int Value { get; set; }
    }

    public class InvalidCondition
    {
        [PropertyShape(SkipCondition = (PropertySkipCondition)100)]
        public int Value { get; set; }
    }

    public class MismatchedPolicy
    {
        [PropertyShape(SkipPolicy = typeof(SkipEmptyStringPolicy))]
        public int Value { get; set; }
    }

    public class PolicyWithoutDefaultConstructor
    {
        [PropertyShape(SkipPolicy = typeof(CustomPolicy))]
        public int Value { get; set; }

        public sealed class CustomPolicy(int ignored) : IPropertySkipPolicy<int>
        {
            public bool ShouldSkipOnWrite(in int value) => value == ignored;
            public bool ShouldSkipOnRead(in int value) => value == ignored;
        }
    }

    public class AbstractPolicy
    {
        [PropertyShape(SkipPolicy = typeof(CustomPolicy))]
        public int Value { get; set; }

        public abstract class CustomPolicy : IPropertySkipPolicy<int>
        {
            public bool ShouldSkipOnWrite(in int value) => false;
            public bool ShouldSkipOnRead(in int value) => false;
        }
    }

    [Theory]
    [InlineData(typeof(UnboundGenericPolicy))]
    [InlineData(typeof(MismatchedGenericPolicy))]
    [InlineData(typeof(UnsatisfiedGenericConstraint))]
    public void ReflectionProviders_RejectUnresolvableOpenGenericPolicies(Type type)
    {
        foreach (ProviderUnderTest provider in new[] { ReflectionProviderUnderTest.NoEmit, ReflectionProviderUnderTest.Emit })
        {
            var shape = (IObjectTypeShape)provider.Provider.GetTypeShapeOrThrow(type);
            InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => shape.Properties);
            Assert.Contains("open generic skip policy", exception.Message);
        }
    }

    public class UnboundGenericPolicy
    {
        [PropertyShape(SkipPolicy = typeof(CustomPolicy<,>))]
        public int Value { get; set; }

        public sealed class CustomPolicy<T, TUnused> : SkipDefaultValuePolicy<T>;
    }

    public class MismatchedGenericPolicy
    {
        [PropertyShape(SkipPolicy = typeof(SkipEmptyArrayPolicy<>))]
        public int Value { get; set; }
    }

    public class UnsatisfiedGenericConstraint
    {
        [PropertyShape(SkipPolicy = typeof(CustomPolicy<>))]
        public string? Value { get; set; }

        public sealed class CustomPolicy<T> : SkipDefaultValuePolicy<T>
            where T : struct;
    }
}
