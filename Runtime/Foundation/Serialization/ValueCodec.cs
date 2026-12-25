#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Text.Json;
using Apotheosis.Runtime.Foundation.Mathematics;
using Apotheosis.Runtime.Foundation.Transform;
using Microsoft.Xna.Framework;

namespace Apotheosis.Runtime.Foundation.Serialization
{
    /// <summary>用于零反射解开编解码器值类型的读访问器。</summary>
    public interface IValueCodecReadVisitor
    {
        /// <summary>使用强类型编解码器从 JSON 读取器消费数据。</summary>
        void Visit<TValue>(IValueCodec<TValue> codec, ref Utf8JsonReader reader);
    }

    /// <summary>非泛型值类型 JSON 编解码器契约。</summary>
    public interface IValueCodec
    {
        /// <summary>写入 JSON 时使用的稳定类型标识。</summary>
        string TypeId { get; }

        /// <summary>编解码器对应的 CLR 值类型。</summary>
        Type ValueType { get; }

        /// <summary>通过双分派将强类型编解码器回调给读取访问器。</summary>
        void AcceptRead(IValueCodecReadVisitor visitor, ref Utf8JsonReader reader);
    }

    /// <summary>强类型值 JSON 编解码器契约。</summary>
    public interface IValueCodec<TValue> : IValueCodec
    {
        /// <summary>将值写入 JSON。</summary>
        void Write(Utf8JsonWriter writer, TValue value);

        /// <summary>从 JSON 读取当前标记位置的值。</summary>
        TValue Read(ref Utf8JsonReader reader);
    }

    /// <summary>值类型 JSON 编解码器基类。</summary>
    public abstract class ValueCodec<TValue> : IValueCodec<TValue>
    {
        /// <inheritdoc/>
        public string TypeId { get; }

        /// <inheritdoc/>
        public Type ValueType => typeof(TValue);

        /// <summary>使用指定类型标识初始化编解码器。</summary>
        protected ValueCodec(string typeId)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(typeId);
            TypeId = typeId;
        }

        /// <inheritdoc/>
        public abstract void Write(Utf8JsonWriter writer, TValue value);

        /// <inheritdoc/>
        public abstract TValue Read(ref Utf8JsonReader reader);

        /// <inheritdoc/>
        public void AcceptRead(IValueCodecReadVisitor visitor, ref Utf8JsonReader reader)
        {
            ArgumentNullException.ThrowIfNull(visitor);
            visitor.Visit(this, ref reader);
        }
    }

    /// <summary>热路径零反射的纯字符串枚举 JSON 编解码器。</summary>
    public sealed class EnumValueCodec<TEnum> : ValueCodec<TEnum> where TEnum : struct, Enum
    {
        private readonly Dictionary<TEnum, string> _valueToName;
        private readonly Dictionary<string, TEnum> _nameToValue;

        /// <summary>构造枚举编解码器并一次性缓存枚举名映射。</summary>
        public EnumValueCodec(string? typeId = null) : base(typeId ?? typeof(TEnum).Name)
        {
            string[] names = Enum.GetNames<TEnum>();
            TEnum[] values = Enum.GetValues<TEnum>();
            _valueToName = new Dictionary<TEnum, string>(values.Length);
            _nameToValue = new Dictionary<string, TEnum>(names.Length, StringComparer.OrdinalIgnoreCase);

            // 仅在构造阶段建立双向查找表，读写热路径完全零反射、零装箱。
            for (int i = 0; i < values.Length; i++)
            {
                _valueToName.TryAdd(values[i], names[i]);
                _nameToValue[names[i]] = values[i];
            }
        }

        /// <inheritdoc/>
        public override void Write(Utf8JsonWriter writer, TEnum value)
        {
            if (!_valueToName.TryGetValue(value, out string? name))
                throw new InvalidDataException($"Undefined enum value '{value}' for '{TypeId}'.");
            writer.WriteStringValue(name);
        }

        /// <inheritdoc/>
        public override TEnum Read(ref Utf8JsonReader reader)
        {
            if (reader.TokenType != JsonTokenType.String)
                throw new InvalidDataException($"Expected enum string token for '{TypeId}', got {reader.TokenType}.");

            string text = reader.GetString() ?? string.Empty;
            if (_nameToValue.TryGetValue(text, out TEnum value))
                return value;
            throw new InvalidDataException($"Unknown enum name '{text}' for '{TypeId}'.");
        }
    }

    /// <summary>全局值类型 JSON 编解码器注册表。</summary>
    public static class ValueCodecRegistry
    {
        private static readonly object SyncLock = new();
        private static readonly Dictionary<Type, IValueCodec> ByType = new();
        private static readonly Dictionary<string, IValueCodec> ById = new(StringComparer.Ordinal);

        static ValueCodecRegistry()
        {
            Register(new DelegateValueCodec<bool>("bool", JsonPrimitives.WriteBool, JsonPrimitives.ReadBool));
            Register(new DelegateValueCodec<byte>("byte", JsonPrimitives.WriteByte, JsonPrimitives.ReadByte));
            Register(new DelegateValueCodec<short>("short", JsonPrimitives.WriteInt16, JsonPrimitives.ReadInt16));
            Register(new DelegateValueCodec<ushort>("ushort", JsonPrimitives.WriteUInt16, JsonPrimitives.ReadUInt16));
            Register(new DelegateValueCodec<int>("int", JsonPrimitives.WriteInt32, JsonPrimitives.ReadInt32));
            Register(new DelegateValueCodec<float>("float", JsonPrimitives.WriteSingle, JsonPrimitives.ReadSingle));
            Register(new DelegateValueCodec<double>("double", JsonPrimitives.WriteDouble, JsonPrimitives.ReadDouble));
            Register(new DelegateValueCodec<string>("string", JsonPrimitives.WriteString, JsonPrimitives.ReadString));
            Register(new DelegateValueCodec<Angle>("angle", JsonPrimitives.WriteAngle, JsonPrimitives.ReadAngle));
            Register(new DelegateValueCodec<Vector2>("vec2", JsonPrimitives.WriteVector2, JsonPrimitives.ReadVector2));
            Register(new DelegateValueCodec<Vector3>("vec3", JsonPrimitives.WriteVector3, JsonPrimitives.ReadVector3));
            Register(new DelegateValueCodec<Vector4>("vec4", JsonPrimitives.WriteVector4, JsonPrimitives.ReadVector4));
            Register(new DelegateValueCodec<Quaternion>("quat", JsonPrimitives.WriteQuaternion, JsonPrimitives.ReadQuaternion));
            Register(new DelegateValueCodec<Color>("color", JsonPrimitives.WriteColor, JsonPrimitives.ReadColor));
            Register(new DelegateValueCodec<Transform3D>("transform3d", static (writer, value) => JsonPrimitives.WriteTransform3D(writer, in value), JsonPrimitives.ReadTransform3D));
        }

        /// <summary>注册或覆盖指定值类型的编解码器。</summary>
        public static void Register<TValue>(IValueCodec<TValue> codec)
        {
            ArgumentNullException.ThrowIfNull(codec);
            ArgumentException.ThrowIfNullOrWhiteSpace(codec.TypeId);
            if (codec.ValueType != typeof(TValue))
                throw new ArgumentException($"Codec ValueType '{codec.ValueType}' does not match '{typeof(TValue)}'.", nameof(codec));

            lock (SyncLock)
                RegisterCore(codec);
        }

        /// <summary>注册枚举类型的编解码器（同类型同标识时幂等返回）。</summary>
        public static EnumValueCodec<TEnum> RegisterEnum<TEnum>(string? typeId = null) where TEnum : struct, Enum
        {
            string resolvedId = typeId ?? typeof(TEnum).Name;
            ArgumentException.ThrowIfNullOrWhiteSpace(resolvedId);

            lock (SyncLock)
            {
                if (ByType.TryGetValue(typeof(TEnum), out IValueCodec? existing)
                    && existing is EnumValueCodec<TEnum> existingEnum
                    && string.Equals(existing.TypeId, resolvedId, StringComparison.Ordinal))
                {
                    return existingEnum;
                }

                EnumValueCodec<TEnum> codec = new(resolvedId);
                RegisterCore(codec);
                return codec;
            }
        }

        /// <summary>按泛型值类型查询已注册编解码器。</summary>
        public static bool TryGet<TValue>([NotNullWhen(true)] out IValueCodec<TValue>? codec)
        {
            lock (SyncLock)
            {
                if (ByType.TryGetValue(typeof(TValue), out IValueCodec? entry) && entry is IValueCodec<TValue> typed)
                {
                    codec = typed;
                    return true;
                }
            }

            codec = null;
            return false;
        }

        /// <summary>按 CLR 类型查询已注册编解码器。</summary>
        public static bool TryGetByType(Type valueType, [NotNullWhen(true)] out IValueCodec? codec)
        {
            ArgumentNullException.ThrowIfNull(valueType);
            lock (SyncLock)
                return ByType.TryGetValue(valueType, out codec);
        }

        /// <summary>按类型标识查询已注册编解码器。</summary>
        public static bool TryGetById(string typeId, [NotNullWhen(true)] out IValueCodec? codec)
        {
            ArgumentNullException.ThrowIfNull(typeId);
            lock (SyncLock)
                return ById.TryGetValue(typeId, out codec);
        }

        private static void RegisterCore(IValueCodec codec)
        {
            if (ById.TryGetValue(codec.TypeId, out IValueCodec? existingById) && existingById.ValueType != codec.ValueType)
                throw new InvalidOperationException($"TypeId '{codec.TypeId}' is already registered for type '{existingById.ValueType.FullName}'.");

            if (ByType.TryGetValue(codec.ValueType, out IValueCodec? existingByType)
                && !string.Equals(existingByType.TypeId, codec.TypeId, StringComparison.Ordinal)
                && ById.TryGetValue(existingByType.TypeId, out IValueCodec? mapped)
                && ReferenceEquals(mapped, existingByType))
            {
                ById.Remove(existingByType.TypeId);
            }

            ByType[codec.ValueType] = codec;
            ById[codec.TypeId] = codec;
        }

        private delegate TValue JsonReadDelegate<out TValue>(ref Utf8JsonReader reader);

        private sealed class DelegateValueCodec<TValue>(string typeId, Action<Utf8JsonWriter, TValue> write, JsonReadDelegate<TValue> read) : ValueCodec<TValue>(typeId)
        {
            public override void Write(Utf8JsonWriter writer, TValue value) => write(writer, value);
            public override TValue Read(ref Utf8JsonReader reader) => read(ref reader);
        }
    }
}
