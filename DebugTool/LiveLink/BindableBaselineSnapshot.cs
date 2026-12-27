#if DEBUG
#nullable enable

using System;
using System.Collections.Generic;
using Apotheosis.Runtime.Foundation.Binding;

namespace Apotheosis.DebugTool.LiveLink
{
    /// <summary>零反射捕获可绑定属性首次覆写前的基线值并支持按目标或全局还原。</summary>
    public sealed class BindableBaselineSnapshot
    {
        private readonly Dictionary<string, Dictionary<string, IPropertyEntry>> _targets = new(StringComparer.Ordinal);
        private readonly CaptureVisitor _captureVisitor = new();
        private int _capturedCount;

        /// <summary>当前已记录的覆写属性总数。</summary>
        public int CapturedCount => _capturedCount;

        /// <summary>当前存在覆写记录的目标数量。</summary>
        public int CapturedTargetCount => _targets.Count;

        /// <summary>若指定目标的该属性尚未记录初值（或旧目标已被回收/换实例），则零反射读取并缓存其初始基线。</summary>
        public void CaptureIfAbsent(string targetId, object target, IPropertyBinding binding)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(targetId);
            ArgumentNullException.ThrowIfNull(target);
            ArgumentNullException.ThrowIfNull(binding);

            bool replacingExisting = false;
            if (_targets.TryGetValue(targetId, out Dictionary<string, IPropertyEntry>? props)
                && props.TryGetValue(binding.PropertyId, out IPropertyEntry? existingEntry))
            {
                if (existingEntry.IsSameTarget(target))
                    return;

                // 同 ID 目标已被 GC 回收或替换为新实例时，丢弃旧快照并重新捕获新实例基线。
                replacingExisting = true;
            }

            IPropertyEntry? entry;
            _captureVisitor.Target = target;
            _captureVisitor.Entry = null;
            try
            {
                binding.Accept(_captureVisitor);
                entry = _captureVisitor.Entry;
            }
            finally
            {
                // 捕获完成后立即清空暂存引用，避免访问器意外延长目标生命周期。
                _captureVisitor.Target = null;
                _captureVisitor.Entry = null;
            }

            if (entry is null)
            {
                if (replacingExisting && props is not null && props.Remove(binding.PropertyId))
                {
                    _capturedCount--;
                    if (props.Count == 0)
                        _targets.Remove(targetId);
                }

                return;
            }

            if (props is null)
            {
                props = new Dictionary<string, IPropertyEntry>(StringComparer.Ordinal);
                _targets.Add(targetId, props);
            }

            props[binding.PropertyId] = entry;
            if (!replacingExisting)
                _capturedCount++;
        }

        /// <summary>检查指定目标是否存在已捕获的属性基线记录。</summary>
        public bool HasTarget(string targetId) => !string.IsNullOrWhiteSpace(targetId) && _targets.ContainsKey(targetId);

        /// <summary>丢弃指定目标的基线快照而不写回旧值，返回丢弃的属性数。</summary>
        public int DiscardTarget(string targetId)
        {
            if (string.IsNullOrWhiteSpace(targetId) || !_targets.Remove(targetId, out Dictionary<string, IPropertyEntry>? props))
                return 0;

            _capturedCount -= props.Count;
            return props.Count;
        }

        /// <summary>还原指定目标全部已捕获属性的初始值并移除记录，返回实际还原的属性数。</summary>
        public int RestoreTarget(string targetId)
        {
            if (string.IsNullOrWhiteSpace(targetId) || !_targets.Remove(targetId, out Dictionary<string, IPropertyEntry>? props))
                return 0;

            _capturedCount -= props.Count;
            int restored = 0;
            foreach (IPropertyEntry entry in props.Values)
            {
                if (entry.TryRestore())
                    restored++;
            }

            return restored;
        }

        /// <summary>还原所有已捕获目标的初始属性值并清空快照，返回总还原属性数。</summary>
        public int RestoreAll()
        {
            if (_targets.Count == 0)
                return 0;

            int restored = 0;
            foreach (Dictionary<string, IPropertyEntry> props in _targets.Values)
            {
                foreach (IPropertyEntry entry in props.Values)
                {
                    if (entry.TryRestore())
                        restored++;
                }
            }

            _targets.Clear();
            _capturedCount = 0;
            return restored;
        }

        private interface IPropertyEntry
        {
            bool IsSameTarget(object target);
            bool TryRestore();
        }

        private sealed class PropertyEntry<TTarget, TValue>(object target, IValueWriter<TTarget, TValue> writer, TValue initialValue) : IPropertyEntry
        {
            // 以 WeakReference 持有目标实例，避免快照阻止外部自定义对象被 GC 回收。
            private readonly WeakReference<object> _targetRef = new(target);

            public bool IsSameTarget(object target) => _targetRef.TryGetTarget(out object? existing) && ReferenceEquals(existing, target);

            public bool TryRestore()
            {
                if (_targetRef.TryGetTarget(out object? raw) && raw is TTarget typed)
                {
                    writer.Set(typed, initialValue);
                    return true;
                }

                return false;
            }
        }

        private sealed class CaptureVisitor : IPropertyBindingVisitor
        {
            public object? Target;
            public IPropertyEntry? Entry;

            public void Visit<TTarget, TValue>(IValueReader<TTarget, TValue>? reader, IValueWriter<TTarget, TValue>? writer)
            {
                // 只写或只读绑定无法捕获并还原基线，安全跳过。
                if (reader is null || writer is null || Target is not TTarget typedTarget)
                    return;

                TValue currentValue = reader.Get(typedTarget);
                Entry = new PropertyEntry<TTarget, TValue>(Target, writer, currentValue);
            }
        }
    }
}
#endif
