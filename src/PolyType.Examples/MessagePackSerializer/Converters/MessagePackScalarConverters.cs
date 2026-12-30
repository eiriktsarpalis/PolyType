using MessagePack;
using SerializerFoundation;

namespace PolyType.Examples.MessagePackSerializer.Converters;

internal static class MessagePackScalarConverters
{
    private static readonly Dictionary<Type, object> s_scalars = new()
    {
        [typeof(bool)] = new BooleanConverter(),
        [typeof(byte)] = new ByteConverter(),
        [typeof(sbyte)] = new SByteConverter(),
        [typeof(short)] = new Int16Converter(),
        [typeof(ushort)] = new UInt16Converter(),
        [typeof(int)] = new Int32Converter(),
        [typeof(uint)] = new UInt32Converter(),
        [typeof(long)] = new Int64Converter(),
        [typeof(ulong)] = new UInt64Converter(),
        [typeof(char)] = new CharConverter(),
        [typeof(float)] = new SingleConverter(),
        [typeof(double)] = new DoubleConverter(),
        [typeof(string)] = new StringConverter(),
        [typeof(DateTime)] = new DateTimeConverter(),
        [typeof(byte[])] = new BinaryConverter(),
    };

    public static object? GetConverter(Type type) =>
        s_scalars.TryGetValue(type, out object? converter) ? converter : null;

    private sealed class BooleanConverter : MessagePackConverter<bool>
    {
        internal override void Write(ref ArrayPoolListWriteBuffer writer, bool value, int depth) => writer.WriteBoolean(value);
        internal override bool Read(ref ReadOnlySpanReadBuffer reader, int depth) => reader.ReadBoolean();
    }

    private sealed class ByteConverter : MessagePackConverter<byte>
    {
        internal override void Write(ref ArrayPoolListWriteBuffer writer, byte value, int depth) => writer.WriteByte(value);
        internal override byte Read(ref ReadOnlySpanReadBuffer reader, int depth) => reader.ReadByte();
    }

    private sealed class SByteConverter : MessagePackConverter<sbyte>
    {
        internal override void Write(ref ArrayPoolListWriteBuffer writer, sbyte value, int depth) => writer.WriteSByte(value);
        internal override sbyte Read(ref ReadOnlySpanReadBuffer reader, int depth) => reader.ReadSByte();
    }

    private sealed class Int16Converter : MessagePackConverter<short>
    {
        internal override void Write(ref ArrayPoolListWriteBuffer writer, short value, int depth) => writer.WriteInt16(value);
        internal override short Read(ref ReadOnlySpanReadBuffer reader, int depth) => reader.ReadInt16();
    }

    private sealed class UInt16Converter : MessagePackConverter<ushort>
    {
        internal override void Write(ref ArrayPoolListWriteBuffer writer, ushort value, int depth) => writer.WriteUInt16(value);
        internal override ushort Read(ref ReadOnlySpanReadBuffer reader, int depth) => reader.ReadUInt16();
    }

    private sealed class Int32Converter : MessagePackConverter<int>
    {
        internal override void Write(ref ArrayPoolListWriteBuffer writer, int value, int depth) => writer.WriteInt32(value);
        internal override int Read(ref ReadOnlySpanReadBuffer reader, int depth) => reader.ReadInt32();
    }

    private sealed class UInt32Converter : MessagePackConverter<uint>
    {
        internal override void Write(ref ArrayPoolListWriteBuffer writer, uint value, int depth) => writer.WriteUInt32(value);
        internal override uint Read(ref ReadOnlySpanReadBuffer reader, int depth) => reader.ReadUInt32();
    }

    private sealed class Int64Converter : MessagePackConverter<long>
    {
        internal override void Write(ref ArrayPoolListWriteBuffer writer, long value, int depth) => writer.WriteInt64(value);
        internal override long Read(ref ReadOnlySpanReadBuffer reader, int depth) => reader.ReadInt64();
    }

    private sealed class UInt64Converter : MessagePackConverter<ulong>
    {
        internal override void Write(ref ArrayPoolListWriteBuffer writer, ulong value, int depth) => writer.WriteUInt64(value);
        internal override ulong Read(ref ReadOnlySpanReadBuffer reader, int depth) => reader.ReadUInt64();
    }

    private sealed class CharConverter : MessagePackConverter<char>
    {
        internal override void Write(ref ArrayPoolListWriteBuffer writer, char value, int depth) => writer.WriteChar(value);
        internal override char Read(ref ReadOnlySpanReadBuffer reader, int depth) => reader.ReadChar();
    }

    private sealed class SingleConverter : MessagePackConverter<float>
    {
        internal override void Write(ref ArrayPoolListWriteBuffer writer, float value, int depth) => writer.WriteSingle(value);
        internal override float Read(ref ReadOnlySpanReadBuffer reader, int depth) => reader.ReadSingle();
    }

    private sealed class DoubleConverter : MessagePackConverter<double>
    {
        internal override void Write(ref ArrayPoolListWriteBuffer writer, double value, int depth) => writer.WriteDouble(value);
        internal override double Read(ref ReadOnlySpanReadBuffer reader, int depth) => reader.ReadDouble();
    }

    private sealed class StringConverter : MessagePackConverter<string?>
    {
        internal override void Write(ref ArrayPoolListWriteBuffer writer, string? value, int depth) => writer.WriteString(value);
        internal override string? Read(ref ReadOnlySpanReadBuffer reader, int depth) => reader.ReadString();
    }

    private sealed class DateTimeConverter : MessagePackConverter<DateTime>
    {
        internal override void Write(ref ArrayPoolListWriteBuffer writer, DateTime value, int depth) => writer.WriteTimestamp(value);
        internal override DateTime Read(ref ReadOnlySpanReadBuffer reader, int depth) => reader.ReadTimestamp();
    }

    private sealed class BinaryConverter : MessagePackConverter<byte[]?>
    {
        internal override void Write(ref ArrayPoolListWriteBuffer writer, byte[]? value, int depth)
        {
            if (value is null)
            {
                writer.WriteNil();
            }
            else
            {
                writer.WriteBinary(value);
            }
        }

        internal override byte[]? Read(ref ReadOnlySpanReadBuffer reader, int depth) =>
            reader.TryReadNil() ? null : reader.ReadBinary();
    }
}
