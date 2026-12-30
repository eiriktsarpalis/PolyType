using PolyType.Abstractions;
using PolyType.Examples.MessagePackSerializer.Converters;
using PolyType.Utilities;

namespace PolyType.Examples.MessagePackSerializer;

/// <summary>Builds reusable map-based MessagePack converters from PolyType shapes.</summary>
public static partial class MessagePackSerializer
{
    private static readonly MultiProviderTypeCache s_cache = new()
    {
        ValueBuilderFactory = context => new Builder(context),
        DelayedValueFactory = new DelayedMessagePackConverterFactory(),
    };

    /// <summary>Gets the converter for a type with a generated shape.</summary>
    public static MessagePackConverter<T> CreateConverter<T>() where T : IShapeable<T> =>
        CreateConverter(T.GetTypeShape());

    /// <summary>Gets the converter for a type from a generated shape witness.</summary>
    public static MessagePackConverter<T> CreateConverter<T, TWitness>() where TWitness : IShapeable<T> =>
        CreateConverter(TWitness.GetTypeShape());

    /// <summary>Gets the converter for an explicitly supplied shape.</summary>
    public static MessagePackConverter<T> CreateConverter<T>(ITypeShape<T> shape) =>
        (MessagePackConverter<T>)s_cache.GetOrAdd(shape)!;
}
