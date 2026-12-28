#nullable enable

using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Apotheosis.Runtime.Rendering.Targets
{
    /// <summary>2 字节（16-bit）代际渲染目标句柄，直接嵌入 8 字节 <c>RenderCommand</c> 高 16 位。</summary>
    [StructLayout(LayoutKind.Sequential, Size = 2)]
    public readonly struct RenderTargetHandle : IEquatable<RenderTargetHandle>
    {
        // 位布局：[Generation(5b: 1..31) | Index(11b: 0=Invalid, 1..6=BuiltIn, 7..2047=Dynamic)]
        public const int IndexBits = 11;
        public const int IndexMask = 0x07FF;
        public const int MaxSlots = 2048;
        public const byte MaxGeneration = 31;

        /// <summary>无效渲染目标句柄。</summary>
        public static readonly RenderTargetHandle Invalid = default;

        public readonly ushort Raw;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private RenderTargetHandle(ushort raw) => Raw = raw;

        /// <summary>槽位索引（<c>0</c> 为无效，<c>1..6</c> 为内置主屏槽，<c>7..2047</c> 为动态槽）。</summary>
        public int Index
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => Raw & IndexMask;
        }

        /// <summary>代际编号（有效范围 <c>1..31</c>，<c>0</c> 为无效）。</summary>
        public byte Generation
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => (byte)(Raw >> IndexBits);
        }

        /// <summary>句柄编码是否有效（索引与代际均非零）。</summary>
        public bool IsValid
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => (Raw & IndexMask) != 0 && (Raw >> IndexBits) != 0;
        }

        /// <summary>从 16 位原始编码还原句柄。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static RenderTargetHandle FromRaw(ushort raw) => new(raw);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static RenderTargetHandle Create(int index, byte generation)
            => new((ushort)(((generation & 0x1F) << IndexBits) | (index & IndexMask)));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Equals(RenderTargetHandle other) => Raw == other.Raw;

        public override bool Equals(object? obj) => obj is RenderTargetHandle other && Raw == other.Raw;
        public override int GetHashCode() => Raw;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool operator ==(RenderTargetHandle left, RenderTargetHandle right) => left.Raw == right.Raw;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool operator !=(RenderTargetHandle left, RenderTargetHandle right) => left.Raw != right.Raw;

        public override string ToString() => IsValid ? $"#{Index}:g{Generation}" : "Invalid";
    }
}
