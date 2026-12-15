namespace PolyType.FastPathCbor;

/// <summary>Generates a CBOR serialization implementation for the annotated partial type.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct)]
public sealed class GenerateCborAttribute : Attribute;

/// <summary>Generates a CBOR serialization witness for the specified type.</summary>
/// <param name="type">The closed type to serialize.</param>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, AllowMultiple = true)]
public sealed class GenerateCborForAttribute(Type type) : Attribute
{
    /// <summary>Gets the serialized type.</summary>
    public Type Type { get; } = type;
}

/// <summary>Generates a CBOR serialization witness for the specified type.</summary>
/// <typeparam name="T">The closed type to serialize.</typeparam>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, AllowMultiple = true)]
public sealed class GenerateCborForAttribute<T> : Attribute;
