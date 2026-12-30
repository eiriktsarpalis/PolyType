using MessagePack;
using PolyType.Abstractions;
using SerializerFoundation;
using System.Runtime.CompilerServices;

namespace PolyType.Examples.MessagePackSerializer.Converters;

internal sealed class MessagePackEnumConverter<T, TUnderlying>(MessagePackConverter<TUnderlying> underlying) : MessagePackConverter<T>
{
    internal override void Write(ref ArrayPoolListWriteBuffer writer, T value, int depth) =>
        underlying.Write(ref writer, Unsafe.As<T, TUnderlying>(ref value), depth);

    internal override T Read(ref ReadOnlySpanReadBuffer reader, int depth)
    {
        TUnderlying value = underlying.Read(ref reader, depth);
        return Unsafe.As<TUnderlying, T>(ref value);
    }
}

internal sealed class MessagePackOptionalConverter<T, TElement>(MessagePackConverter<TElement> element,
    OptionDeconstructor<T, TElement> deconstruct, Func<T> none, Func<TElement, T> some) : MessagePackConverter<T>
{
    internal override void Write(ref ArrayPoolListWriteBuffer writer, T value, int depth)
    {
        if (deconstruct(value, out TElement? item))
        {
            element.Write(ref writer, item, depth);
        }
        else
        {
            writer.WriteNil();
        }
    }

    internal override T Read(ref ReadOnlySpanReadBuffer reader, int depth) =>
        reader.TryReadNil() ? none() : some(element.Read(ref reader, depth));
}

internal sealed class MessagePackSurrogateConverter<T, TSurrogate>(MessagePackConverter<TSurrogate> surrogate,
    IMarshaler<T, TSurrogate> marshaler) : MessagePackConverter<T>
{
    internal override void Write(ref ArrayPoolListWriteBuffer writer, T value, int depth) =>
        surrogate.Write(ref writer, marshaler.Marshal(value)!, depth);

    internal override T Read(ref ReadOnlySpanReadBuffer reader, int depth) =>
        marshaler.Unmarshal(surrogate.Read(ref reader, depth))!;
}
