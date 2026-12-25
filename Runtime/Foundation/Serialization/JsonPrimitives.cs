#nullable enable

using System;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Apotheosis.Runtime.Foundation.Mathematics;
using Apotheosis.Runtime.Foundation.Transform;
using Apotheosis.Runtime.Utils;
using Microsoft.Xna.Framework;

namespace Apotheosis.Runtime.Foundation.Serialization
{
    /// <summary>常用基础类型与游戏数学类型的零反射 JSON 读写工具。</summary>
    public static class JsonPrimitives
    {
        /// <summary>默认 JSON 读取选项（允许注释与尾随逗号）。</summary>
        public static readonly JsonReaderOptions DefaultReaderOptions = new()
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };

        /// <summary>创建默认 JSON 写入选项。</summary>
        public static JsonWriterOptions CreateWriterOptions(bool indented) => new()
        {
            Indented = indented,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        /// <summary>写出布尔值。</summary>
        public static void WriteBool(Utf8JsonWriter writer, bool value) => writer.WriteBooleanValue(value);

        /// <summary>读取布尔值。</summary>
        public static bool ReadBool(ref Utf8JsonReader reader)
        {
            if (reader.TokenType == JsonTokenType.True)
                return true;
            if (reader.TokenType == JsonTokenType.False)
                return false;
            throw new InvalidDataException($"Expected boolean token, got {reader.TokenType}.");
        }

        /// <summary>写出 8 位无符号整数。</summary>
        public static void WriteByte(Utf8JsonWriter writer, byte value) => writer.WriteNumberValue(value);

        /// <summary>读取 8 位无符号整数。</summary>
        public static byte ReadByte(ref Utf8JsonReader reader)
        {
            if (reader.TokenType != JsonTokenType.Number)
                throw new InvalidDataException($"Expected Byte token, got {reader.TokenType}.");
            if (!reader.TryGetByte(out byte value))
                throw new InvalidDataException($"Invalid Byte value '{GetRawTokenText(ref reader)}'.");
            return value;
        }

        /// <summary>写出 16 位有符号整数。</summary>
        public static void WriteInt16(Utf8JsonWriter writer, short value) => writer.WriteNumberValue(value);

        /// <summary>读取 16 位有符号整数。</summary>
        public static short ReadInt16(ref Utf8JsonReader reader)
        {
            if (reader.TokenType != JsonTokenType.Number)
                throw new InvalidDataException($"Expected Int16 token, got {reader.TokenType}.");
            if (!reader.TryGetInt16(out short value))
                throw new InvalidDataException($"Invalid Int16 value '{GetRawTokenText(ref reader)}'.");
            return value;
        }

        /// <summary>写出 16 位无符号整数。</summary>
        public static void WriteUInt16(Utf8JsonWriter writer, ushort value) => writer.WriteNumberValue(value);

        /// <summary>读取 16 位无符号整数。</summary>
        public static ushort ReadUInt16(ref Utf8JsonReader reader)
        {
            if (reader.TokenType != JsonTokenType.Number)
                throw new InvalidDataException($"Expected UInt16 token, got {reader.TokenType}.");
            if (!reader.TryGetUInt16(out ushort value))
                throw new InvalidDataException($"Invalid UInt16 value '{GetRawTokenText(ref reader)}'.");
            return value;
        }

        /// <summary>写出 32 位有符号整数。</summary>
        public static void WriteInt32(Utf8JsonWriter writer, int value) => writer.WriteNumberValue(value);

        /// <summary>读取 32 位有符号整数。</summary>
        public static int ReadInt32(ref Utf8JsonReader reader)
        {
            if (reader.TokenType != JsonTokenType.Number)
                throw new InvalidDataException($"Expected Int32 token, got {reader.TokenType}.");
            if (!reader.TryGetInt32(out int value))
                throw new InvalidDataException($"Invalid Int32 value '{GetRawTokenText(ref reader)}'.");
            return value;
        }

        /// <summary>写出有限单精度浮点数。</summary>
        public static void WriteSingle(Utf8JsonWriter writer, float value)
        {
            if (!float.IsFinite(value))
                throw new InvalidDataException($"Cannot serialize non-finite float value: {value}.");
            writer.WriteNumberValue(value);
        }

        /// <summary>读取有限单精度浮点数。</summary>
        public static float ReadSingle(ref Utf8JsonReader reader)
        {
            if (reader.TokenType != JsonTokenType.Number)
                throw new InvalidDataException($"Expected Single token, got {reader.TokenType}.");
            if (!reader.TryGetSingle(out float value) || !float.IsFinite(value))
                throw new InvalidDataException($"Invalid finite Single value '{GetRawTokenText(ref reader)}'.");
            return value;
        }

        /// <summary>写出有限双精度浮点数。</summary>
        public static void WriteDouble(Utf8JsonWriter writer, double value)
        {
            if (!double.IsFinite(value))
                throw new InvalidDataException($"Cannot serialize non-finite double value: {value}.");
            writer.WriteNumberValue(value);
        }

        /// <summary>读取有限双精度浮点数。</summary>
        public static double ReadDouble(ref Utf8JsonReader reader)
        {
            if (reader.TokenType != JsonTokenType.Number)
                throw new InvalidDataException($"Expected Double token, got {reader.TokenType}.");
            if (!reader.TryGetDouble(out double value) || !double.IsFinite(value))
                throw new InvalidDataException($"Invalid finite Double value '{GetRawTokenText(ref reader)}'.");
            return value;
        }

        /// <summary>写出字符串或 null。</summary>
        public static void WriteString(Utf8JsonWriter writer, string? value)
        {
            if (value is null)
                writer.WriteNullValue();
            else
                writer.WriteStringValue(value);
        }

        /// <summary>读取字符串（遇到 null 时返回空字符串）。</summary>
        public static string ReadString(ref Utf8JsonReader reader)
        {
            if (reader.TokenType == JsonTokenType.String)
                return reader.GetString() ?? string.Empty;
            if (reader.TokenType == JsonTokenType.Null)
                return string.Empty;
            throw new InvalidDataException($"Expected String token, got {reader.TokenType}.");
        }

        /// <summary>读取可空字符串。</summary>
        public static string? ReadNullableString(ref Utf8JsonReader reader)
        {
            if (reader.TokenType == JsonTokenType.Null)
                return null;
            if (reader.TokenType == JsonTokenType.String)
                return reader.GetString();
            throw new InvalidDataException($"Expected String or Null token, got {reader.TokenType}.");
        }

        /// <summary>以弧度写出角度值。</summary>
        public static void WriteAngle(Utf8JsonWriter writer, Angle value) => WriteSingle(writer, value.Radians);

        /// <summary>读取弧度并构造角度值。</summary>
        public static Angle ReadAngle(ref Utf8JsonReader reader) => Angle.FromRadians(ReadSingle(ref reader));

        /// <summary>写出二维向量 <c>[x, y]</c>。</summary>
        public static void WriteVector2(Utf8JsonWriter writer, Vector2 value)
        {
            writer.WriteStartArray();
            WriteSingle(writer, value.X);
            WriteSingle(writer, value.Y);
            writer.WriteEndArray();
        }

        /// <summary>读取二维向量 <c>[x, y]</c>。</summary>
        public static Vector2 ReadVector2(ref Utf8JsonReader reader)
        {
            ExpectToken(ref reader, JsonTokenType.StartArray);
            ReadNext(ref reader);
            float x = ReadSingle(ref reader);
            ReadNext(ref reader);
            float y = ReadSingle(ref reader);
            ReadNext(ref reader);
            ExpectToken(ref reader, JsonTokenType.EndArray);
            return new Vector2(x, y);
        }

        /// <summary>写出三维向量 <c>[x, y, z]</c>。</summary>
        public static void WriteVector3(Utf8JsonWriter writer, Vector3 value)
        {
            writer.WriteStartArray();
            WriteSingle(writer, value.X);
            WriteSingle(writer, value.Y);
            WriteSingle(writer, value.Z);
            writer.WriteEndArray();
        }

        /// <summary>读取三维向量 <c>[x, y, z]</c>。</summary>
        public static Vector3 ReadVector3(ref Utf8JsonReader reader)
        {
            ExpectToken(ref reader, JsonTokenType.StartArray);
            ReadNext(ref reader);
            float x = ReadSingle(ref reader);
            ReadNext(ref reader);
            float y = ReadSingle(ref reader);
            ReadNext(ref reader);
            float z = ReadSingle(ref reader);
            ReadNext(ref reader);
            ExpectToken(ref reader, JsonTokenType.EndArray);
            return new Vector3(x, y, z);
        }

        /// <summary>写出四维向量 <c>[x, y, z, w]</c>。</summary>
        public static void WriteVector4(Utf8JsonWriter writer, Vector4 value)
        {
            writer.WriteStartArray();
            WriteSingle(writer, value.X);
            WriteSingle(writer, value.Y);
            WriteSingle(writer, value.Z);
            WriteSingle(writer, value.W);
            writer.WriteEndArray();
        }

        /// <summary>读取四维向量 <c>[x, y, z, w]</c>。</summary>
        public static Vector4 ReadVector4(ref Utf8JsonReader reader)
        {
            ExpectToken(ref reader, JsonTokenType.StartArray);
            ReadNext(ref reader);
            float x = ReadSingle(ref reader);
            ReadNext(ref reader);
            float y = ReadSingle(ref reader);
            ReadNext(ref reader);
            float z = ReadSingle(ref reader);
            ReadNext(ref reader);
            float w = ReadSingle(ref reader);
            ReadNext(ref reader);
            ExpectToken(ref reader, JsonTokenType.EndArray);
            return new Vector4(x, y, z, w);
        }

        /// <summary>写出四元数 <c>[x, y, z, w]</c>。</summary>
        public static void WriteQuaternion(Utf8JsonWriter writer, Quaternion value)
        {
            writer.WriteStartArray();
            WriteSingle(writer, value.X);
            WriteSingle(writer, value.Y);
            WriteSingle(writer, value.Z);
            WriteSingle(writer, value.W);
            writer.WriteEndArray();
        }

        /// <summary>读取原始四元数 <c>[x, y, z, w]</c>（校验 4 分量有限但不归一化，适用于导数切线）。</summary>
        public static Quaternion ReadQuaternionRaw(ref Utf8JsonReader reader)
        {
            ExpectToken(ref reader, JsonTokenType.StartArray);
            ReadNext(ref reader);
            float x = ReadSingle(ref reader);
            ReadNext(ref reader);
            float y = ReadSingle(ref reader);
            ReadNext(ref reader);
            float z = ReadSingle(ref reader);
            ReadNext(ref reader);
            float w = ReadSingle(ref reader);
            ReadNext(ref reader);
            ExpectToken(ref reader, JsonTokenType.EndArray);
            return new Quaternion(x, y, z, w);
        }

        /// <summary>读取四元数 <c>[x, y, z, w]</c> 并执行安全归一化。</summary>
        public static Quaternion ReadQuaternion(ref Utf8JsonReader reader)
            => MathUtils.NormalizeSafe(ReadQuaternionRaw(ref reader));

        /// <summary>写出颜色 <c>[r, g, b, a]</c>（0..255 整数）。</summary>
        public static void WriteColor(Utf8JsonWriter writer, Color value)
        {
            writer.WriteStartArray();
            writer.WriteNumberValue(value.R);
            writer.WriteNumberValue(value.G);
            writer.WriteNumberValue(value.B);
            writer.WriteNumberValue(value.A);
            writer.WriteEndArray();
        }

        /// <summary>读取颜色 <c>[r, g, b, a]</c>（0..255 整数）。</summary>
        public static Color ReadColor(ref Utf8JsonReader reader)
        {
            ExpectToken(ref reader, JsonTokenType.StartArray);
            ReadNext(ref reader);
            byte r = ReadByteChannel(ref reader);
            ReadNext(ref reader);
            byte g = ReadByteChannel(ref reader);
            ReadNext(ref reader);
            byte b = ReadByteChannel(ref reader);
            ReadNext(ref reader);
            byte a = ReadByteChannel(ref reader);
            ReadNext(ref reader);
            ExpectToken(ref reader, JsonTokenType.EndArray);
            return new Color(r, g, b, a);
        }

        /// <summary>全显式写出三维变换对象 <c>{ "pos", "rot", "scale" }</c>。</summary>
        public static void WriteTransform3D(Utf8JsonWriter writer, in Transform3D value)
        {
            writer.WriteStartObject();
            writer.WritePropertyName("pos");
            WriteVector3(writer, value.Position);
            writer.WritePropertyName("rot");
            WriteQuaternion(writer, value.Rotation);
            writer.WritePropertyName("scale");
            WriteVector3(writer, value.Scale);
            writer.WriteEndObject();
        }

        /// <summary>读取三维变换对象，支持任意键序、未知键跳过与缺省字段回退。</summary>
        public static Transform3D ReadTransform3D(ref Utf8JsonReader reader)
        {
            ExpectToken(ref reader, JsonTokenType.StartObject);
            Vector3 pos = Vector3.Zero;
            Quaternion rot = Quaternion.Identity;
            Vector3 scale = Vector3.One;

            while (true)
            {
                ReadNext(ref reader);
                if (reader.TokenType == JsonTokenType.EndObject)
                    return new Transform3D(pos, rot, scale);

                ExpectToken(ref reader, JsonTokenType.PropertyName);
                if (reader.ValueTextEquals("pos"u8))
                {
                    ReadNext(ref reader);
                    pos = ReadVector3(ref reader);
                }
                else if (reader.ValueTextEquals("rot"u8))
                {
                    ReadNext(ref reader);
                    rot = ReadQuaternion(ref reader);
                }
                else if (reader.ValueTextEquals("scale"u8))
                {
                    ReadNext(ref reader);
                    scale = ReadVector3(ref reader);
                }
                else
                {
                    ReadNext(ref reader);
                    reader.Skip();
                }
            }
        }

        /// <summary>若读取器尚未开始读取，则推进至首个标记。</summary>
        public static void EnsureStartToken(ref Utf8JsonReader reader)
        {
            if (reader.TokenType == JsonTokenType.None)
                ReadNext(ref reader);
        }

        /// <summary>推进至下一个 JSON 标记，意外到达末尾时抛出异常。</summary>
        public static void ReadNext(ref Utf8JsonReader reader)
        {
            if (!reader.Read())
                throw new InvalidDataException("Unexpected end of JSON input.");
        }

        /// <summary>校验当前标记类型是否匹配预期。</summary>
        public static void ExpectToken(ref Utf8JsonReader reader, JsonTokenType expected)
        {
            if (reader.TokenType != expected)
                throw new InvalidDataException($"Expected JSON token {expected}, got {reader.TokenType}.");
        }

        /// <summary>校验当前位置为对象起始标记。</summary>
        public static void ReadStartObject(ref Utf8JsonReader reader) => ExpectToken(ref reader, JsonTokenType.StartObject);

        /// <summary>校验当前位置为数组起始标记。</summary>
        public static void ReadStartArray(ref Utf8JsonReader reader) => ExpectToken(ref reader, JsonTokenType.StartArray);

        /// <summary>跳过当前属性对应的值（含嵌套对象或数组）。</summary>
        public static void SkipPropertyValue(ref Utf8JsonReader reader)
        {
            ReadNext(ref reader);
            reader.Skip();
        }

        /// <summary>若字节切片开头带有 UTF-8 BOM，则返回剥离后的切片。</summary>
        public static ReadOnlySpan<byte> StripUtf8Bom(ReadOnlySpan<byte> utf8)
            => utf8.Length >= 3 && utf8[0] == 0xEF && utf8[1] == 0xBB && utf8[2] == 0xBF ? utf8.Slice(3) : utf8;

        /// <summary>将流中的字节完整读取为字节数组。</summary>
        public static byte[] ReadAllBytes(Stream stream)
        {
            ArgumentNullException.ThrowIfNull(stream);
            if (stream is MemoryStream memory && memory.Position == 0 && memory.TryGetBuffer(out ArraySegment<byte> segment))
            {
                byte[] copy = new byte[segment.Count];
                Buffer.BlockCopy(segment.Array!, segment.Offset, copy, 0, segment.Count);
                return copy;
            }

            using MemoryStream buffer = new();
            stream.CopyTo(buffer);
            return buffer.ToArray();
        }

        private static byte ReadByteChannel(ref Utf8JsonReader reader)
        {
            if (reader.TokenType != JsonTokenType.Number)
                throw new InvalidDataException($"Expected Byte channel token, got {reader.TokenType}.");
            if (!reader.TryGetInt32(out int value) || (uint)value > 255u)
                throw new InvalidDataException($"Invalid Byte channel value '{GetRawTokenText(ref reader)}' (expected 0..255).");
            return (byte)value;
        }

        private static string GetRawTokenText(ref Utf8JsonReader reader)
            => reader.HasValueSequence ? Encoding.UTF8.GetString(reader.ValueSequence) : Encoding.UTF8.GetString(reader.ValueSpan);
    }
}
