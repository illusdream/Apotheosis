#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Apotheosis.Runtime.Animation.Curves;

namespace Apotheosis.Runtime.Animation.Timeline
{
    /// <summary>可供多个播放实例共享的时间轴蓝图。</summary>
    public sealed class TimelineAsset(string name = "")
    {
        // 只追加槽位，让注册顺序同时决定运行态数组下标和采样顺序。
        private readonly OrderedDictionary<string, ObjectTrack> _slots = new(StringComparer.Ordinal);
        private float? _duration;

        /// <summary>时间轴名称。</summary>
        public string Name { get; set; } = name;
        /// <summary>播放时长，未指定时取所有轨道的最晚结束时间。</summary>
        public float Duration { get => _duration ?? ComputeDuration(); set => _duration = value; }
        /// <summary>播放实例默认使用的时间包裹模式。</summary>
        public WrapMode WrapMode { get; set; } = WrapMode.Clamp;
        /// <summary>按注册顺序排列的全部对象槽位。</summary>
        public IReadOnlyList<ObjectTrack> Slots => _slots.Values;

        /// <summary>以唯一标识添加指定目标类型的对象槽位。</summary>
        public ObjectTrack<TTarget> AddObjectTrack<TTarget>(string slotId) where TTarget : class
        {
            ObjectTrack<TTarget> track = new(this, slotId);
            _slots.Add(track.SlotId, track);
            return track;
        }

        /// <summary>按区分大小写的标识查找对象槽位。</summary>
        public bool TryGetSlot(string slotId, [NotNullWhen(true)] out ObjectTrack? track) => _slots.TryGetValue(slotId, out track);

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

    /// <summary>使用强类型绑定参数创建时间轴实例。</summary>
    public sealed class TimelineAsset<TBindings>(TimelineAsset asset, Action<TimelineRuntime, TBindings> bind) where TBindings : struct
    {
        /// <summary>各播放实例共享的时间轴蓝图。</summary>
        public TimelineAsset Asset { get; } = asset;

        /// <summary>创建播放实例并应用本次绑定参数。</summary>
        public TimelineRuntime CreateRuntime(in TBindings bindings)
        {
            // 绑定只写入新实例，同一蓝图可以同时驱动不同对象。
            TimelineRuntime runtime = new(Asset);
            bind(runtime, bindings);
            return runtime;
        }
    }
}
