#nullable enable

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Apotheosis.Runtime.Foundation.Serialization;
using Apotheosis.Runtime.Utils;

namespace Apotheosis.Runtime.Animation.Curves
{
    /// <summary>泛型动画曲线：维护时间戳有序不变式，支持 O(log N) 二分查表与零 GC 求值。</summary>
    [JsonModel]
    public sealed partial class AnimationCurve<T> : IAnimationSource<T>
    {
        [JsonField("keys", CustomWrite = nameof(WriteKeys))]
        private Keyframe<T>[] _keys;
        private int _count;
        private readonly ICurveSegmentEvaluator<T> _evaluator;

        /// <summary>早于首帧时间时的包裹模式。</summary>
        [JsonField("preWrap")]
        public WrapMode PreWrapMode { get; set; }

        /// <summary>晚于尾帧时间时的包裹模式。</summary>
        [JsonField("postWrap")]
        public WrapMode PostWrapMode { get; set; }

        /// <summary>当前关键帧数量。</summary>
        public int KeyCount => _count;

        /// <summary>首帧时间戳；空曲线返回 0。</summary>
        public float StartTime => _count > 0 ? _keys[0].Time : 0f;

        /// <summary>尾帧时间戳；空曲线返回 0。</summary>
        public float EndTime => _count > 0 ? _keys[_count - 1].Time : 0f;

        /// <summary>曲线首尾跨度时长；不足 2 帧时返回 0。</summary>
        public float Duration => _count > 1 ? _keys[_count - 1].Time - _keys[0].Time : 0f;

        /// <summary>关键帧只读切片视图（零分配）。</summary>
        public ReadOnlySpan<Keyframe<T>> Keys => _keys.AsSpan(0, _count);

        /// <summary>按索引访问已排序的关键帧。</summary>
        public Keyframe<T> this[int index]
        {
            get
            {
                if ((uint)index >= (uint)_count)
                    throw new ArgumentOutOfRangeException(nameof(index));
                return _keys[index];
            }
        }

        /// <summary>创建空曲线。</summary>
        public AnimationCurve(WrapMode wrapMode = WrapMode.Clamp, ICurveSegmentEvaluator<T>? evaluator = null)
            : this(wrapMode, wrapMode, evaluator)
        {
        }

        /// <summary>使用独立的前后包裹模式创建空曲线。</summary>
        public AnimationCurve(WrapMode preWrapMode, WrapMode postWrapMode, ICurveSegmentEvaluator<T>? evaluator = null)
        {
            _keys = Array.Empty<Keyframe<T>>();
            _count = 0;
            PreWrapMode = preWrapMode;
            PostWrapMode = postWrapMode;
            _evaluator = evaluator ?? DefaultCurveEvaluator<T>.Instance;
        }

        /// <summary>从已有关键帧集合构造曲线（自动稳定排序）。</summary>
        public AnimationCurve(IEnumerable<Keyframe<T>> keys, WrapMode preWrapMode = WrapMode.Clamp, WrapMode postWrapMode = WrapMode.Clamp, ICurveSegmentEvaluator<T>? evaluator = null)
            : this(preWrapMode, postWrapMode, evaluator)
        {
            if (keys is null)
                throw new ArgumentNullException(nameof(keys));

            if (keys is ICollection<Keyframe<T>> collection && collection.Count > 0)
            {
                _keys = new Keyframe<T>[collection.Count];
                int idx = 0;
                foreach (Keyframe<T> key in collection)
                    _keys[idx++] = key;
                _count = idx;
                StableSortKeys();
                return;
            }

            foreach (Keyframe<T> key in keys)
                AddKey(key);
        }

        /// <summary>按时间戳顺序插入关键帧（允许重复时间戳，同时间按插入先后稳定排列）。</summary>
        public int AddKey(Keyframe<T> key)
        {
            EnsureCapacity(_count + 1);

            // 顺序追加快路径
            if (_count == 0 || key.Time >= _keys[_count - 1].Time)
            {
                _keys[_count] = key;
                return _count++;
            }

            // 二分查找上界（第一个 Time > key.Time 的位置），保持同时间戳相对顺序稳定
            int lo = 0;
            int hi = _count;
            while (lo < hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (_keys[mid].Time <= key.Time)
                    lo = mid + 1;
                else
                    hi = mid;
            }

            Array.Copy(_keys, lo, _keys, lo + 1, _count - lo);
            _keys[lo] = key;
            _count++;
            return lo;
        }

        /// <summary>移除指定索引的关键帧。</summary>
        public void RemoveAt(int index)
        {
            if ((uint)index >= (uint)_count)
                throw new ArgumentOutOfRangeException(nameof(index));

            int tail = _count - index - 1;
            if (tail > 0)
                Array.Copy(_keys, index + 1, _keys, index, tail);
            _keys[--_count] = default;
        }

        /// <summary>清空全部关键帧。</summary>
        public void Clear()
        {
            if (_count > 0)
            {
                Array.Clear(_keys, 0, _count);
                _count = 0;
            }
        }

        /// <summary>在指定时间点对曲线求值（全程 O(log N)、0 字节堆分配）。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public T Evaluate(float time) => Evaluate(time, _evaluator);

        /// <summary>使用自定义求值策略在指定时间点对曲线求值。</summary>
        public T Evaluate(float time, ICurveSegmentEvaluator<T> evaluator)
        {
            int count = _count;
            if (count == 0)
                return default!;
            if (count == 1)
                return _keys[0].Value;

            if (float.IsNaN(time) || float.IsNegativeInfinity(time))
                return _keys[0].Value;
            if (float.IsPositiveInfinity(time))
                return _keys[count - 1].Value;

            float firstTime = _keys[0].Time;
            float lastTime = _keys[count - 1].Time;
            float t = WrapTime(time, firstTime, lastTime, PreWrapMode, PostWrapMode);

            if (t <= firstTime)
                return _keys[0].Value;
            if (t >= lastTime)
                return _keys[count - 1].Value;

            // 二分查找满足 _keys[lo].Time <= t < _keys[lo + 1].Time 的最大索引 lo
            int lo = 0;
            int hi = count - 1;
            while (lo + 1 < hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (_keys[mid].Time <= t)
                    lo = mid;
                else
                    hi = mid;
            }

            Keyframe<T> k0 = _keys[lo];
            Keyframe<T> k1 = _keys[hi];

            float dt = k1.Time - k0.Time;
            if (!(dt > 0f))
                return k0.Value;

            switch (k0.Interpolation)
            {
                case CurveInterpolation.Step:
                    return k0.Value;

                case CurveInterpolation.Hermite:
                {
                    float u = (t - k0.Time) / dt;
                    return evaluator.EvaluateHermite(k0.Value, k0.OutTangent, k1.Value, k1.InTangent, dt, u);
                }

                default:
                {
                    float u = (t - k0.Time) / dt;
                    float eased = MathUtils.EvaluateEase(k0.Ease, u);
                    return evaluator.EvaluateEase(k0.Value, k1.Value, eased);
                }
            }
        }

        /// <summary>根据前后包裹模式将任意有限时间折叠至 [<paramref name="firstTime"/>, <paramref name="lastTime"/>]。</summary>
        public static float WrapTime(float time, float firstTime, float lastTime, WrapMode preWrap, WrapMode postWrap)
        {
            float duration = lastTime - firstTime;
            if (!(duration > 0f) || float.IsNaN(time))
                return firstTime;

            if (time < firstTime)
                return FoldTime(time, firstTime, lastTime, duration, preWrap);
            if (time > lastTime)
                return FoldTime(time, firstTime, lastTime, duration, postWrap);
            return time;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float FoldTime(float time, float firstTime, float lastTime, float duration, WrapMode mode)
        {
            switch (mode)
            {
                case WrapMode.Loop:
                {
                    float mod = (time - firstTime) % duration;
                    if (mod < 0f)
                        mod += duration;
                    float result = firstTime + mod;
                    // 防止极小负值加上 duration 后浮点舍入落到 lastTime 之外
                    return result > lastTime || result < firstTime ? firstTime : result;
                }

                case WrapMode.PingPong:
                {
                    float period = duration * 2f;
                    float mod = (time - firstTime) % period;
                    if (mod < 0f)
                        mod += period;
                    float folded = mod <= duration ? mod : period - mod;
                    float result = firstTime + folded;
                    return Math.Clamp(result, firstTime, lastTime);
                }

                default:
                    return time < firstTime ? firstTime : lastTime;
            }
        }

        [JsonConstructor]
        private AnimationCurve(WrapMode preWrapMode, WrapMode postWrapMode, Keyframe<T>[]? keys)
            : this(keys ?? Array.Empty<Keyframe<T>>(), preWrapMode, postWrapMode)
        {
        }

        private void WriteKeys(Utf8JsonWriter writer, IValueCodec<T> codec)
        {
            // 仅写出有效区间 [0, _count)，避免扩容后的尾随默认槽位泄漏到 JSON。
            writer.WriteStartArray();
            for (int i = 0; i < _count; i++)
                _keys[i].WriteJson(writer, codec);
            writer.WriteEndArray();
        }

        private void EnsureCapacity(int required)
        {
            if (_keys.Length >= required)
                return;

            int newCapacity = _keys.Length == 0 ? 4 : _keys.Length * 2;
            if (newCapacity < required)
                newCapacity = required;
            Array.Resize(ref _keys, newCapacity);
        }

        private void StableSortKeys()
        {
            // 插入排序：稳定且对已有序/小规模关键帧数组几乎 O(N) 无额外堆分配
            for (int i = 1; i < _count; i++)
            {
                Keyframe<T> current = _keys[i];
                int j = i - 1;
                while (j >= 0 && _keys[j].Time > current.Time)
                {
                    _keys[j + 1] = _keys[j];
                    j--;
                }
                _keys[j + 1] = current;
            }
        }
    }
}
