#nullable enable

using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Apotheosis.Runtime.Rendering.Instances
{
    /// <summary>4 字节代际渲染实例句柄（低 16 位为 1-based 槽位索引，高 16 位为代际号，<c>0</c> 为无效）。</summary>
    [StructLayout(LayoutKind.Sequential, Size = 4)]
    public readonly struct RenderInstanceHandle : IEquatable<RenderInstanceHandle>
    {
        private readonly uint _raw;

        /// <summary>无效句柄常量。</summary>
        public static RenderInstanceHandle Invalid => default;

        internal RenderInstanceHandle(ushort index, ushort generation)
        {
            // 槽位索引或代际号任一为 0 时统一归零为 Invalid，避免构造半无效句柄
            _raw = index == 0 || generation == 0 ? 0u : ((uint)generation << 16) | index;
        }

        /// <summary>句柄是否非空（不校验实例是否仍存活）。</summary>
        public bool IsValid
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _raw != 0u;
        }

        internal ushort Index
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => (ushort)(_raw & 0xFFFFu);
        }

        internal ushort Generation
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => (ushort)(_raw >> 16);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Equals(RenderInstanceHandle other) => _raw == other._raw;

        public override bool Equals(object? obj) => obj is RenderInstanceHandle other && _raw == other._raw;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public override int GetHashCode() => (int)_raw;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool operator ==(RenderInstanceHandle left, RenderInstanceHandle right) => left._raw == right._raw;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool operator !=(RenderInstanceHandle left, RenderInstanceHandle right) => left._raw != right._raw;

        public override string ToString() => IsValid ? $"RenderInstanceHandle({Index}#{Generation})" : "RenderInstanceHandle(Invalid)";
    }
}
