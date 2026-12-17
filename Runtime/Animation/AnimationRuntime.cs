#nullable enable

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Animation.Blending;
using Apotheosis.Runtime.Foundation.Binding;

namespace Apotheosis.Runtime.Animation
{
    /// <summary>将动画混合结果写回目标对象的已绑定属性。</summary>
    public sealed class AnimationRuntime<TTarget> where TTarget : class
    {
        private readonly OrderedDictionary<string, IChannel> _channels = new(StringComparer.Ordinal);
        private readonly RegistryBinder _binder;

        /// <summary>负责播放和求值的动画混合器。</summary>
        public AnimationMixer Mixer { get; }

        /// <summary>当前写回目标。</summary>
        public TTarget? Target { get; private set; }

        /// <summary>已绑定的属性通道数。</summary>
        public int ChannelCount => _channels.Count;

        /// <summary>创建动画运行时，可指定目标和混合器。</summary>
        public AnimationRuntime(TTarget? target = null, AnimationMixer? mixer = null)
        {
            Mixer = mixer ?? new AnimationMixer();
            Target = target;
            _binder = new RegistryBinder(this);
        }

        /// <summary>绑定属性，能读取时从目标捕获基值。</summary>
        public void Bind<TValue>(IValueWriter<TTarget, TValue> writer)
        {
            ArgumentNullException.ThrowIfNull(writer);
            BindChannel<TValue>(writer, Mixer.GetOrCreateSlot<TValue>(writer.PropertyId));
        }

        /// <summary>以指定基值绑定属性。</summary>
        public void Bind<TValue>(IValueWriter<TTarget, TValue> writer, TValue baseValue)
        {
            ArgumentNullException.ThrowIfNull(writer);
            BindChannel<TValue>(writer, Mixer.GetOrCreateSlot<TValue>(writer.PropertyId), true, baseValue);
        }

        /// <summary>以指定累加器绑定属性，能读取时从目标捕获基值。</summary>
        public void Bind<TValue, TAccumulator>(IValueWriter<TTarget, TValue> writer) where TAccumulator : struct, IValueAccumulator<TValue>
        {
            ArgumentNullException.ThrowIfNull(writer);
            BindChannel<TValue>(writer, Mixer.GetOrCreateSlot<TValue, TAccumulator>(writer.PropertyId));
        }

        /// <summary>以指定累加器和基值绑定属性。</summary>
        public void Bind<TValue, TAccumulator>(IValueWriter<TTarget, TValue> writer, TValue baseValue) where TAccumulator : struct, IValueAccumulator<TValue>
        {
            ArgumentNullException.ThrowIfNull(writer);
            BindChannel<TValue>(writer, Mixer.GetOrCreateSlot<TValue, TAccumulator>(writer.PropertyId), true, baseValue);
        }

        private void BindChannel<TValue>(IValueWriter<TTarget, TValue> writer, AnimationSlot<TValue> slot, bool hasBaseValue = false, TValue baseValue = default!,
            IValueReader<TTarget, TValue>? reader = null)
        {
            Channel<TValue> channel = new(writer, slot, reader ?? writer as IValueReader<TTarget, TValue>);
            if (hasBaseValue)
                channel.SetBaseValue(baseValue);
            else if (Target is not null)
                channel.Capture(Target);

            _channels[writer.PropertyId] = channel;
        }

        /// <summary>尝试从注册表绑定指定的可写属性。</summary>
        public bool TryBindFromRegistry(string propertyId)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(propertyId);
            return PropertyBindingRegistry.TryGetBinding(typeof(TTarget), propertyId, out IPropertyBinding? binding) && _binder.TryBind(binding);
        }

        /// <summary>绑定目标及其基类的所有可写属性，返回本次绑定数。</summary>
        public int BindAllFromRegistry()
        {
            HashSet<string> seen = new(StringComparer.Ordinal);
            int count = 0;
            for (Type? current = typeof(TTarget); current is not null; current = current.BaseType)
            {
                if (!PropertyBindingRegistry.TryGetBindings(current, out var bindings))
                    continue;

                foreach (IPropertyBinding binding in bindings)
                {
                    // 派生类的只读属性也会遮蔽基类的同名写入器。
                    if (seen.Add(binding.PropertyId) && _binder.TryBind(binding))
                        count++;
                }
            }
            return count;
        }

        /// <summary>移除指定属性的写回通道。</summary>
        public bool Unbind(string propertyId) => _channels.Remove(propertyId);

        /// <summary>切换目标并捕获新基值，可还原旧目标的受驱动属性。</summary>
        public void SetTarget(TTarget? target, bool restorePrevious = false)
        {
            if (ReferenceEquals(Target, target))
                return;

            ReleaseChannels(restorePrevious);
            Target = target;
            foreach (IChannel channel in _channels.Values)
                channel.SetTarget(target);
        }

        /// <summary>将目标上所有可读通道的当前值设为基值。</summary>
        public void CaptureBaseValues()
        {
            if (Target is not TTarget target)
                return;

            foreach (IChannel channel in _channels.Values)
                channel.Capture(target);
        }

        /// <summary>推进动画时钟。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Update(float deltaTime = 1f / 60f) => Mixer.Update(deltaTime);

        /// <summary>求值并写回当前帧。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Evaluate()
        {
            Mixer.Evaluate();
            Apply();
        }

        /// <summary>写回受驱动的属性，退出驱动时还原一次基值。</summary>
        public void Apply()
        {
            if (Target is not TTarget target)
                return;

            foreach (IChannel channel in _channels.Values)
                channel.Apply(target);
        }

        /// <summary>推进动画时钟、求值并写回目标。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Step(float deltaTime = 1f / 60f)
        {
            Mixer.Update(deltaTime);
            Evaluate();
        }

        /// <summary>停止动画，默认保留末帧，可选择还原受驱动属性。</summary>
        public void Stop(bool restoreInitial = false)
        {
            Mixer.Stop();
            ReleaseChannels(restoreInitial);
        }

        private void ReleaseChannels(bool restore)
        {
            TTarget? target = restore ? Target : null;
            foreach (IChannel channel in _channels.Values)
                channel.Release(target);
        }

        private sealed class RegistryBinder(AnimationRuntime<TTarget> runtime) : IPropertyBindingVisitor
        {
            private bool _bound;

            public bool TryBind(IPropertyBinding binding)
            {
                _bound = false;
                binding.Accept(this);
                return _bound;
            }

            public void Visit<TOwner, TValue>(IValueReader<TOwner, TValue>? reader, IValueWriter<TOwner, TValue>? writer)
            {
                // 写入器的目标类型逆变，基类绑定可直接用于派生类实例。
                if (writer is IValueWriter<TTarget, TValue> typedWriter)
                {
                    // 自定义绑定可分别提供读写器，优先使用访问者收到的读取器。
                    runtime.BindChannel<TValue>(typedWriter, runtime.Mixer.GetOrCreateSlot<TValue>(typedWriter.PropertyId), reader: reader as IValueReader<TTarget, TValue>);
                    _bound = true;
                }
            }
        }

        private interface IChannel
        {
            void SetTarget(TTarget? target);
            void Capture(TTarget target);
            void Apply(TTarget target);
            void Release(TTarget? restoreTarget);
        }

        // 绑定时固定强类型槽引用，逐帧写回不查表、不装箱。
        private sealed class Channel<TValue>(IValueWriter<TTarget, TValue> writer, AnimationSlot<TValue> slot, IValueReader<TTarget, TValue>? reader) : IChannel
        {
            private bool _hasBaseValue;
            private bool _wasDriven;

            public void SetBaseValue(TValue value)
            {
                slot.BaseValue = value;
                slot.Current = value;
                slot.ResetInertia(seedHistory: true);
                _hasBaseValue = true;
            }

            public void SetTarget(TTarget? target)
            {
                slot.ClearDrive();
                if (target is not null && reader is not null)
                {
                    SetBaseValue(reader.Get(target));
                    return;
                }

                // 只写通道保留显式基值，但不能继承旧目标的当前值和衰减。
                slot.Current = slot.BaseValue;
                slot.ResetInertia(seedHistory: _hasBaseValue);
            }

            public void Capture(TTarget target)
            {
                if (reader is not null)
                    SetBaseValue(reader.Get(target));
            }

            public void Apply(TTarget target)
            {
                if (slot.ShouldApply)
                {
                    writer.Set(target, slot.Current);
                    _wasDriven = true;
                }
                else if (_wasDriven)
                {
                    Release(target);
                }
            }

            public void Release(TTarget? restoreTarget)
            {
                if (_wasDriven && _hasBaseValue && restoreTarget is not null)
                    writer.Set(restoreTarget, slot.BaseValue);
                _wasDriven = false;
            }
        }
    }
}
