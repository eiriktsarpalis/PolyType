using MessagePack;
using PolyType.Abstractions;
using PolyType.MessagePackHelpers;
using SerializerFoundation;

namespace PolyType.Examples.MessagePackSerializer.Converters;

internal abstract class MessagePackDictionaryConverter<T, TKey, TValue>(
    MessagePackConverter<TKey> keyConverter,
    MessagePackConverter<TValue> valueConverter,
    Func<T, IReadOnlyDictionary<TKey, TValue>> getDictionary) : MessagePackConverter<T>
{
    private protected readonly MessagePackConverter<TKey> _keyConverter = keyConverter;
    private protected readonly MessagePackConverter<TValue> _valueConverter = valueConverter;

    internal sealed override void Write(ref ArrayPoolListWriteBuffer writer, T value, int depth)
    {
        if (value is null)
        {
            writer.WriteNil();
            return;
        }

        depth = MessagePackTokens.Descend(depth);
        IReadOnlyDictionary<TKey, TValue> entries = getDictionary(value);
        writer.WriteMapHeader(entries.Count);
        foreach (KeyValuePair<TKey, TValue> entry in entries)
        {
            _keyConverter.Write(ref writer, entry.Key, depth);
            _valueConverter.Write(ref writer, entry.Value, depth);
        }
    }
}

internal sealed class MessagePackMutableDictionaryConverter<T, TKey, TValue>(
    MessagePackConverter<TKey> keyConverter,
    MessagePackConverter<TValue> valueConverter,
    Func<T, IReadOnlyDictionary<TKey, TValue>> getDictionary,
    MutableCollectionConstructor<TKey, T> create,
    DictionaryInserter<T, TKey, TValue> insert)
    : MessagePackDictionaryConverter<T, TKey, TValue>(keyConverter, valueConverter, getDictionary)
{
    internal override T Read(ref ReadOnlySpanReadBuffer reader, int depth)
    {
        if (default(T) is null && reader.TryReadNil())
        {
            return default!;
        }

        depth = MessagePackTokens.Descend(depth);
        int count = MessagePackTokens.ReadMapCount(ref reader);
        T result = create(new() { Capacity = count });
        for (int i = 0; i < count; i++)
        {
            insert(ref result, _keyConverter.Read(ref reader, depth), _valueConverter.Read(ref reader, depth));
        }

        return result;
    }
}

internal sealed class MessagePackParameterizedDictionaryConverter<T, TKey, TValue>(
    MessagePackConverter<TKey> keyConverter,
    MessagePackConverter<TValue> valueConverter,
    Func<T, IReadOnlyDictionary<TKey, TValue>> getDictionary,
    ParameterizedCollectionConstructor<TKey, KeyValuePair<TKey, TValue>, T> construct)
    : MessagePackDictionaryConverter<T, TKey, TValue>(keyConverter, valueConverter, getDictionary)
{
    internal override T Read(ref ReadOnlySpanReadBuffer reader, int depth)
    {
        if (default(T) is null && reader.TryReadNil())
        {
            return default!;
        }

        depth = MessagePackTokens.Descend(depth);
        int count = MessagePackTokens.ReadMapCount(ref reader);
        KeyValuePair<TKey, TValue>[] entries = new KeyValuePair<TKey, TValue>[count];
        for (int i = 0; i < count; i++)
        {
            entries[i] = new(_keyConverter.Read(ref reader, depth), _valueConverter.Read(ref reader, depth));
        }

        return construct(entries);
    }
}
