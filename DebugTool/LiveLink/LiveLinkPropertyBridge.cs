#if DEBUG
#nullable enable

using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using Apotheosis.Runtime.Foundation.Binding;
using Apotheosis.Runtime.Foundation.Serialization;

namespace Apotheosis.DebugTool.LiveLink
{
    /// <summary>零反射桥接属性绑定注册表与值编解码注册表的 JSON 读写工具。</summary>
    public static class LiveLinkPropertyBridge
    {
        /// <summary>将全部已注册可绑定类型的属性 Schema 写出为 JSON 数组。</summary>
        public static void WriteSchema(Utf8JsonWriter writer)
        {
            ArgumentNullException.ThrowIfNull(writer);

            Type[] types = PropertyBindingRegistry.GetRegisteredTypes();
            Array.Sort(types, static (a, b) => string.CompareOrdinal(a.FullName, b.FullName));

            writer.WriteStartArray();
            for (int i = 0; i < types.Length; i++)
            {
                Type type = types[i];
                if (type.IsAbstract)
                    continue;
                IReadOnlyList<IPropertyBinding> bindings = PropertyBindingRegistry.GetAllBindings(type);

                writer.WriteStartObject();
                writer.WriteString("type", type.FullName ?? type.Name);
                writer.WriteString("name", type.Name);
                writer.WritePropertyName("properties");
                writer.WriteStartArray();

                for (int j = 0; j < bindings.Count; j++)
                {
                    IPropertyBinding binding = bindings[j];
                    PropertyBindingRegistry.GetBindingCapabilities(binding, out bool canRead, out bool canWrite);
                    string valueTypeId = ValueCodecRegistry.TryGetByType(binding.ValueType, out IValueCodec? codec) ? codec.TypeId : binding.ValueType.Name;

                    writer.WriteStartObject();
                    writer.WriteString("id", binding.PropertyId);
                    writer.WriteString("valueType", valueTypeId);
                    writer.WriteBoolean("canRead", canRead);
                    writer.WriteBoolean("canWrite", canWrite);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        /// <summary>将目标对象的可读属性按已注册值编解码器写出为 JSON 对象。</summary>
        public static void WriteProperties(Utf8JsonWriter writer, object target, HashSet<string>? filterIds = null)
        {
            ArgumentNullException.ThrowIfNull(writer);
            ArgumentNullException.ThrowIfNull(target);

            IReadOnlyList<IPropertyBinding> bindings = PropertyBindingRegistry.GetAllBindings(target.GetType());
            PropertyWriteVisitor visitor = new(writer, target);

            writer.WriteStartObject();
            for (int i = 0; i < bindings.Count; i++)
            {
                IPropertyBinding binding = bindings[i];
                if (filterIds is not null && !filterIds.Contains(binding.PropertyId))
                    continue;

                visitor.PropertyId = binding.PropertyId;
                binding.Accept(visitor);
            }

            writer.WriteEndObject();
        }

        /// <summary>将 JSON 对象中的属性逐项解码并写入目标对象，写入前自动记录首次基线快照。</summary>
        public static void ApplyProperties(string targetId, object target, JsonElement propsObject, BindableBaselineSnapshot snapshot, out int appliedCount, out List<string>? errors)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(targetId);
            ArgumentNullException.ThrowIfNull(target);
            ArgumentNullException.ThrowIfNull(snapshot);

            appliedCount = 0;
            errors = null;

            if (propsObject.ValueKind != JsonValueKind.Object)
            {
                errors = new List<string> { "Expected 'values' to be a JSON object." };
                return;
            }

            Type targetType = target.GetType();
            PropertyApplyVisitor visitor = new(targetId, target, snapshot);

            foreach (JsonProperty prop in propsObject.EnumerateObject())
            {
                if (!PropertyBindingRegistry.TryGetBinding(targetType, prop.Name, out IPropertyBinding? binding))
                {
                    AddError(ref errors, $"Property '{prop.Name}' is not bound on '{targetType.Name}'.");
                    continue;
                }

                byte[] rawUtf8 = Encoding.UTF8.GetBytes(prop.Value.GetRawText());
                visitor.Reset(binding, rawUtf8);
                binding.Accept(visitor);

                if (visitor.Applied)
                    appliedCount++;
                else if (visitor.Error is not null)
                    AddError(ref errors, visitor.Error);
            }
        }

        private static void AddError(ref List<string>? errors, string message)
        {
            errors ??= new List<string>();
            errors.Add(message);
        }

        private sealed class PropertyWriteVisitor(Utf8JsonWriter writer, object target) : IPropertyBindingVisitor
        {
            public string PropertyId = string.Empty;

            public void Visit<TTarget, TValue>(IValueReader<TTarget, TValue>? reader, IValueWriter<TTarget, TValue>? writerBinding)
            {
                _ = writerBinding;
                if (reader is null || target is not TTarget typedTarget)
                    return;

                if (!ValueCodecRegistry.TryGet<TValue>(out IValueCodec<TValue>? codec))
                    return;

                TValue value = reader.Get(typedTarget);
                writer.WritePropertyName(PropertyId);
                codec.Write(writer, value);
            }
        }

        private sealed class PropertyApplyVisitor(string targetId, object target, BindableBaselineSnapshot snapshot) : IPropertyBindingVisitor
        {
            private IPropertyBinding? _binding;
            private byte[] _rawUtf8 = Array.Empty<byte>();

            public bool Applied { get; private set; }
            public string? Error { get; private set; }

            public void Reset(IPropertyBinding binding, byte[] rawUtf8)
            {
                _binding = binding;
                _rawUtf8 = rawUtf8;
                Applied = false;
                Error = null;
            }

            public void Visit<TTarget, TValue>(IValueReader<TTarget, TValue>? reader, IValueWriter<TTarget, TValue>? writer)
            {
                _ = reader;
                IPropertyBinding binding = _binding!;
                if (writer is null)
                {
                    Error = $"Property '{binding.PropertyId}' is read-only.";
                    return;
                }

                if (target is not TTarget typedTarget)
                {
                    Error = $"Property '{binding.PropertyId}' target type '{typeof(TTarget).Name}' is incompatible with '{target.GetType().Name}'.";
                    return;
                }

                if (!ValueCodecRegistry.TryGet<TValue>(out IValueCodec<TValue>? codec))
                {
                    Error = $"No ValueCodec registered for property '{binding.PropertyId}' ({typeof(TValue).Name}).";
                    return;
                }

                TValue decoded;
                try
                {
                    Utf8JsonReader jsonReader = new(_rawUtf8, JsonPrimitives.DefaultReaderOptions);
                    JsonPrimitives.ReadNext(ref jsonReader);
                    decoded = codec.Read(ref jsonReader);
                }
                catch (Exception ex)
                {
                    Error = $"Failed to decode property '{binding.PropertyId}': {ex.Message}";
                    return;
                }

                // 仅在解码成功后捕获首次基线，避免非法输入污染快照状态。
                snapshot.CaptureIfAbsent(targetId, target, binding);
                writer.Set(typedTarget, decoded);
                Applied = true;
            }
        }
    }
}
#endif
