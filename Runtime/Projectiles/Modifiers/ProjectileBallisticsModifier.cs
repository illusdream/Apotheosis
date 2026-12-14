#nullable enable

using System;
using System.Runtime.CompilerServices;
using Terraria;

namespace Apotheosis.Runtime.Projectiles.Modifiers
{
    /// <summary>内置弹道物理修饰（飞行速度、额外穿透与强制穿墙）。</summary>
    public readonly record struct ProjectileBallisticsModifier
    {
        /// <summary>加法增速区。</summary>
        public float SpeedBonus { get; init; }
        /// <summary>额外穿透次数累加。</summary>
        public int ExtraPenetrate { get; init; }
        /// <summary>是否强制穿墙。</summary>
        public bool IgnoreTiles { get; init; }

        /// <summary>按确定规则将单条弹道修饰合并至聚合值，自动忽略非有限浮点。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Combine(ref ProjectileBallisticsModifier combined, in ProjectileBallisticsModifier addition) => combined = new()
        {
            SpeedBonus = FiniteOrZero(combined.SpeedBonus) + FiniteOrZero(addition.SpeedBonus), ExtraPenetrate = combined.ExtraPenetrate + addition.ExtraPenetrate,
            IgnoreTiles = combined.IgnoreTiles || addition.IgnoreTiles,
        };

        /// <summary>计算速度倍率（下限 0）。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float ComputeSpeedMultiplier() => MathF.Max(0f, 1f + FiniteOrZero(SpeedBonus));

        /// <summary>计算最终穿透次数，严格保留无限穿透（-1）与非正值原义。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int ComputePenetrate(int basePenetrate)
        {
            if (basePenetrate <= 0) return basePenetrate;
            // 防止大正值累加回绕为负数而误触发无限穿透(-1)。
            int clampedAdd = Math.Min(ExtraPenetrate, int.MaxValue - basePenetrate);
            return Math.Max(1, basePenetrate + clampedAdd);
        }

        /// <summary>将弹道物理修饰应用到目标弹幕。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Apply(Projectile projectile, in ProjectileBallisticsModifier data)
        {
            if (data.SpeedBonus != 0f) projectile.velocity *= data.ComputeSpeedMultiplier();
            if (data.ExtraPenetrate != 0)
            {
                projectile.penetrate = data.ComputePenetrate(projectile.penetrate);
                // 单穿升多穿时同步抬高 maxPenetrate，避免 Damage_PVE_Inner 误判单穿绕过 NPC 无敌帧。
                if (data.ExtraPenetrate > 0 && projectile.penetrate >= 0 && projectile.maxPenetrate >= 0 && projectile.maxPenetrate < projectile.penetrate)
                    projectile.maxPenetrate = projectile.penetrate;
            }
            if (data.IgnoreTiles) projectile.tileCollide = false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float FiniteOrZero(float value) => float.IsFinite(value) ? value : 0f;
    }

    /// <summary>内置弹道物理修饰通道。</summary>
    public sealed class ProjectileBallisticsModifierKind : ProjectileModifierKind<ProjectileBallisticsModifier>
    {
        /// <summary>内置弹道物理阶段排序权重。</summary>
        public const int BuiltInOrder = -200;
        public override int Order => BuiltInOrder;
        public override bool SupportsNumericOnly => false;
        protected override void Accumulate(ref ProjectileBallisticsModifier combined, in ProjectileBallisticsModifier addition) => ProjectileBallisticsModifier.Combine(ref combined, in addition);
        protected override void ApplyToProjectile(Projectile projectile, in ProjectileBallisticsModifier data, in ProjectileModifierContext context)
            => ProjectileBallisticsModifier.Apply(projectile, in data);
    }
}
