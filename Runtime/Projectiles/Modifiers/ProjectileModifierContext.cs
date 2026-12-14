#nullable enable

using System;
using System.Runtime.CompilerServices;
using Terraria;

namespace Apotheosis.Runtime.Projectiles.Modifiers
{
    /// <summary>弹幕出生修饰管线的栈上上下文，持有主弹幕、策略、来源及分裂副弹索引缓冲。</summary>
    public ref struct ProjectileModifierContext
    {
        private readonly Span<int> _splitIndices;
        private int _splitCount;

        /// <summary>正在接受修饰的主弹幕。</summary>
        public Projectile PrimaryProjectile { get; }
        /// <summary>本次弹幕生效的分级接入策略。</summary>
        public ProjectileModifierPolicy Policy { get; }
        /// <summary>弹幕归属玩家（无有效玩家时为 null）。</summary>
        public Player? OwnerPlayer { get; }
        /// <summary>发射来源物品（非物品发射或未解析时为 null）。</summary>
        public Item? SourceItem { get; }
        /// <summary>已记录的分裂副弹幕在 <see cref="Main.projectile"/> 中的只读索引视图。</summary>
        public ReadOnlySpan<int> SplitIndices => _splitIndices[.._splitCount];
        /// <summary>已记录的分裂副弹幕数量。</summary>
        public int SplitCount => _splitCount;
        /// <summary>栈上分裂索引缓冲的剩余可写入容量。</summary>
        public int RemainingSplitCapacity { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => _splitIndices.Length - _splitCount; }

        /// <summary>构造弹幕出生修饰上下文。</summary>
        public ProjectileModifierContext(Projectile primaryProjectile, ProjectileModifierPolicy policy, Player? ownerPlayer = null, Item? sourceItem = null, Span<int> splitIndices = default)
        {
            PrimaryProjectile = primaryProjectile; Policy = policy; OwnerPlayer = ownerPlayer; SourceItem = sourceItem; _splitIndices = splitIndices; _splitCount = 0;
        }

        /// <summary>向栈上索引缓冲追加一枚分裂副弹幕索引，缓冲已满时安全返回 false。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryAddSplitIndex(int projectileIndex)
        {
            if ((uint)_splitCount >= (uint)_splitIndices.Length) return false;
            _splitIndices[_splitCount++] = projectileIndex;
            return true;
        }
    }
}
