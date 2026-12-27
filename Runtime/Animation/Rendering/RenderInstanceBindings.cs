#nullable enable

using System;
using System.Collections.Generic;
using Apotheosis.Runtime.Foundation;
using Apotheosis.Runtime.Foundation.Binding;
using Apotheosis.Runtime.Rendering;
using Apotheosis.Runtime.Rendering.Instances;

namespace Apotheosis.Runtime.Animation.Rendering
{
    /// <summary>包装 <see cref="RenderInstanceHandle"/> 的代际安全动画绑定目标代理。</summary>
    public sealed class RenderInstanceBindingTarget<TInstance> where TInstance : RenderInstance
    {
        /// <summary>当前绑定的渲染实例代际句柄。</summary>
        public RenderInstanceHandle Handle { get; set; }

        /// <summary>创建渲染实例句柄代理目标。</summary>
        public RenderInstanceBindingTarget(RenderInstanceHandle handle = default)
        {
            Handle = handle;
        }
    }

    /// <summary>向 <see cref="AnimationBinder{TTarget}"/> 批量绑定持久化渲染实例注册属性的扩展。</summary>
    public static class RenderInstanceBindingExtensions
    {
        /// <summary>将 <typeparamref name="TInstance"/> 及其基类在绑定注册表中的所有可写属性以代际安全方式绑定到目标。</summary>
        public static int BindAllRenderInstanceProperties<TInstance>(this AnimationBinder<RenderInstanceBindingTarget<TInstance>> binder) where TInstance : RenderInstance
        {
            ArgumentNullException.ThrowIfNull(binder);
            ApotheosisBootstrap.EnsureCoreRegistriesInitialized();

            HashSet<string> seen = new(StringComparer.Ordinal);
            HandleRegistryBinder<TInstance> visitor = new(binder);
            int count = 0;

            for (Type? current = typeof(TInstance); current is not null && typeof(RenderInstance).IsAssignableFrom(current); current = current.BaseType)
            {
                if (!PropertyBindingRegistry.TryGetBindings(current, out var bindings))
                    continue;

                for (int i = 0; i < bindings.Count; i++)
                {
                    IPropertyBinding binding = bindings[i];
                    // 派生类的只读属性也会遮蔽基类的同名写入器。
                    if (seen.Add(binding.PropertyId) && visitor.TryBind(binding))
                        count++;
                }
            }

            return count;
        }

        private sealed class HandleRegistryBinder<TInstance>(AnimationBinder<RenderInstanceBindingTarget<TInstance>> binder) : IPropertyBindingVisitor where TInstance : RenderInstance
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
                // 读写接口的目标类型均逆变，基类（如 RenderInstance.Visible）的绑定可直接用于派生实例。
                if (writer is not IValueWriter<TInstance, TValue> typedWriter)
                    return;

                IValueWriter<RenderInstanceBindingTarget<TInstance>, TValue> adapter = reader is IValueReader<TInstance, TValue> typedReader
                    ? new HandleReadWriteBinding<TInstance, TValue>(typedReader, typedWriter)
                    : new HandleWriteOnlyBinding<TInstance, TValue>(typedWriter);
                binder.Bind(adapter);
                _bound = true;
            }
        }

        private sealed class HandleReadWriteBinding<TInstance, TValue>(IValueReader<TInstance, TValue> reader, IValueWriter<TInstance, TValue> writer)
            : IValueReader<RenderInstanceBindingTarget<TInstance>, TValue>, IValueWriter<RenderInstanceBindingTarget<TInstance>, TValue>
            where TInstance : RenderInstance
        {
            public string PropertyId => writer.PropertyId;
            public Type TargetType => typeof(RenderInstanceBindingTarget<TInstance>);
            public Type ValueType => typeof(TValue);

            public TValue Get(RenderInstanceBindingTarget<TInstance> target)
                => RenderManager.Instances.TryGet(target.Handle, out TInstance? instance) ? reader.Get(instance) : default!;

            public void Set(RenderInstanceBindingTarget<TInstance> target, TValue value)
            {
                if (RenderManager.Instances.TryGet(target.Handle, out TInstance? instance))
                    writer.Set(instance, value);
            }

            public void Accept(IPropertyBindingVisitor visitor) => visitor.Visit<RenderInstanceBindingTarget<TInstance>, TValue>(this, this);
        }

        private sealed class HandleWriteOnlyBinding<TInstance, TValue>(IValueWriter<TInstance, TValue> writer)
            : IValueWriter<RenderInstanceBindingTarget<TInstance>, TValue>
            where TInstance : RenderInstance
        {
            public string PropertyId => writer.PropertyId;
            public Type TargetType => typeof(RenderInstanceBindingTarget<TInstance>);
            public Type ValueType => typeof(TValue);

            public void Set(RenderInstanceBindingTarget<TInstance> target, TValue value)
            {
                if (RenderManager.Instances.TryGet(target.Handle, out TInstance? instance))
                    writer.Set(instance, value);
            }

            public void Accept(IPropertyBindingVisitor visitor) => visitor.Visit<RenderInstanceBindingTarget<TInstance>, TValue>(null, this);
        }
    }
}
