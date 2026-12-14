#nullable enable

using System;
using System.Runtime.CompilerServices;
using Terraria;

namespace Apotheosis.Runtime.Projectiles.Modifiers
{
    /// <summary>内置基础数值弹幕修饰（伤害、平坦伤害、击退与缩放）。</summary>
    public readonly record struct ProjectileStatsModifier
    {
        /// <summary>缩放倍率下限。</summary>
        public const float MinScaleMultiplier = 0.1f;

        /// <summary>加法增伤区。</summary>
        public float DamageBonus { get; init; }
        /// <summary>平坦伤害加算。</summary>
        public int FlatDamage { get; init; }
        /// <summary>加法击退区。</summary>
        public float KnockbackBonus { get; init; }
        /// <summary>加法体型缩放区（仅修改 <see cref="Projectile.scale"/>，不触发 Resize）。</summary>
        public float ScaleBonus { get; init; }

        /// <summary>按确定加法规则将单条修饰合并至聚合值，自动忽略非有限浮点。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Combine(ref ProjectileStatsModifier combined, in ProjectileStatsModifier addition) => combined = new()
        {
            DamageBonus = FiniteOrZero(combined.DamageBonus) + FiniteOrZero(addition.DamageBonus), FlatDamage = combined.FlatDamage + addition.FlatDamage,
            KnockbackBonus = FiniteOrZero(combined.KnockbackBonus) + FiniteOrZero(addition.KnockbackBonus), ScaleBonus = FiniteOrZero(combined.ScaleBonus) + FiniteOrZero(addition.ScaleBonus),
        };

        /// <summary>按当前修饰计算最终弹幕伤害，保留非正伤害原义并钳制正伤区间。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int ComputeDamage(int baseDamage)
        {
            if (baseDamage <= 0) return baseDamage;
            float damage = baseDamage * MathF.Max(0f, 1f + FiniteOrZero(DamageBonus)) + FlatDamage;
            if (!float.IsFinite(damage) || damage <= 1f) return 1;
            if (damage >= int.MaxValue) return int.MaxValue;
            return Math.Max(1, (int)MathF.Round(damage));
        }

        /// <summary>计算击退倍率（下限 0）。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float ComputeKnockbackMultiplier() => MathF.Max(0f, 1f + FiniteOrZero(KnockbackBonus));
        /// <summary>计算体型缩放倍率（下限 <see cref="MinScaleMultiplier"/>）。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float ComputeScaleMultiplier() => MathF.Max(MinScaleMultiplier, 1f + FiniteOrZero(ScaleBonus));

        /// <summary>将基础数值修饰应用到目标弹幕（缩放仅改 <see cref="Projectile.scale"/>）。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Apply(Projectile projectile, in ProjectileStatsModifier data)
        {
            if (data.DamageBonus != 0f || data.FlatDamage != 0)
            {
                projectile.damage = data.ComputeDamage(projectile.damage);
                if (projectile.originalDamage > 0) projectile.originalDamage = data.ComputeDamage(projectile.originalDamage);
            }
            if (data.KnockbackBonus != 0f) projectile.knockBack = MathF.Max(0f, projectile.knockBack * data.ComputeKnockbackMultiplier());
            if (data.ScaleBonus != 0f) projectile.scale *= data.ComputeScaleMultiplier();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float FiniteOrZero(float value) => float.IsFinite(value) ? value : 0f;
    }

    /// <summary>内置基础数值弹幕修饰通道。</summary>
    public sealed class ProjectileStatsModifierKind : ProjectileModifierKind<ProjectileStatsModifier>
    {
        /// <summary>内置基础数值阶段排序权重。</summary>
        public const int BuiltInOrder = -300;
        public override int Order => BuiltInOrder;
        public override bool SupportsNumericOnly => true;
        protected override void Accumulate(ref ProjectileStatsModifier combined, in ProjectileStatsModifier addition) => ProjectileStatsModifier.Combine(ref combined, in addition);
        protected override void ApplyToProjectile(Projectile projectile, in ProjectileStatsModifier data, in ProjectileModifierContext context) => ProjectileStatsModifier.Apply(projectile, in data);
    }
}
