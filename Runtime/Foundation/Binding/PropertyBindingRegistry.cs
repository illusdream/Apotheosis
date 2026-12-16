#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace Apotheosis.Runtime.Foundation.Binding
{
    /// <summary>按目标类型和属性标识索引生成及手动注册的绑定。</summary>
    public static class PropertyBindingRegistry
    {
        private static readonly Dictionary<Type, OrderedDictionary<string, IPropertyBinding>> ByType = new();

        /// <summary>合并同一类型的绑定，重复标识由后注册的绑定原位覆盖。</summary>
        public static void RegisterType(Type targetType, IReadOnlyList<IPropertyBinding> bindings)
        {
            ArgumentNullException.ThrowIfNull(targetType);
            ArgumentNullException.ThrowIfNull(bindings);
            for (int i = 0; i < bindings.Count; i++)
            {
                if (bindings[i]?.TargetType != targetType)
                    throw new ArgumentException("All bindings must belong to the specified target type.", nameof(bindings));
            }

            for (int i = 0; i < bindings.Count; i++)
                Register(bindings[i]);
        }

        /// <summary>注册单个绑定，原位覆盖同一类型下的同名绑定。</summary>
        public static void Register(IPropertyBinding binding)
        {
            ArgumentNullException.ThrowIfNull(binding);
            if (!ByType.TryGetValue(binding.TargetType, out OrderedDictionary<string, IPropertyBinding>? entries))
            {
                entries = new OrderedDictionary<string, IPropertyBinding>(StringComparer.Ordinal);
                ByType.Add(binding.TargetType, entries);
            }
            entries[binding.PropertyId] = binding;
        }

        /// <summary>返回目标类型或最近已注册基类的绑定列表，不合并各层列表。</summary>
        public static bool TryGetBindings(Type targetType, [NotNullWhen(true)] out IReadOnlyList<IPropertyBinding>? bindings)
        {
            for (Type? type = targetType; type is not null; type = type.BaseType)
            {
                if (ByType.TryGetValue(type, out OrderedDictionary<string, IPropertyBinding>? entries))
                {
                    bindings = entries.Values;
                    return true;
                }
            }

            bindings = null;
            return false;
        }

        /// <summary>从目标类型逐级查询基类，优先返回派生类的同名绑定。</summary>
        public static bool TryGetBinding(Type targetType, string propertyId, [NotNullWhen(true)] out IPropertyBinding? binding)
        {
            for (Type? type = targetType; type is not null; type = type.BaseType)
            {
                if (ByType.TryGetValue(type, out OrderedDictionary<string, IPropertyBinding>? entries) && entries.TryGetValue(propertyId, out binding))
                    return true;
            }

            binding = null;
            return false;
        }

        /// <summary>查询兼容的属性读取器。</summary>
        public static bool TryGetReader<TTarget, TValue>(string propertyId, [NotNullWhen(true)] out IValueReader<TTarget, TValue>? reader)
        {
            TryGetBinding(typeof(TTarget), propertyId, out IPropertyBinding? entry);
            reader = entry as IValueReader<TTarget, TValue>;
            return reader is not null;
        }

        /// <summary>查询兼容的属性写入器。</summary>
        public static bool TryGetWriter<TTarget, TValue>(string propertyId, [NotNullWhen(true)] out IValueWriter<TTarget, TValue>? writer)
        {
            TryGetBinding(typeof(TTarget), propertyId, out IPropertyBinding? entry);
            writer = entry as IValueWriter<TTarget, TValue>;
            return writer is not null;
        }
    }
}
