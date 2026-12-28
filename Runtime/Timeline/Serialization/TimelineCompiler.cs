#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using Apotheosis.Runtime.Foundation;

namespace Apotheosis.Runtime.Timeline.Serialization
{
    /// <summary>向多态轨道自编译过程提供槽位上下文与外部资产解析能力。</summary>
    public readonly struct TimelineCompileContext
    {
        private readonly string _slotId;
        private readonly Dictionary<Type, Delegate>? _assetResolvers;

        internal TimelineCompileContext(string slotId, Dictionary<Type, Delegate>? assetResolvers)
        {
            _slotId = slotId;
            _assetResolvers = assetResolvers;
        }

        /// <summary>当前正在编译的槽位唯一标识。</summary>
        public string SlotId => _slotId ?? string.Empty;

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
        private readonly Dictionary<Type, Delegate> _assetResolvers;

        /// <summary>初始化时间轴编译器实例。</summary>
        public TimelineCompiler()
        {
            _assetResolvers = new Dictionary<Type, Delegate>();
        }

        private TimelineCompiler(Dictionary<Type, Delegate> assetResolvers)
        {
            _assetResolvers = assetResolvers;
        }

        /// <summary>克隆当前编译器的外部资产解析器配置。</summary>
        public TimelineCompiler Clone() => new(new Dictionary<Type, Delegate>(_assetResolvers));

        /// <summary>注册或覆盖指定资产类型的路径解析器，供轨道编译阶段按路径解析外部资产。</summary>
        public TimelineCompiler SetAssetResolver<TAsset>(Func<string, TAsset?> resolver) where TAsset : class
        {
            ArgumentNullException.ThrowIfNull(resolver);
            _assetResolvers[typeof(TAsset)] = resolver;
            return this;
        }

        /// <summary>校验输入声明与轨道契约并编译生成时间轴蓝图；返回的 <see cref="TimelineAsset"/> 直接引用 <paramref name="data"/> 中的节点实例。</summary>
        public TimelineAsset Compile(TimelineData data)
        {
            ArgumentNullException.ThrowIfNull(data);
            if (!float.IsFinite(data.Duration) || data.Duration < 0f)
                throw new InvalidDataException($"Invalid timeline duration: {data.Duration}.");
            if (data.Tracks is null)
                throw new InvalidDataException($"Timeline '{data.Name}' has null Tracks collection.");
            if (data.Inputs is null)
                throw new InvalidDataException($"Timeline '{data.Name}' has null Inputs collection.");

            ApotheosisBootstrap.EnsureCoreRegistriesInitialized();

            TimelineAsset asset = new(data.Name ?? string.Empty);

            if (data.Tracks.Count > 0)
            {
                ObjectTrack<TimelineContext> globalSlot = asset.GetOrCreateGlobalSlot();
                TimelineCompileContext globalContext = new(TimelineAsset.GlobalSlotId, _assetResolvers);
                for (int i = 0; i < data.Tracks.Count; i++)
                {
                    TimelineTrackData? trackData = data.Tracks[i];
                    if (trackData is null)
                        throw new InvalidDataException($"Timeline '{data.Name}' contains a null global track at index {i}.");

                    trackData.CompileInto(globalSlot, in globalContext);
                }
            }

            HashSet<string> seenInputIds = new(StringComparer.Ordinal);
            for (int i = 0; i < data.Inputs.Count; i++)
            {
                TimelineInputData? inputData = data.Inputs[i];
                if (inputData is null)
                    throw new InvalidDataException($"Timeline '{data.Name}' contains a null input at index {i}.");
                if (string.IsNullOrWhiteSpace(inputData.Id))
                    throw new InvalidDataException($"Timeline '{data.Name}' contains an empty input id at index {i}.");
                if (!seenInputIds.Add(inputData.Id))
                    throw new InvalidDataException($"Timeline '{data.Name}' contains duplicate input id '{inputData.Id}'.");
                if (string.IsNullOrWhiteSpace(inputData.Type))
                    throw new InvalidDataException($"Timeline '{data.Name}' input '{inputData.Id}' has an empty type.");
                if (inputData.Tracks is null)
                    throw new InvalidDataException($"Timeline '{data.Name}' input '{inputData.Id}' has null Tracks collection.");
                if (!TimelineInputRegistry.TryGet(inputData.Type, out TimelineInputDescriptor? descriptor))
                    throw new InvalidDataException($"Timeline '{data.Name}' input '{inputData.Id}' references unknown input type '{inputData.Type}'.");

                Dictionary<string, ObjectTrack> memberSlots = new(StringComparer.Ordinal);
                List<TimelineInputSlotBinding> slotBindings = new();

                for (int j = 0; j < inputData.Tracks.Count; j++)
                {
                    TimelineTrackData? trackData = inputData.Tracks[j];
                    if (trackData is null)
                        throw new InvalidDataException($"Timeline '{data.Name}' input '{inputData.Id}' contains a null track at index {j}.");
                    if (string.IsNullOrWhiteSpace(trackData.Target))
                        throw new InvalidDataException($"Track '{trackData.Name}' in input '{inputData.Id}' must specify a target.");
                    if (!descriptor.TryGetMember(trackData.Target, out TimelineMemberDescriptor? member))
                        throw new InvalidDataException($"Timeline '{data.Name}' input '{inputData.Id}' ({descriptor.TypeId}) has no member '{trackData.Target}'.");

                    string displaySlotId = $"{inputData.Id}.{member.Key}";
                    if (!memberSlots.TryGetValue(member.Key, out ObjectTrack? slot))
                    {
                        string internalSlotId = asset.TryGetSlot(displaySlotId, out _) ? $"#{i}:{displaySlotId}" : displaySlotId;
                        slot = member.CreateTrack(internalSlotId);
                        asset.RegisterSlot(slot);
                        memberSlots.Add(member.Key, slot);
                        slotBindings.Add(new TimelineInputSlotBinding(slot.SlotIndex, member));
                    }

                    TimelineCompileContext context = new(displaySlotId, _assetResolvers);
                    member.CompileTrackData(trackData, slot, in context);
                }

                asset.RegisterInput(inputData.Id, descriptor, slotBindings.Count == 0 ? Array.Empty<TimelineInputSlotBinding>() : slotBindings.ToArray());
            }

            asset.WrapMode = data.WrapMode;
            // 仅在显式指定正时长时覆盖自动计算，data.Duration == 0 时保留未指定状态以回退 ComputeDuration()。
            if (data.Duration > 0f)
                asset.Duration = data.Duration;
            return asset;
        }
    }
}
