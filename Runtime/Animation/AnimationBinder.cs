#nullable enable

using System;
using System.Collections.Generic;
using Apotheosis.Runtime.Animation.Blending;
using Apotheosis.Runtime.Foundation.Binding;

namespace Apotheosis.Runtime.Animation
{
    // 宿主统一推进混合器，各目标只负责写回和释放自己的通道。
    internal interface IAnimationBinderHost
    {
        object? TargetObject { get; }
        void Apply();
        void Release(bool restoreInitial);
    }

    /// <summary>将动画混合结果写回目标对象的已绑定属性。</summary>
    public sealed class AnimationBinder<TTarget> : IAnimationBinderHost where TTarget : class
    {
        private readonly OrderedDictionary<string, IChannel> _channels = new(StringComparer.Ordinal);
        private readonly RegistryBinder _registryBinder;

        /// <summary>负责播放和求值的动画混合器。</summary>
        public AnimationMixer Mixer { get; }

        /// <summary>当前写回目标。</summary>
        public TTarget? Target { get; private set; }

        /// <summary>绑定混合器槽位时使用的属性路径前缀。</summary>
        public string PropertyPrefix { get; }

        /// <summary>已绑定的属性通道数。</summary>
        public int ChannelCount => _channels.Count;

        /// <summary>为指定混合器创建单目标动画绑定器。</summary>
        public AnimationBinder(AnimationMixer mixer, TTarget? target = null, string? propertyPrefix = null)
        {
            ArgumentNullException.ThrowIfNull(mixer);
            Mixer = mixer;
            Target = target;
            PropertyPrefix = NormalizePropertyPrefix(propertyPrefix);
            _registryBinder = new RegistryBinder(this);
        }

        internal static string NormalizePropertyPrefix(string? propertyPrefix) => string.IsNullOrWhiteSpace(propertyPrefix) ? string.Empty : propertyPrefix.Trim().Trim('.');

        private string ResolveSlotId(string propertyId) => PropertyPrefix.Length == 0 ? propertyId : string.Concat(PropertyPrefix, ".", propertyId);

        /// <summary>绑定属性，能读取时从目标捕获基值。</summary>
        public void Bind<TValue>(IValueWriter<TTarget, TValue> writer)
        {
            ArgumentNullException.ThrowIfNull(writer);
            BindChannel<TValue>(writer, Mixer.GetOrCreateSlot<TValue>(ResolveSlotId(writer.PropertyId)));
        }

        /// <summary>以指定基值绑定属性。</summary>
        public void Bind<TValue>(IValueWriter<TTarget, TValue> writer, TValue baseValue)
        {
            ArgumentNullException.ThrowIfNull(writer);
            BindChannel<TValue>(writer, Mixer.GetOrCreateSlot<TValue>(ResolveSlotId(writer.PropertyId)), true, baseValue);
        }

        /// <summary>以指定累加器绑定属性，能读取时从目标捕获基值。</summary>
        public void Bind<TValue, TAccumulator>(IValueWriter<TTarget, TValue> writer) where TAccumulator : struct, IValueAccumulator<TValue>
        {
            ArgumentNullException.ThrowIfNull(writer);
            BindChannel<TValue>(writer, Mixer.GetOrCreateSlot<TValue, TAccumulator>(ResolveSlotId(writer.PropertyId)));
        }

        /// <summary>以指定累加器和基值绑定属性。</summary>
        public void Bind<TValue, TAccumulator>(IValueWriter<TTarget, TValue> writer, TValue baseValue) where TAccumulator : struct, IValueAccumulator<TValue>
        {
            ArgumentNullException.ThrowIfNull(writer);
            BindChannel<TValue>(writer, Mixer.GetOrCreateSlot<TValue, TAccumulator>(ResolveSlotId(writer.PropertyId)), true, baseValue);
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
            return PropertyBindingRegistry.TryGetBinding(typeof(TTarget), propertyId, out IPropertyBinding? binding) && _registryBinder.TryBind(binding);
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
                    if (seen.Add(binding.PropertyId) && _registryBinder.TryBind(binding))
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

            Release(restorePrevious);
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

        /// <summary>写回受驱动的属性，退出驱动时还原一次基值。</summary>
        public void Apply()
        {
            if (Target is not TTarget target)
                return;

            foreach (IChannel channel in _channels.Values)
                channel.Apply(target);
        }

        /// <summary>释放本目标的驱动通道，可还原受驱动属性的基值。</summary>
        public void Release(bool restoreInitial = false)
        {
            TTarget? target = restoreInitial ? Target : null;
            foreach (IChannel channel in _channels.Values)
                channel.Release(target);
        }

        object? IAnimationBinderHost.TargetObject => Target;

        void IAnimationBinderHost.Apply() => Apply();

        void IAnimationBinderHost.Release(bool restoreInitial) => Release(restoreInitial);

        private sealed class RegistryBinder(AnimationBinder<TTarget> binder) : IPropertyBindingVisitor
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
                    AnimationSlot<TValue> slot = binder.Mixer.GetOrCreateSlot<TValue>(binder.ResolveSlotId(typedWriter.PropertyId));
                    binder.BindChannel<TValue>(typedWriter, slot, reader: reader as IValueReader<TTarget, TValue>);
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
