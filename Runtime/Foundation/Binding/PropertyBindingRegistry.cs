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

        [ThreadStatic]
        private static BindingCapabilityVisitor? _capabilityVisitor;

        /// <summary>返回当前已注册的全部宿主类型快照。</summary>
        public static Type[] GetRegisteredTypes()
        {
            if (ByType.Count == 0)
                return Array.Empty<Type>();

            Type[] types = new Type[ByType.Count];
            ByType.Keys.CopyTo(types, 0);
            return types;
        }

        /// <summary>沿继承链收集目标类型的全部绑定，同标识以最派生类优先去重并保持注册顺序。</summary>
        public static IReadOnlyList<IPropertyBinding> GetAllBindings(Type targetType)
        {
            ArgumentNullException.ThrowIfNull(targetType);

            List<IPropertyBinding>? results = null;
            HashSet<string>? seen = null;
            for (Type? current = targetType; current is not null; current = current.BaseType)
            {
                if (!ByType.TryGetValue(current, out OrderedDictionary<string, IPropertyBinding>? entries) || entries.Count == 0)
                    continue;

                if (results is null)
                {
                    results = new List<IPropertyBinding>(entries.Count);
                    foreach (IPropertyBinding binding in entries.Values)
                        results.Add(binding);
                    continue;
                }

                // 跨多层继承合并时才分配去重集合，单层类型路径避免多余开销。
                if (seen is null)
                {
                    seen = new HashSet<string>(results.Count + entries.Count, StringComparer.Ordinal);
                    for (int i = 0; i < results.Count; i++)
                        seen.Add(results[i].PropertyId);
                }

                foreach (IPropertyBinding binding in entries.Values)
                {
                    if (seen.Add(binding.PropertyId))
                        results.Add(binding);
                }
            }

            return results is null ? Array.Empty<IPropertyBinding>() : results;
        }

        /// <summary>无反射探测指定属性绑定的可读与可写能力。</summary>
        public static void GetBindingCapabilities(IPropertyBinding binding, out bool canRead, out bool canWrite)
        {
            ArgumentNullException.ThrowIfNull(binding);

            BindingCapabilityVisitor visitor = _capabilityVisitor ??= new BindingCapabilityVisitor();
            visitor.Reset();
            binding.Accept(visitor);
            canRead = visitor.CanRead;
            canWrite = visitor.CanWrite;
        }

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

        private sealed class BindingCapabilityVisitor : IPropertyBindingVisitor
        {
            public bool CanRead;
            public bool CanWrite;

            public void Reset()
            {
                CanRead = false;
                CanWrite = false;
            }

            public void Visit<TTarget, TValue>(IValueReader<TTarget, TValue>? reader, IValueWriter<TTarget, TValue>? writer)
            {
                CanRead |= reader is not null;
                CanWrite |= writer is not null;
            }
        }
    }
}
