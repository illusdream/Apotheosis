#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Foundation.Binding;
using Apotheosis.Runtime.Rendering;
using Apotheosis.Runtime.Rendering.Materials;
using Apotheosis.Runtime.Rendering.Shaders;
using Microsoft.Xna.Framework;

namespace Apotheosis.Runtime.Animation.Materials
{
    /// <summary>按参数槽位读写受管材质的单精度浮点参数。</summary>
    public sealed class MaterialFloatBinding : IValueReader<ManagedMaterial, float>, IValueWriter<ManagedMaterial, float>
    {
        public int Slot { get; }
        public string PropertyId { get; }
        public float DefaultValue { get; }
        public Type TargetType => typeof(ManagedMaterial);
        public Type ValueType => typeof(float);

        public MaterialFloatBinding(int slot, string propertyId, float defaultValue = 0f)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(slot);
            ArgumentException.ThrowIfNullOrWhiteSpace(propertyId);
            Slot = slot;
            PropertyId = propertyId;
            DefaultValue = defaultValue;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float Get(ManagedMaterial target)
        {
            // 已回收回对象池的材质直接回退默认值，避免读到复用残留。
            if (!target.Handle.IsValid)
                return DefaultValue;
            return target.TryGetFloat(Slot, out float value) ? value : DefaultValue;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Set(ManagedMaterial target, float value)
        {
            if (!target.Handle.IsValid)
                return;
            target.SetFloat(Slot, value);
        }

        public void Accept(IPropertyBindingVisitor visitor)
        {
            ArgumentNullException.ThrowIfNull(visitor);
            visitor.Visit<ManagedMaterial, float>(this, this);
        }
    }

    /// <summary>按参数槽位读写受管材质的二维向量参数。</summary>
    public sealed class MaterialVector2Binding : IValueReader<ManagedMaterial, Vector2>, IValueWriter<ManagedMaterial, Vector2>
    {
        public int Slot { get; }
        public string PropertyId { get; }
        public Vector2 DefaultValue { get; }
        public Type TargetType => typeof(ManagedMaterial);
        public Type ValueType => typeof(Vector2);

        public MaterialVector2Binding(int slot, string propertyId, Vector2 defaultValue = default)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(slot);
            ArgumentException.ThrowIfNullOrWhiteSpace(propertyId);
            Slot = slot;
            PropertyId = propertyId;
            DefaultValue = defaultValue;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector2 Get(ManagedMaterial target)
        {
            if (!target.Handle.IsValid)
                return DefaultValue;
            return target.TryGetVector2(Slot, out Vector2 value) ? value : DefaultValue;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Set(ManagedMaterial target, Vector2 value)
        {
            if (!target.Handle.IsValid)
                return;
            target.SetVector2(Slot, value);
        }

        public void Accept(IPropertyBindingVisitor visitor)
        {
            ArgumentNullException.ThrowIfNull(visitor);
            visitor.Visit<ManagedMaterial, Vector2>(this, this);
        }
    }

    /// <summary>按参数槽位读写受管材质的三维向量参数。</summary>
    public sealed class MaterialVector3Binding : IValueReader<ManagedMaterial, Vector3>, IValueWriter<ManagedMaterial, Vector3>
    {
        public int Slot { get; }
        public string PropertyId { get; }
        public Vector3 DefaultValue { get; }
        public Type TargetType => typeof(ManagedMaterial);
        public Type ValueType => typeof(Vector3);

        public MaterialVector3Binding(int slot, string propertyId, Vector3 defaultValue = default)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(slot);
            ArgumentException.ThrowIfNullOrWhiteSpace(propertyId);
            Slot = slot;
            PropertyId = propertyId;
            DefaultValue = defaultValue;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector3 Get(ManagedMaterial target)
        {
            if (!target.Handle.IsValid)
                return DefaultValue;
            return target.TryGetVector3(Slot, out Vector3 value) ? value : DefaultValue;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Set(ManagedMaterial target, Vector3 value)
        {
            if (!target.Handle.IsValid)
                return;
            target.SetVector3(Slot, value);
        }

        public void Accept(IPropertyBindingVisitor visitor)
        {
            ArgumentNullException.ThrowIfNull(visitor);
            visitor.Visit<ManagedMaterial, Vector3>(this, this);
        }
    }

    /// <summary>按参数槽位读写受管材质的四维向量参数。</summary>
    public sealed class MaterialVector4Binding : IValueReader<ManagedMaterial, Vector4>, IValueWriter<ManagedMaterial, Vector4>
    {
        public int Slot { get; }
        public string PropertyId { get; }
        public Vector4 DefaultValue { get; }
        public Type TargetType => typeof(ManagedMaterial);
        public Type ValueType => typeof(Vector4);

        public MaterialVector4Binding(int slot, string propertyId, Vector4 defaultValue = default)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(slot);
            ArgumentException.ThrowIfNullOrWhiteSpace(propertyId);
            Slot = slot;
            PropertyId = propertyId;
            DefaultValue = defaultValue;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector4 Get(ManagedMaterial target)
        {
            if (!target.Handle.IsValid)
                return DefaultValue;
            return target.TryGetVector4(Slot, out Vector4 value) ? value : DefaultValue;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Set(ManagedMaterial target, Vector4 value)
        {
            if (!target.Handle.IsValid)
                return;
            target.SetVector4(Slot, value);
        }

        public void Accept(IPropertyBindingVisitor visitor)
        {
            ArgumentNullException.ThrowIfNull(visitor);
            visitor.Visit<ManagedMaterial, Vector4>(this, this);
        }
    }

    /// <summary>按参数槽位读写受管材质的整数参数。</summary>
    public sealed class MaterialIntBinding : IValueReader<ManagedMaterial, int>, IValueWriter<ManagedMaterial, int>
    {
        public int Slot { get; }
        public string PropertyId { get; }
        public int DefaultValue { get; }
        public Type TargetType => typeof(ManagedMaterial);
        public Type ValueType => typeof(int);

        public MaterialIntBinding(int slot, string propertyId, int defaultValue = 0)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(slot);
            ArgumentException.ThrowIfNullOrWhiteSpace(propertyId);
            Slot = slot;
            PropertyId = propertyId;
            DefaultValue = defaultValue;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int Get(ManagedMaterial target)
        {
            if (!target.Handle.IsValid)
                return DefaultValue;
            return target.TryGetInt(Slot, out int value) ? value : DefaultValue;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Set(ManagedMaterial target, int value)
        {
            if (!target.Handle.IsValid)
                return;
            target.SetInt(Slot, value);
        }

        public void Accept(IPropertyBindingVisitor visitor)
        {
            ArgumentNullException.ThrowIfNull(visitor);
            visitor.Visit<ManagedMaterial, int>(this, this);
        }
    }

    /// <summary>按参数槽位读写受管材质的布尔参数。</summary>
    public sealed class MaterialBoolBinding : IValueReader<ManagedMaterial, bool>, IValueWriter<ManagedMaterial, bool>
    {
        public int Slot { get; }
        public string PropertyId { get; }
        public bool DefaultValue { get; }
        public Type TargetType => typeof(ManagedMaterial);
        public Type ValueType => typeof(bool);

        public MaterialBoolBinding(int slot, string propertyId, bool defaultValue = false)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(slot);
            ArgumentException.ThrowIfNullOrWhiteSpace(propertyId);
            Slot = slot;
            PropertyId = propertyId;
            DefaultValue = defaultValue;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Get(ManagedMaterial target)
        {
            if (!target.Handle.IsValid)
                return DefaultValue;
            return target.TryGetBool(Slot, out bool value) ? value : DefaultValue;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Set(ManagedMaterial target, bool value)
        {
            if (!target.Handle.IsValid)
                return;
            target.SetBool(Slot, value);
        }

        public void Accept(IPropertyBindingVisitor visitor)
        {
            ArgumentNullException.ThrowIfNull(visitor);
            visitor.Visit<ManagedMaterial, bool>(this, this);
        }
    }

    /// <summary>构造受管材质的动态动画属性绑定。</summary>
    /// <remarks><see cref="ManagedMaterial"/> 为对象池托管对象，释放材质前应先将动画绑定器 <c>SetTarget(null)</c> 或解绑时间轴槽位。</remarks>
    public static class MaterialBindings
    {
        /// <summary>创建单精度浮点材质参数绑定。</summary>
        public static MaterialFloatBinding Float(int slot, string propertyId, float defaultValue = 0f) => new(slot, propertyId, defaultValue);

        /// <summary>创建二维向量材质参数绑定。</summary>
        public static MaterialVector2Binding Vector2(int slot, string propertyId, Vector2 defaultValue = default) => new(slot, propertyId, defaultValue);

        /// <summary>创建三维向量材质参数绑定。</summary>
        public static MaterialVector3Binding Vector3(int slot, string propertyId, Vector3 defaultValue = default) => new(slot, propertyId, defaultValue);

        /// <summary>创建四维向量材质参数绑定。</summary>
        public static MaterialVector4Binding Vector4(int slot, string propertyId, Vector4 defaultValue = default) => new(slot, propertyId, defaultValue);

        /// <summary>创建整数材质参数绑定。</summary>
        public static MaterialIntBinding Int(int slot, string propertyId, int defaultValue = 0) => new(slot, propertyId, defaultValue);

        /// <summary>创建布尔材质参数绑定。</summary>
        public static MaterialBoolBinding Bool(int slot, string propertyId, bool defaultValue = false) => new(slot, propertyId, defaultValue);

        /// <summary>按着色器参数类型尝试创建对应的材质参数绑定。</summary>
        public static bool TryCreate(int slot, string propertyId, ShaderParamKind kind, [NotNullWhen(true)] out IPropertyBinding? binding)
        {
            // Vector4 默认映射到 MaterialVector4Binding，保留 HDR > 1.0 通道表达能力。
            switch (kind)
            {
                case ShaderParamKind.Float:
                    binding = new MaterialFloatBinding(slot, propertyId);
                    return true;
                case ShaderParamKind.Vector2:
                    binding = new MaterialVector2Binding(slot, propertyId);
                    return true;
                case ShaderParamKind.Vector3:
                    binding = new MaterialVector3Binding(slot, propertyId);
                    return true;
                case ShaderParamKind.Vector4:
                    binding = new MaterialVector4Binding(slot, propertyId);
                    return true;
                case ShaderParamKind.Int:
                    binding = new MaterialIntBinding(slot, propertyId);
                    return true;
                case ShaderParamKind.Bool:
                    binding = new MaterialBoolBinding(slot, propertyId);
                    return true;
                default:
                    binding = null;
                    return false;
            }
        }

        /// <summary>按着色器参数元数据批量创建全部可动画参数的绑定集合。</summary>
        public static IReadOnlyList<IPropertyBinding> CreateForShader(ReadOnlySpan<ShaderParamInfo> parameters)
        {
            if (parameters.IsEmpty)
                return Array.Empty<IPropertyBinding>();

            // 两遍扫描按精确长度分配结果数组，避免中间 List 扩容并跳过不可动画参数。
            int count = 0;
            for (int i = 0; i < parameters.Length; i++)
            {
                if (IsAnimatableKind(parameters[i].Kind))
                    count++;
            }

            if (count == 0)
                return Array.Empty<IPropertyBinding>();

            IPropertyBinding[] bindings = new IPropertyBinding[count];
            int writeIndex = 0;
            for (int i = 0; i < parameters.Length; i++)
            {
                ref readonly ShaderParamInfo info = ref parameters[i];
                if (TryCreate(info.Slot, info.Name, info.Kind, out IPropertyBinding? binding))
                    bindings[writeIndex++] = binding;
            }

            return bindings;
        }

        /// <summary>按着色器句柄批量创建全部可动画参数的绑定集合。</summary>
        public static IReadOnlyList<IPropertyBinding> CreateForShader(ShaderHandle shader)
            => RenderManager.Shaders.TryGetParameters(shader, out ReadOnlySpan<ShaderParamInfo> parameters) ? CreateForShader(parameters) : Array.Empty<IPropertyBinding>();

        /// <summary>按受管材质关联的着色器批量创建全部可动画参数的绑定集合。</summary>
        public static IReadOnlyList<IPropertyBinding> CreateForMaterial(ManagedMaterial material)
        {
            ArgumentNullException.ThrowIfNull(material);
            return CreateForShader(material.Shader);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool IsAnimatableKind(ShaderParamKind kind)
            => kind is ShaderParamKind.Float or ShaderParamKind.Vector2 or ShaderParamKind.Vector3 or ShaderParamKind.Vector4 or ShaderParamKind.Int or ShaderParamKind.Bool;
    }

    /// <summary>为受管材质绑定着色器动画通道。</summary>
    public static class MaterialBindingExtensions
    {
        /// <summary>绑定材质当前着色器的全部可动画参数通道，返回成功绑定数。</summary>
        public static int BindMaterial(this AnimationBinder<ManagedMaterial> binder, ManagedMaterial material)
        {
            ArgumentNullException.ThrowIfNull(binder);
            ArgumentNullException.ThrowIfNull(material);
            return binder.BindShader(material.Shader);
        }

        /// <summary>绑定指定着色器句柄的全部可动画参数通道，返回成功绑定数。</summary>
        public static int BindShader(this AnimationBinder<ManagedMaterial> binder, ShaderHandle shader)
        {
            ArgumentNullException.ThrowIfNull(binder);
            return RenderManager.Shaders.TryGetParameters(shader, out ReadOnlySpan<ShaderParamInfo> parameters) ? binder.BindShader(parameters) : 0;
        }

        /// <summary>按着色器参数元数据批量绑定全部可动画参数通道，返回成功绑定数。</summary>
        public static int BindShader(this AnimationBinder<ManagedMaterial> binder, ReadOnlySpan<ShaderParamInfo> parameters)
        {
            ArgumentNullException.ThrowIfNull(binder);
            int count = 0;
            for (int i = 0; i < parameters.Length; i++)
            {
                ref readonly ShaderParamInfo info = ref parameters[i];
                if (binder.BindParam(info.Slot, info.Name, info.Kind))
                    count++;
            }
            return count;
        }

        /// <summary>按参数类型绑定单个着色器参数通道，不可动画类型返回 <see langword="false"/>。</summary>
        public static bool BindParam(this AnimationBinder<ManagedMaterial> binder, int slot, string propertyId, ShaderParamKind kind)
        {
            ArgumentNullException.ThrowIfNull(binder);
            // 直接构造强类型绑定并绑定到混合器槽位，局部路径前缀由 AnimationBinder 统一处理。
            switch (kind)
            {
                case ShaderParamKind.Float:
                    binder.Bind(new MaterialFloatBinding(slot, propertyId));
                    return true;
                case ShaderParamKind.Vector2:
                    binder.Bind(new MaterialVector2Binding(slot, propertyId));
                    return true;
                case ShaderParamKind.Vector3:
                    binder.Bind(new MaterialVector3Binding(slot, propertyId));
                    return true;
                case ShaderParamKind.Vector4:
                    binder.Bind(new MaterialVector4Binding(slot, propertyId));
                    return true;
                case ShaderParamKind.Int:
                    binder.Bind(new MaterialIntBinding(slot, propertyId));
                    return true;
                case ShaderParamKind.Bool:
                    binder.Bind(new MaterialBoolBinding(slot, propertyId));
                    return true;
                default:
                    return false;
            }
        }
    }
}
