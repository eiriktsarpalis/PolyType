using PolyType.Abstractions;
using PolyType.Utilities;
using SerializerFoundation;

namespace PolyType.Examples.MessagePackSerializer.Converters;

internal sealed class DelayedMessagePackConverterFactory : IDelayedValueFactory
{
    public DelayedValue Create<T>(ITypeShape<T> shape) =>
        new DelayedValue<MessagePackConverter<T>>(static self => new DelayedConverter<T>(self));

    private sealed class DelayedConverter<T>(DelayedValue<MessagePackConverter<T>> delayed) : MessagePackConverter<T>
    {
        internal override void Write(ref ArrayPoolListWriteBuffer writer, T value, int depth) =>
            delayed.Result.Write(ref writer, value, depth);

        internal override T Read(ref ReadOnlySpanReadBuffer reader, int depth) =>
            delayed.Result.Read(ref reader, depth);
    }
}
