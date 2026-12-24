#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using Apotheosis.Runtime.Animation.Timeline;
using Apotheosis.Runtime.Foundation.Binding;

namespace Apotheosis.Runtime.Animation.Serialization
{
    /// <summary>向多态轨道自编译过程提供槽位上下文、属性绑定解析与外部资产解析能力。</summary>
    public readonly struct TimelineCompileContext
    {
        private readonly string _slotId;
        private readonly Dictionary<string, IPropertyBinding>? _customBindings;
        private readonly Dictionary<Type, Delegate>? _assetResolvers;

        internal TimelineCompileContext(string slotId, Dictionary<string, IPropertyBinding>? customBindings, Dictionary<Type, Delegate>? assetResolvers)
        {
            _slotId = slotId;
            _customBindings = customBindings;
            _assetResolvers = assetResolvers;
        }

        /// <summary>当前正在编译的槽位唯一标识。</summary>
        public string SlotId => _slotId ?? string.Empty;

        /// <summary>解析指定槽位目标的属性绑定，优先查询自定义覆盖绑定，再回退到全局绑定注册表。</summary>
        public bool TryResolveBinding<TTarget>(string propertyId, [NotNullWhen(true)] out IPropertyBinding? binding) where TTarget : class
        {
            if (string.IsNullOrWhiteSpace(propertyId))
            {
                binding = null;
                return false;
            }

            if (_customBindings is not null && _customBindings.TryGetValue(propertyId, out binding))
                return true;

            return PropertyBindingRegistry.TryGetBinding(typeof(TTarget), propertyId, out binding);
        }

        /// <summary>按类型与路径解析外部资产，未注册解析器或未找到资产时返回 <see langword="false"/>。</summary>
        public bool TryResolveAsset<TAsset>(string assetPath, [NotNullWhen(true)] out TAsset? asset) where TAsset : class
        {
            if (!string.IsNullOrWhiteSpace(assetPath)
                && _assetResolvers is not null
                && _assetResolvers.TryGetValue(typeof(TAsset), out Delegate? raw)
                && raw is Func<string, TAsset?> resolver)
            {
                asset = resolver(assetPath);
                return asset is not null;
            }

            asset = null;
            return false;
        }
    }

    /// <summary>将反序列化后的 <see cref="TimelineData"/> 零反射编译为强类型 <see cref="TimelineAsset"/>。</summary>
    public sealed class TimelineCompiler
    {
        private readonly Dictionary<string, ISlotBinder> _binders;
        private readonly Dictionary<Type, Delegate> _assetResolvers;

        /// <summary>初始化时间轴编译器实例。</summary>
        public TimelineCompiler()
        {
            _binders = new Dictionary<string, ISlotBinder>(StringComparer.Ordinal);
            _assetResolvers = new Dictionary<Type, Delegate>();
        }

        private TimelineCompiler(Dictionary<string, ISlotBinder> binders, Dictionary<Type, Delegate> assetResolvers)
        {
            _binders = binders;
            _assetResolvers = assetResolvers;
        }

        /// <summary>克隆当前编译器的槽位绑定与外部资产解析器配置。</summary>
        public TimelineCompiler Clone()
        {
            // 仅浅拷贝字典外壳，ISlotBinder 与解析器委托实例均不可变且可安全共享。
            return new TimelineCompiler(
                new Dictionary<string, ISlotBinder>(_binders, StringComparer.Ordinal),
                new Dictionary<Type, Delegate>(_assetResolvers));
        }

        /// <summary>检查指定槽位标识是否已注册绑定。</summary>
        public bool HasSlot(string slotId) => !string.IsNullOrEmpty(slotId) && _binders.ContainsKey(slotId);

        /// <summary>注册指定槽位的目标类型与可选动态属性绑定覆盖。</summary>
        public TimelineCompiler BindSlot<TTarget>(string slotId, IReadOnlyList<IPropertyBinding>? customBindings = null) where TTarget : class
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(slotId);
            if (_binders.ContainsKey(slotId))
                throw new ArgumentException($"Slot '{slotId}' is already bound.", nameof(slotId));

            Dictionary<string, IPropertyBinding>? customMap = null;
            if (customBindings is not null)
            {
                customMap = new Dictionary<string, IPropertyBinding>(customBindings.Count, StringComparer.Ordinal);
                for (int i = 0; i < customBindings.Count; i++)
                {
                    IPropertyBinding entry = customBindings[i]
                        ?? throw new ArgumentException($"Custom binding at index {i} for slot '{slotId}' cannot be null.", nameof(customBindings));
                    if (!entry.TargetType.IsAssignableFrom(typeof(TTarget)))
                    {
                        throw new ArgumentException(
                            $"Custom binding '{entry.PropertyId}' targets '{entry.TargetType.FullName}', incompatible with '{typeof(TTarget).FullName}'.",
                            nameof(customBindings));
                    }
                    customMap[entry.PropertyId] = entry;
                }
            }

            _binders.Add(slotId, new SlotBinder<TTarget>(customMap));
            return this;
        }

        /// <summary>注册或覆盖指定资产类型的路径解析器，供轨道编译阶段按路径解析外部资产。</summary>
        public TimelineCompiler SetAssetResolver<TAsset>(Func<string, TAsset?> resolver) where TAsset : class
        {
            ArgumentNullException.ThrowIfNull(resolver);
            _assetResolvers[typeof(TAsset)] = resolver;
            return this;
        }

        /// <summary>校验槽位与轨道契约并编译生成时间轴蓝图；返回的 <see cref="TimelineAsset"/> 直接引用 <paramref name="data"/> 中的曲线与节点实例。</summary>
        public TimelineAsset Compile(TimelineData data)
        {
            ArgumentNullException.ThrowIfNull(data);
            if (!float.IsFinite(data.Duration) || data.Duration < 0f)
                throw new InvalidDataException($"Invalid timeline duration: {data.Duration}.");
            if (data.Slots is null)
                throw new InvalidDataException($"Timeline '{data.Name}' has null Slots collection.");

            TimelineAsset asset = new(data.Name ?? string.Empty);
            HashSet<string> seenSlotIds = new(StringComparer.Ordinal);

            for (int i = 0; i < data.Slots.Count; i++)
            {
                TimelineSlotData? slotData = data.Slots[i];
                if (slotData is null)
                    throw new InvalidDataException($"Timeline '{data.Name}' contains a null slot at index {i}.");
                if (string.IsNullOrWhiteSpace(slotData.SlotId))
                    throw new InvalidDataException($"Timeline '{data.Name}' contains an empty SlotId at index {i}.");
                if (!seenSlotIds.Add(slotData.SlotId))
                    throw new InvalidDataException($"Timeline '{data.Name}' contains duplicate SlotId '{slotData.SlotId}'.");
                if (!_binders.TryGetValue(slotData.SlotId, out ISlotBinder? binder))
                    throw new InvalidDataException($"Timeline '{data.Name}' references unbound slot '{slotData.SlotId}'.");

                binder.BuildSlot(asset, slotData, _assetResolvers);
            }

            asset.WrapMode = data.WrapMode;
            // 仅在显式指定正时长时覆盖自动计算，data.Duration == 0 时保留未指定状态以回退 ComputeDuration()。
            if (data.Duration > 0f)
                asset.Duration = data.Duration;
            return asset;
        }

        private interface ISlotBinder
        {
            void BuildSlot(TimelineAsset asset, TimelineSlotData slotData, Dictionary<Type, Delegate> assetResolvers);
        }

        private sealed class SlotBinder<TTarget>(Dictionary<string, IPropertyBinding>? customBindings) : ISlotBinder where TTarget : class
        {
            public void BuildSlot(TimelineAsset asset, TimelineSlotData slotData, Dictionary<Type, Delegate> assetResolvers)
            {
                if (slotData.Tracks is null)
                    throw new InvalidDataException($"Slot '{slotData.SlotId}' has null Tracks collection.");

                ObjectTrack<TTarget> objectTrack = asset.AddObjectTrack<TTarget>(slotData.SlotId);
                TimelineCompileContext context = new(slotData.SlotId, customBindings, assetResolvers);
                for (int i = 0; i < slotData.Tracks.Count; i++)
                {
                    TimelineTrackData? trackData = slotData.Tracks[i];
                    if (trackData is null)
                        throw new InvalidDataException($"Slot '{slotData.SlotId}' contains a null track at index {i}.");

                    trackData.CompileInto(objectTrack, context);
                }
            }
        }
    }
}
