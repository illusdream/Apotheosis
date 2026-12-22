#nullable enable

using System;
using System.Runtime.CompilerServices;

namespace Apotheosis.Runtime.Rendering.Shaders
{
    /// <summary>着色器与材质通用的参数类型枚举。</summary>
    public enum ShaderParamKind : byte
    {
        /// <summary>未指定或无效的参数类型。</summary>
        None = 0,
        /// <summary>布尔标量参数。</summary>
        Bool,
        /// <summary>整数标量参数。</summary>
        Int,
        /// <summary>单精度浮点标量参数。</summary>
        Float,
        /// <summary>单精度浮点数组参数。</summary>
        FloatArray,
        /// <summary>二维向量参数。</summary>
        Vector2,
        /// <summary>二维向量数组参数。</summary>
        Vector2Array,
        /// <summary>三维向量参数。</summary>
        Vector3,
        /// <summary>三维向量数组参数。</summary>
        Vector3Array,
        /// <summary>四维向量或颜色参数。</summary>
        Vector4,
        /// <summary>四维向量数组参数。</summary>
        Vector4Array,
        /// <summary>4x4 矩阵参数。</summary>
        Matrix,
        /// <summary>4x4 矩阵数组参数。</summary>
        MatrixArray,
        /// <summary>贴图采样参数。</summary>
        Texture,
    }

    /// <summary>着色器自定义参数的只读元数据描述。</summary>
    public readonly struct ShaderParamInfo : IEquatable<ShaderParamInfo>
    {
        /// <summary>参数在着色器参数表中的槽位索引。</summary>
        public int Slot { get; }

        /// <summary>参数在 HLSL 中的原始名称。</summary>
        public string Name { get; }

        /// <summary>参数数据类型。</summary>
        public ShaderParamKind Kind { get; }

        /// <summary>创建一条着色器参数元数据记录。</summary>
        public ShaderParamInfo(int slot, string name, ShaderParamKind kind)
        {
            Slot = slot;
            Name = name ?? string.Empty;
            Kind = kind;
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Equals(ShaderParamInfo other)
            => Slot == other.Slot && Kind == other.Kind && string.Equals(Name, other.Name, StringComparison.Ordinal);

        /// <inheritdoc />
        public override bool Equals(object? obj) => obj is ShaderParamInfo other && Equals(other);

        /// <inheritdoc />
        public override int GetHashCode()
            => HashCode.Combine(Slot, Kind, Name is not null ? StringComparer.Ordinal.GetHashCode(Name) : 0);

        /// <inheritdoc />
        public override string ToString() => $"[{Slot}] {Name} ({Kind})";

        /// <summary>判断两条着色器参数元数据是否相等。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool operator ==(ShaderParamInfo left, ShaderParamInfo right) => left.Equals(right);

        /// <summary>判断两条着色器参数元数据是否不相等。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool operator !=(ShaderParamInfo left, ShaderParamInfo right) => !left.Equals(right);
    }
}
