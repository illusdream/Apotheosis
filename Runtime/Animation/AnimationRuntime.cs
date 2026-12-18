#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace Apotheosis.Runtime.Animation
{
    /// <summary>推进共享混合器并将动画结果写回多个目标。</summary>
    public sealed class AnimationRuntime
    {
        private readonly List<IAnimationBinderHost> _binders = new();

        /// <summary>所有目标共用的动画混合器。</summary>
        public AnimationMixer Mixer { get; }

        /// <summary>已注册的动画目标数。</summary>
        public int TargetCount => _binders.Count;

        /// <summary>创建动画运行时，可指定混合器。</summary>
        public AnimationRuntime(AnimationMixer? mixer = null)
        {
            Mixer = mixer ?? new AnimationMixer();
        }

        /// <summary>注册动画目标，类型和前缀一致时复用已有绑定器。</summary>
        public AnimationBinder<TTarget> AddTarget<TTarget>(TTarget target, string? propertyPrefix = null) where TTarget : class
        {
            ArgumentNullException.ThrowIfNull(target);
            int index = IndexOfTarget(target);
            if (index >= 0)
            {
                if (_binders[index] is not AnimationBinder<TTarget> existing)
                    throw new InvalidOperationException("该动画目标已使用不同的泛型类型注册。");
                if (existing.PropertyPrefix != AnimationBinder<TTarget>.NormalizePropertyPrefix(propertyPrefix))
                    throw new InvalidOperationException("该动画目标已使用不同的属性路径前缀注册。");
                return existing;
            }

            AnimationBinder<TTarget> binder = new(Mixer, target, propertyPrefix);
            _binders.Add(binder);
            return binder;
        }

        private int IndexOfTarget(object target)
        {
            for (int i = 0; i < _binders.Count; i++)
            {
                if (ReferenceEquals(_binders[i].TargetObject, target))
                    return i;
            }
            return -1;
        }

        /// <summary>按目标实例查找对应的强类型绑定器。</summary>
        public bool TryGetBinder<TTarget>(TTarget target, [NotNullWhen(true)] out AnimationBinder<TTarget>? binder) where TTarget : class
        {
            int index = IndexOfTarget(target);
            binder = index >= 0 ? _binders[index] as AnimationBinder<TTarget> : null;
            return binder is not null;
        }

        /// <summary>移除指定目标，可还原其受驱动属性的初值。</summary>
        public bool RemoveTarget(object target, bool restoreInitial = false)
        {
            int index = IndexOfTarget(target);
            if (index < 0)
                return false;

            // 其他目标仍在播放，只释放当前目标的通道。
            _binders[index].Release(restoreInitial);
            _binders.RemoveAt(index);
            return true;
        }

        /// <summary>推进动画时钟。</summary>
        public void Update(float deltaTime = 1f / 60f) => Mixer.Update(deltaTime);

        /// <summary>求值并写回当前帧。</summary>
        public void Evaluate()
        {
            Mixer.Evaluate();
            Apply();
        }

        /// <summary>将当前混合结果写回所有目标。</summary>
        public void Apply()
        {
            for (int i = 0; i < _binders.Count; i++)
                _binders[i].Apply();
        }

        /// <summary>推进动画时钟、求值并写回所有目标。</summary>
        public void Step(float deltaTime = 1f / 60f)
        {
            Mixer.Update(deltaTime);
            Mixer.Evaluate();
            Apply();
        }

        /// <summary>停止所有动画，默认保留末帧。</summary>
        public void Stop(bool restoreInitial = false)
        {
            Mixer.Stop();
            for (int i = 0; i < _binders.Count; i++)
                _binders[i].Release(restoreInitial);
        }
    }
}
