#nullable enable

using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Apotheosis.Runtime.Foundation;

namespace Apotheosis.Runtime.Projectiles.Modifiers
{
    /// <summary>2 字节强类型弹幕修饰槽位句柄（0 表示无效句柄）。</summary>
    [StructLayout(LayoutKind.Sequential, Size = 2)]
    public readonly struct ProjectileModifierHandle : IEquatable<ProjectileModifierHandle>
    {
        /// <summary>无效句柄常量。</summary>
        public static ProjectileModifierHandle Invalid => default;
        /// <summary>底层 16 位句柄值（0 表示无效）。</summary>
        public readonly ushort Value;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal ProjectileModifierHandle(ushort value) => Value = value;

        /// <summary>句柄是否有效。</summary>
        public bool IsValid { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => Value != RuntimeConstants.IndexNone; }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Equals(ProjectileModifierHandle other) => Value == other.Value;
        public override bool Equals(object? obj) => obj is ProjectileModifierHandle other && Value == other.Value;
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public override int GetHashCode() => Value;
        public override string ToString() => IsValid ? $"ProjectileModifierHandle({Value})" : "ProjectileModifierHandle(Invalid)";
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool operator ==(ProjectileModifierHandle left, ProjectileModifierHandle right) => left.Value == right.Value;
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool operator !=(ProjectileModifierHandle left, ProjectileModifierHandle right) => left.Value != right.Value;
    }
}
