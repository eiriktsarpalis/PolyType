using Microsoft.CodeAnalysis;

namespace PolyType.FastPathCbor.SourceGenerator;

internal static class ScalarTypes
{
    public static (string Write, string Read)? Get(ITypeSymbol type)
    {
        string? method = type.SpecialType switch
        {
            SpecialType.System_Boolean => "Boolean",
            SpecialType.System_SByte or SpecialType.System_Int16 or SpecialType.System_Int32 => "Int32",
            SpecialType.System_Int64 => "Int64",
            SpecialType.System_Byte or SpecialType.System_UInt16 or SpecialType.System_UInt32 => "UInt32",
            SpecialType.System_UInt64 => "UInt64",
            SpecialType.System_Single => "Single",
            SpecialType.System_Double => "Double",
            SpecialType.System_Decimal => "Decimal",
            _ => null,
        };
        if (method is not null)
        {
            return ($"writer.Write{method}(value);", $"return ({type.ToDisplayString()})reader.Read{method}();");
        }

        return type.ToDisplayString() switch
        {
            "string" => ("writer.WriteTextString(value);", "return reader.ReadTextString();"),
            "char" => ("writer.WriteTextString(stackalloc char[] { value });", "return reader.ReadTextString()[0];"),
            "byte[]" => ("writer.WriteByteString(value);", "return reader.ReadByteString();"),
            "System.Half" => ("writer.WriteHalf(value);", "return reader.ReadHalf();"),
            "System.Numerics.BigInteger" => ("writer.WriteBigInteger(value);", "return reader.ReadBigInteger();"),
            "System.Int128" => ("writer.WriteBigInteger(value);", "return (global::System.Int128)reader.ReadBigInteger();"),
            "System.UInt128" => ("writer.WriteBigInteger(value);", "return (global::System.UInt128)reader.ReadBigInteger();"),
            "System.Text.Rune" => ("writer.WriteTextString(value.ToString());", "return global::System.Text.Rune.GetRuneAt(reader.ReadTextString(), 0);"),
            "System.Version" => ("writer.WriteTextString(value.ToString());", "return new global::System.Version(reader.ReadTextString());"),
            "System.Uri" => (
                "writer.WriteTag(CborTag.Uri); if (value is null) writer.WriteNull(); else writer.WriteTextString(value.ToString());",
                """SerializationHelpers.EnsureTag(reader, CborTag.Uri); if (reader.PeekState() is CborReaderState.Null) { reader.ReadNull(); return null; } return new global::System.Uri(reader.ReadTextString(), global::System.UriKind.RelativeOrAbsolute);"""),
            "System.Guid" => (
                "Span<byte> bytes = stackalloc byte[16]; value.TryWriteBytes(bytes); writer.WriteTag((CborTag)1002); writer.WriteByteString(bytes);",
                "SerializationHelpers.EnsureTag(reader, (CborTag)1002); return new global::System.Guid(reader.ReadDefiniteLengthByteString().Span);"),
            "System.DateTime" => (
                "SerializationHelpers.WriteDateTime(writer, value);",
                "return SerializationHelpers.ReadDateTime(reader);"),
            "System.DateTimeOffset" => ("writer.WriteDateTimeOffset(value);", "return reader.ReadDateTimeOffset();"),
            "System.DateOnly" => (
                "writer.WriteDateTimeOffset(new global::System.DateTimeOffset(value.ToDateTime(global::System.TimeOnly.MinValue), global::System.TimeSpan.Zero));",
                "return global::System.DateOnly.FromDateTime(reader.ReadDateTimeOffset().DateTime);"),
            "System.TimeSpan" => (
                "writer.WriteTag((CborTag)37); writer.WriteDouble(value.TotalSeconds);",
                "SerializationHelpers.EnsureTag(reader, (CborTag)37); return global::System.TimeSpan.FromSeconds(reader.PeekState() is CborReaderState.UnsignedInteger or CborReaderState.NegativeInteger ? reader.ReadInt64() : reader.ReadDouble());"),
            "System.TimeOnly" => (
                "writer.WriteTag((CborTag)37); writer.WriteDouble(value.ToTimeSpan().TotalSeconds);",
                "SerializationHelpers.EnsureTag(reader, (CborTag)37); return global::System.TimeOnly.FromTimeSpan(global::System.TimeSpan.FromSeconds(reader.PeekState() is CborReaderState.UnsignedInteger or CborReaderState.NegativeInteger ? reader.ReadInt64() : reader.ReadDouble()));"),
            _ => null,
        };
    }
}
