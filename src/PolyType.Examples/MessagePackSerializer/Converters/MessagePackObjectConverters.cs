using MessagePack;
using PolyType.Abstractions;
using PolyType.MessagePackHelpers;
using SerializerFoundation;
using System.Runtime.CompilerServices;

namespace PolyType.Examples.MessagePackSerializer.Converters;

internal delegate void MessagePackWriteMember<T>(ref ArrayPoolListWriteBuffer writer, ref T value, int depth);
internal delegate void MessagePackReadMember<T>(ref ReadOnlySpanReadBuffer reader, ref T value, int depth);

internal sealed record MessagePackMember<T>(byte[] Key, MessagePackWriteMember<T>? Write, MessagePackReadMember<T>? Read);

internal abstract class MessagePackObjectConverter<T>(MessagePackWriteMember<T>[] writers) : MessagePackConverter<T>
{
    internal sealed override void Write(ref ArrayPoolListWriteBuffer writer, T value, int depth)
    {
        if (value is null)
        {
            writer.WriteNil();
            return;
        }

        depth = MessagePackTokens.Descend(depth);
        writer.WriteMapHeader(writers.Length);
        foreach (MessagePackWriteMember<T> write in writers)
        {
            write(ref writer, ref value, depth);
        }
    }

    private protected static void ReadMembers<TState>(ref ReadOnlySpanReadBuffer reader, ref TState value, MessagePackMember<TState>[] members, int count, int depth)
    {
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> key = MessagePackTokens.ReadKey(ref reader);
            MessagePackReadMember<TState>? read = null;
            foreach (MessagePackMember<TState> member in members)
            {
                if (key.SequenceEqual(member.Key))
                {
                    read = member.Read;
                    break;
                }
            }

            if (read is null)
            {
                reader.Skip();
            }
            else
            {
                read(ref reader, ref value, depth);
            }
        }
    }
}

internal sealed class MessagePackDefaultObjectConverter<T>(MessagePackWriteMember<T>[] writers, MessagePackMember<T>[] readers, Func<T> create)
    : MessagePackObjectConverter<T>(writers)
{
    internal override T Read(ref ReadOnlySpanReadBuffer reader, int depth)
    {
        if (default(T) is null && reader.TryReadNil())
        {
            return default!;
        }

        depth = MessagePackTokens.Descend(depth);
        int count = MessagePackTokens.ReadMapCount(ref reader);
        T value = create();
        ReadMembers(ref reader, ref value, readers, count, depth);
        return value;
    }
}

internal sealed class MessagePackParameterizedObjectConverter<T, TState>(
    MessagePackWriteMember<T>[] writers,
    MessagePackMember<TState>[] parameters,
    IParameterShape[] requiredParameters,
    Func<TState> createState,
    Constructor<TState, T> construct) : MessagePackObjectConverter<T>(writers)
    where TState : IArgumentState
{
    internal override T Read(ref ReadOnlySpanReadBuffer reader, int depth)
    {
        if (default(T) is null && reader.TryReadNil())
        {
            return default!;
        }

        depth = MessagePackTokens.Descend(depth);
        int count = MessagePackTokens.ReadMapCount(ref reader);
        TState arguments = createState();
        try
        {
            ReadMembers(ref reader, ref arguments, parameters, count, depth);
            foreach (IParameterShape parameter in requiredParameters)
            {
                if (!arguments.IsArgumentSet(parameter.Position))
                {
                    ThrowMissingRequiredMember(parameter.Name);
                }
            }

            return construct(ref arguments);
        }
        finally
        {
            arguments.Return();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ThrowMissingRequiredMember(string name) =>
            throw new MessagePackSerializationException($"Missing required member '{name}'.");
    }
}
