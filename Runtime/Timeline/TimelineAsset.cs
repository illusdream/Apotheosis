#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Apotheosis.Runtime.Animation.Curves;

namespace Apotheosis.Runtime.Timeline
{
    /// <summary>描述时间轴输入下属叶槽位与成员描述符的绑定关系。</summary>
    public readonly struct TimelineInputSlotBinding(int slotIndex, TimelineMemberDescriptor member)
    {
        /// <summary>叶槽位在所属蓝图中的索引。</summary>
        public int SlotIndex { get; } = slotIndex;

        /// <summary>对应的输入成员描述符。</summary>
        public TimelineMemberDescriptor Member { get; } = member ?? throw new ArgumentNullException(nameof(member));
    }

    /// <summary>描述时间轴中单个输入声明及其关联叶槽位的只读元数据。</summary>
    public sealed class TimelineInputBindingInfo
    {
        private readonly TimelineInputSlotBinding[] _slotBindings;

        internal TimelineInputBindingInfo(int inputIndex, string id, TimelineInputDescriptor descriptor, TimelineInputSlotBinding[] slotBindings)
        {
            InputIndex = inputIndex;
            Id = id;
            Descriptor = descriptor;
            _slotBindings = slotBindings;
        }

        /// <summary>输入在蓝图中的声明索引。</summary>
        public int InputIndex { get; }

        /// <summary>输入在当前时间轴内的唯一标识。</summary>
        public string Id { get; }

        /// <summary>输入对应的静态类型描述符。</summary>
        public TimelineInputDescriptor Descriptor { get; }

        /// <summary>该输入下属全部叶槽位绑定关系。</summary>
        public IReadOnlyList<TimelineInputSlotBinding> SlotBindings => _slotBindings;

        internal TimelineInputSlotBinding[] SlotBindingsArray => _slotBindings;
    }

    /// <summary>可供多个播放实例共享的时间轴蓝图。</summary>
    public sealed class TimelineAsset(string name = "")
    {
        /// <summary>顶层全局轨道槽位的内部标识。</summary>
        public const string GlobalSlotId = "__global__";

        // 只追加槽位与输入，让注册顺序同时决定运行态数组下标和采样顺序。
        private readonly OrderedDictionary<string, ObjectTrack> _slots = new(StringComparer.Ordinal);
        private readonly OrderedDictionary<string, TimelineInputBindingInfo> _inputs = new(StringComparer.Ordinal);
        private ObjectTrack<TimelineContext>? _globalSlot;
        private float? _duration;

        /// <summary>时间轴名称。</summary>
        public string Name { get; set; } = name;

        /// <summary>播放时长，未指定时取所有轨道的最晚结束时间。</summary>
        public float Duration { get => _duration ?? ComputeDuration(); set => _duration = value; }

        /// <summary>播放实例默认使用的时间包裹模式。</summary>
        public WrapMode WrapMode { get; set; } = WrapMode.Clamp;

        /// <summary>按注册顺序排列的全部内部对象槽位。</summary>
        public IReadOnlyList<ObjectTrack> Slots => _slots.Values;

        /// <summary>按声明顺序排列的全部时间轴输入元数据。</summary>
        public IReadOnlyList<TimelineInputBindingInfo> Inputs => _inputs.Values;

        /// <summary>顶层全局轨道槽位（未添加全局轨道时为 <see langword="null"/>）。</summary>
        public ObjectTrack<TimelineContext>? GlobalSlot => _globalSlot;

        /// <summary>获取或创建顶层全局 <see cref="TimelineContext"/> 槽位。</summary>
        public ObjectTrack<TimelineContext> GetOrCreateGlobalSlot()
        {
            if (_globalSlot is not null)
                return _globalSlot;

            ObjectTrack<TimelineContext> slot = new(GlobalSlotId);
            RegisterSlot(slot);
            _globalSlot = slot;
            return slot;
        }

        /// <summary>向顶层全局槽位追加轨道并返回该轨道实例。</summary>
        public TTrack AddGlobalTrack<TTrack>(TTrack track) where TTrack : TimelineTrack<TimelineContext>
            => GetOrCreateGlobalSlot().AddTrack(track);

        /// <summary>以唯一标识添加指定目标类型的对象槽位。</summary>
        public ObjectTrack<TTarget> AddObjectTrack<TTarget>(string slotId)
        {
            ObjectTrack<TTarget> track = new(slotId);
            RegisterSlot(track);
            return track;
        }

        internal ObjectTrack RegisterSlot(ObjectTrack slot)
        {
            ArgumentNullException.ThrowIfNull(slot);
            if (_slots.ContainsKey(slot.SlotId))
                throw new ArgumentException($"Slot '{slot.SlotId}' already exists on timeline '{Name}'.", nameof(slot));

            slot.Attach(this, _slots.Count);
            _slots.Add(slot.SlotId, slot);
            return slot;
        }

        /// <summary>向蓝图注册输入声明及其关联叶槽位绑定关系。</summary>
        public TimelineInputBindingInfo RegisterInput(string inputId, TimelineInputDescriptor descriptor, params TimelineInputSlotBinding[] slotBindings)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(inputId);
            ArgumentNullException.ThrowIfNull(descriptor);
            ArgumentNullException.ThrowIfNull(slotBindings);
            if (_inputs.ContainsKey(inputId))
                throw new ArgumentException($"Input '{inputId}' already exists on timeline '{Name}'.", nameof(inputId));

            TimelineInputSlotBinding[] copied = slotBindings.Length == 0 ? Array.Empty<TimelineInputSlotBinding>() : new TimelineInputSlotBinding[slotBindings.Length];
            for (int i = 0; i < slotBindings.Length; i++)
            {
                TimelineInputSlotBinding binding = slotBindings[i];
                if (binding.SlotIndex < 0 || binding.SlotIndex >= _slots.Count)
                    throw new ArgumentOutOfRangeException(nameof(slotBindings), binding.SlotIndex, $"Slot index {binding.SlotIndex} is out of range.");
                if (binding.Member is null)
                    throw new ArgumentException("Slot binding member cannot be null.", nameof(slotBindings));
                if (!descriptor.TryGetMember(binding.Member.Key, out TimelineMemberDescriptor? registered) || !ReferenceEquals(registered, binding.Member))
                    throw new ArgumentException($"Member '{binding.Member.Key}' does not belong to descriptor '{descriptor.TypeId}'.", nameof(slotBindings));

                ObjectTrack slot = _slots.GetAt(binding.SlotIndex).Value;
                if (slot.TargetType != binding.Member.LeafType)
                {
                    throw new ArgumentException(
                        $"Slot '{slot.SlotId}' target type '{slot.TargetType.FullName}' does not match member '{binding.Member.Key}' leaf type '{binding.Member.LeafType.FullName}'.",
                        nameof(slotBindings));
                }

                copied[i] = binding;
            }

            TimelineInputBindingInfo info = new(_inputs.Count, inputId, descriptor, copied);
            _inputs.Add(inputId, info);
            return info;
        }

        /// <summary>按区分大小写的标识查找内部对象槽位。</summary>
        public bool TryGetSlot(string slotId, [NotNullWhen(true)] out ObjectTrack? track)
        {
            if (string.IsNullOrEmpty(slotId))
            {
                track = null;
                return false;
            }
            return _slots.TryGetValue(slotId, out track);
        }

        /// <summary>按区分大小写的标识查找输入声明元数据。</summary>
        public bool TryGetInput(string inputId, [NotNullWhen(true)] out TimelineInputBindingInfo? input)
        {
            if (string.IsNullOrEmpty(inputId))
            {
                input = null;
                return false;
            }
            return _inputs.TryGetValue(inputId, out input);
        }

        /// <summary>计算所有轨道的最晚结束时间。</summary>
        public float ComputeDuration()
        {
            float duration = 0f;
            foreach (ObjectTrack slot in _slots.Values)
            {
                foreach (TimelineTrack track in slot.Tracks)
                    duration = Math.Max(duration, track.ComputeDuration());
            }
            return duration;
        }
    }
}
