#nullable enable

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Apotheosis.Runtime.Foundation.Serialization
{
    /// <summary>支持零反射 JSON 写出的类型契约。</summary>
    public interface IJsonWritable
    {
        /// <summary>将当前实例写入 JSON 写入器。</summary>
        void WriteJson(Utf8JsonWriter writer);
    }

    /// <summary>支持零反射 JSON 读入的类型契约。</summary>
    public interface IJsonReadable<out TSelf>
    {
        /// <summary>从 JSON 读取器当前标记位置反序列化实例。</summary>
        static abstract TSelf ReadJson(ref Utf8JsonReader reader);
    }

    /// <summary>多态基类反序列化委托。</summary>
    public delegate TBase JsonPolymorphicReadDelegate<out TBase>(ref Utf8JsonReader reader);

    /// <summary>多态注册表中的单个派生类型元数据条目。</summary>
    public readonly record struct JsonPolymorphicEntry(string TypeId, Type DerivedType);

    /// <summary>按多态基类维护的线程安全派生读取器注册表。</summary>
    public static class JsonPolymorphicRegistry<TBase> where TBase : class
    {
        private static readonly object SyncLock = new();
        private static readonly Dictionary<string, JsonPolymorphicReadDelegate<TBase>> Readers = new(StringComparer.Ordinal);
        private static readonly OrderedDictionary<string, JsonPolymorphicEntry> Entries = new(StringComparer.Ordinal);

        /// <summary>注册指定类型标识对应的派生读取器。</summary>
        public static void Register(string typeId, JsonPolymorphicReadDelegate<TBase> reader)
            => Register(typeId, typeof(TBase), reader);

        /// <summary>注册指定类型标识对应的派生类型与反序列化读取器。</summary>
        public static void Register(string typeId, Type derivedType, JsonPolymorphicReadDelegate<TBase> reader)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(typeId);
            ArgumentNullException.ThrowIfNull(derivedType);
            ArgumentNullException.ThrowIfNull(reader);
            if (!typeof(TBase).IsAssignableFrom(derivedType))
                throw new ArgumentException($"Derived type '{derivedType.FullName}' is not assignable to '{typeof(TBase).FullName}'.", nameof(derivedType));

            lock (SyncLock)
            {
                if (Readers.TryGetValue(typeId, out JsonPolymorphicReadDelegate<TBase>? existing)
                    && !ReferenceEquals(existing, reader)
                    && !existing.Equals(reader))
                {
                    throw new InvalidOperationException($"TypeId '{typeId}' is already registered for '{typeof(TBase).FullName}'.");
                }

                Readers[typeId] = reader;
                // 若已有更精确的派生类型且本次来自旧版 2 参重载重复注册，保留原有精确派生类型。
                if (!Entries.TryGetValue(typeId, out JsonPolymorphicEntry existingEntry) || derivedType != typeof(TBase) || existingEntry.DerivedType == typeof(TBase))
                    Entries[typeId] = new JsonPolymorphicEntry(typeId, derivedType);
            }
        }

        /// <summary>尝试按类型标识获取已注册的派生读取器。</summary>
        public static bool TryGet(string typeId, [NotNullWhen(true)] out JsonPolymorphicReadDelegate<TBase>? reader)
        {
            ArgumentNullException.ThrowIfNull(typeId);
            lock (SyncLock)
                return Readers.TryGetValue(typeId, out reader);
        }

        /// <summary>返回当前已注册的全部多态派生条目快照。</summary>
        public static JsonPolymorphicEntry[] GetRegisteredEntries()
        {
            lock (SyncLock)
            {
                if (Entries.Count == 0)
                    return Array.Empty<JsonPolymorphicEntry>();

                JsonPolymorphicEntry[] snapshot = new JsonPolymorphicEntry[Entries.Count];
                Entries.Values.CopyTo(snapshot, 0);
                return snapshot;
            }
        }
    }

    /// <summary>统一的零反射 JSON 序列化与反序列化入口。</summary>
    public static class JsonSerialization
    {
        /// <summary>将可写模型写入指定 JSON 写入器。</summary>
        public static void WriteTo<T>(Utf8JsonWriter writer, T value) where T : IJsonWritable
        {
            ArgumentNullException.ThrowIfNull(writer);
            if (value is null)
                throw new ArgumentNullException(nameof(value));
            value.WriteJson(writer);
        }

        /// <summary>将可写模型序列化为 UTF-8 JSON 字节数组。</summary>
        public static byte[] ToUtf8Bytes<T>(T value, bool indented = true) where T : IJsonWritable
        {
            if (value is null)
                throw new ArgumentNullException(nameof(value));

            ArrayBufferWriter<byte> buffer = new();
            using (Utf8JsonWriter writer = new(buffer, JsonPrimitives.CreateWriterOptions(indented)))
                value.WriteJson(writer);
            return buffer.WrittenSpan.ToArray();
        }

        /// <summary>将可写模型序列化为 JSON 字符串。</summary>
        public static string ToJson<T>(T value, bool indented = true) where T : IJsonWritable
            => Encoding.UTF8.GetString(ToUtf8Bytes(value, indented));

        /// <summary>从 JSON 读取器当前标记位置反序列化模型。</summary>
        public static T ReadFrom<T>(ref Utf8JsonReader reader) where T : IJsonReadable<T>
        {
            JsonPrimitives.EnsureStartToken(ref reader);
            return T.ReadJson(ref reader);
        }

        /// <summary>从 UTF-8 字节切片反序列化模型并校验无尾随标记。</summary>
        public static T FromUtf8Bytes<T>(ReadOnlySpan<byte> utf8) where T : IJsonReadable<T>
        {
            utf8 = JsonPrimitives.StripUtf8Bom(utf8);
            Utf8JsonReader reader = new(utf8, JsonPrimitives.DefaultReaderOptions);
            JsonPrimitives.ReadNext(ref reader);
            T result = T.ReadJson(ref reader);
            if (reader.Read())
                throw new InvalidDataException($"Unexpected trailing JSON token {reader.TokenType}.");
            return result;
        }

        /// <summary>从 JSON 字符串反序列化模型。</summary>
        public static T FromJson<T>(string json) where T : IJsonReadable<T>
        {
            ArgumentNullException.ThrowIfNull(json);
            return FromUtf8Bytes<T>(Encoding.UTF8.GetBytes(json));
        }

        /// <summary>从流完整读取并反序列化模型。</summary>
        public static T FromStream<T>(Stream stream) where T : IJsonReadable<T>
            => FromUtf8Bytes<T>(JsonPrimitives.ReadAllBytes(stream));

        /// <summary>在不移动调用方读取器位置的前提下扫描当前 JSON 对象的判别字符串字段。</summary>
        public static string ReadDiscriminator(Utf8JsonReader reader, ReadOnlySpan<byte> propertyNameUtf8)
        {
            // 按值克隆 Utf8JsonReader 快照，扫描当前对象时零堆分配且不影响调用方游标。
            JsonPrimitives.EnsureStartToken(ref reader);
            JsonPrimitives.ReadStartObject(ref reader);

            while (true)
            {
                JsonPrimitives.ReadNext(ref reader);
                if (reader.TokenType == JsonTokenType.EndObject)
                    throw new InvalidDataException($"Missing discriminator property '{Encoding.UTF8.GetString(propertyNameUtf8)}'.");

                JsonPrimitives.ExpectToken(ref reader, JsonTokenType.PropertyName);
                if (reader.ValueTextEquals(propertyNameUtf8))
                {
                    JsonPrimitives.ReadNext(ref reader);
                    if (reader.TokenType != JsonTokenType.String)
                    {
                        throw new InvalidDataException(
                            $"Expected string discriminator property '{Encoding.UTF8.GetString(propertyNameUtf8)}', got {reader.TokenType}.");
                    }

                    return reader.GetString()
                        ?? throw new InvalidDataException($"Discriminator property '{Encoding.UTF8.GetString(propertyNameUtf8)}' cannot be null.");
                }

                JsonPrimitives.SkipPropertyValue(ref reader);
            }
        }
    }
}
