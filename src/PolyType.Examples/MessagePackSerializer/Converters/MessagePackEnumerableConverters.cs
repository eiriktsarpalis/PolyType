using MessagePack;
using PolyType.Abstractions;
using PolyType.MessagePackHelpers;
using SerializerFoundation;

namespace PolyType.Examples.MessagePackSerializer.Converters;

internal sealed class MessagePackArrayConverter<TElement>(MessagePackConverter<TElement> elementConverter)
    : MessagePackConverter<TElement[]>
{
    internal override void Write(ref ArrayPoolListWriteBuffer writer, TElement[] value, int depth)
    {
        if (value is null)
        {
            writer.WriteNil();
            return;
        }

        depth = MessagePackTokens.Descend(depth);
        writer.WriteArrayHeader(value.Length);
        foreach (TElement element in value)
        {
            elementConverter.Write(ref writer, element, depth);
        }
    }

    internal override TElement[] Read(ref ReadOnlySpanReadBuffer reader, int depth) =>
        reader.TryReadNil() ? null! : ReadElements(ref reader, elementConverter, depth);

    internal static TElement[] ReadElements(ref ReadOnlySpanReadBuffer reader, MessagePackConverter<TElement> elementConverter, int depth)
    {
        depth = MessagePackTokens.Descend(depth);
        int count = MessagePackTokens.ReadArrayCount(ref reader);
        TElement[] result = count == 0 ? [] : new TElement[count];
        for (int i = 0; i < count; i++)
        {
            result[i] = elementConverter.Read(ref reader, depth);
        }

        return result;
    }
}

internal sealed class MessagePackListConverter<TElement>(MessagePackConverter<TElement> elementConverter)
    : MessagePackConverter<List<TElement>>
{
    internal override void Write(ref ArrayPoolListWriteBuffer writer, List<TElement> value, int depth)
    {
        if (value is null)
        {
            writer.WriteNil();
            return;
        }

        depth = MessagePackTokens.Descend(depth);
        writer.WriteArrayHeader(value.Count);
        foreach (TElement element in value)
        {
            elementConverter.Write(ref writer, element, depth);
        }
    }

    internal override List<TElement> Read(ref ReadOnlySpanReadBuffer reader, int depth)
    {
        if (reader.TryReadNil())
        {
            return null!;
        }

        depth = MessagePackTokens.Descend(depth);
        int count = MessagePackTokens.ReadArrayCount(ref reader);
        List<TElement> result = new(count);
        for (int i = 0; i < count; i++)
        {
            result.Add(elementConverter.Read(ref reader, depth));
        }

        return result;
    }
}

internal abstract class MessagePackEnumerableConverter<T, TElement>(
    MessagePackConverter<TElement> elementConverter,
    Func<T, IEnumerable<TElement>> getEnumerable) : MessagePackConverter<T>
{
    private protected readonly MessagePackConverter<TElement> _elementConverter = elementConverter;

    internal sealed override void Write(ref ArrayPoolListWriteBuffer writer, T value, int depth)
    {
        if (value is null)
        {
            writer.WriteNil();
            return;
        }

        depth = MessagePackTokens.Descend(depth);
        IEnumerable<TElement> elements = getEnumerable(value);
        if (!elements.TryGetNonEnumeratedCount(out int count))
        {
            TElement[] buffered = elements.ToArray();
            elements = buffered;
            count = buffered.Length;
        }

        writer.WriteArrayHeader(count);
        foreach (TElement element in elements)
        {
            _elementConverter.Write(ref writer, element, depth);
        }
    }
}

internal sealed class MessagePackMutableEnumerableConverter<T, TElement>(
    MessagePackConverter<TElement> elementConverter,
    Func<T, IEnumerable<TElement>> getEnumerable,
    MutableCollectionConstructor<TElement, T> create,
    EnumerableAppender<T, TElement> append)
    : MessagePackEnumerableConverter<T, TElement>(elementConverter, getEnumerable)
{
    internal override T Read(ref ReadOnlySpanReadBuffer reader, int depth)
    {
        if (default(T) is null && reader.TryReadNil())
        {
            return default!;
        }

        depth = MessagePackTokens.Descend(depth);
        int count = MessagePackTokens.ReadArrayCount(ref reader);
        T result = create(new() { Capacity = count });
        for (int i = 0; i < count; i++)
        {
            append(ref result, _elementConverter.Read(ref reader, depth));
        }

        return result;
    }
}

internal sealed class MessagePackParameterizedEnumerableConverter<T, TElement>(
    MessagePackConverter<TElement> elementConverter,
    Func<T, IEnumerable<TElement>> getEnumerable,
    ParameterizedCollectionConstructor<TElement, TElement, T> construct)
    : MessagePackEnumerableConverter<T, TElement>(elementConverter, getEnumerable)
{
    internal override T Read(ref ReadOnlySpanReadBuffer reader, int depth) =>
        default(T) is null && reader.TryReadNil()
            ? default!
            : construct(MessagePackArrayConverter<TElement>.ReadElements(ref reader, _elementConverter, depth));
}
