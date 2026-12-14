#nullable enable

using System;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using Terraria;

namespace Apotheosis.Runtime.Projectiles.Modifiers
{
    /// <summary>内置弹幕分裂修饰（额外分裂数、扇形步进角、随机散布与分裂伤害系数）。</summary>
    public readonly record struct ProjectileSplitModifier
    {
        /// <summary>未指定步进角时的默认分裂扇形步进角（8 度）。</summary>
        public const float DefaultSpreadStepRadians = 8f * (MathF.PI / 180f);
        /// <summary>单次发射允许聚合的额外分裂上限。</summary>
        public const int MaxExtraSplitCount = 32;
        /// <summary>默认无效果分裂修饰（分裂伤害倍率为 1）。</summary>
        public static readonly ProjectileSplitModifier Default = new();

        /// <summary>构造默认无效果分裂修饰。</summary>
        public ProjectileSplitModifier() { }

        /// <summary>额外分裂数量累加。</summary>
        public int ExtraSplitCount { get; init; }
        /// <summary>相邻两发分裂弹幕的扇形步进角（弧度，0 表示使用默认步进角）。</summary>
        public float SpreadStepRadians { get; init; }
        /// <summary>随机散布抖动半角（弧度，聚合取最大有效正值）。</summary>
        public float RandomSpreadRadians { get; init; }
        /// <summary>分裂伤害系数（连乘，仅在实际分裂时生效；非正或非有限值视作 1）。</summary>
        public float SplitDamageMultiplier { get; init; } = 1f;

        /// <summary>按确定规则合并单条分裂修饰：分裂数钳制累加、角度取最大正值、倍率安全连乘。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Combine(ref ProjectileSplitModifier combined, in ProjectileSplitModifier addition)
        {
            int totalSplit = Math.Min(MaxExtraSplitCount, Math.Clamp(combined.ExtraSplitCount, 0, MaxExtraSplitCount) + Math.Clamp(addition.ExtraSplitCount, 0, MaxExtraSplitCount));
            float step = MathF.Max(PositiveFiniteOrZero(combined.SpreadStepRadians), PositiveFiniteOrZero(addition.SpreadStepRadians));
            float random = MathF.Max(PositiveFiniteOrZero(combined.RandomSpreadRadians), PositiveFiniteOrZero(addition.RandomSpreadRadians));
            float mult = SanitizeMultiplier(combined.SplitDamageMultiplier) * SanitizeMultiplier(addition.SplitDamageMultiplier);
            combined = new() { ExtraSplitCount = totalSplit, SpreadStepRadians = step, RandomSpreadRadians = random, SplitDamageMultiplier = float.IsFinite(mult) && mult > 0f ? mult : 1f };
        }

        /// <summary>计算本次分裂总弹幕数对应的实际相邻步进角（弧度），满圆时按总数均分 2π 防重合。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float ComputeSplitStepRadians(int totalProjectiles)
        {
            if (totalProjectiles <= 1) return 0f;
            float step = PositiveFiniteOrZero(SpreadStepRadians);
            if (step <= 0f) step = DefaultSpreadStepRadians;
            return step * totalProjectiles >= MathHelper.TwoPi ? MathHelper.TwoPi / totalProjectiles : step;
        }

        /// <summary>计算指定槽位在对称扇形排布中的偏转角（弧度）。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float ComputeSplitAngleOffset(int slotIndex, int totalProjectiles, float stepRadians)
            => totalProjectiles <= 1 ? 0f : (slotIndex - (totalProjectiles - 1) * 0.5f) * stepRadians;

        /// <summary>仅在实际发生分裂时对正伤害施加分裂系数，非正或非有限系数视作 1。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int ApplySplitDamage(int damage)
        {
            if (ExtraSplitCount <= 0 || damage <= 0) return damage;
            float mult = SanitizeMultiplier(SplitDamageMultiplier);
            if (mult == 1f) return damage;
            float scaled = damage * mult;
            if (!float.IsFinite(scaled) || scaled <= 1f) return 1;
            if (scaled >= int.MaxValue) return int.MaxValue;
            return Math.Max(1, (int)MathF.Round(scaled));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static float PositiveFiniteOrZero(float value) => float.IsFinite(value) && value > 0f ? value : 0f;
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float SanitizeMultiplier(float value) => float.IsFinite(value) && value > 0f ? value : 1f;
    }

    /// <summary>内置弹幕分裂修饰通道，负责主弹居中偏转、派生副弹生成与属性同步。</summary>
    public sealed class ProjectileSplitModifierKind : ProjectileModifierKind<ProjectileSplitModifier>
    {
        /// <summary>内置弹幕分裂阶段排序权重。</summary>
        public const int BuiltInOrder = -100;
        public override int Order => BuiltInOrder;
        public override bool SupportsNumericOnly => false;
        protected override ProjectileSplitModifier DefaultData => ProjectileSplitModifier.Default;
        protected override void Accumulate(ref ProjectileSplitModifier combined, in ProjectileSplitModifier addition) => ProjectileSplitModifier.Combine(ref combined, in addition);

        protected override void ApplyOnSpawn(in ProjectileSplitModifier data, ref ProjectileModifierContext context)
        {
            int extraCount = Math.Min(Math.Clamp(data.ExtraSplitCount, 0, ProjectileSplitModifier.MaxExtraSplitCount), context.RemainingSplitCapacity);
            if (extraCount <= 0) return;

            Projectile primary = context.PrimaryProjectile;
            primary.damage = data.ApplySplitDamage(primary.damage);
            if (primary.originalDamage > 0) primary.originalDamage = data.ApplySplitDamage(primary.originalDamage);
            int total = extraCount + 1, primarySlot = total / 2;
            float step = data.ComputeSplitStepRadians(total), jitter = ProjectileSplitModifier.PositiveFiniteOrZero(data.RandomSpreadRadians);
            Vector2 baseVelocity = primary.velocity, spawnCenter = primary.Center;
            // tML 1.4.5 Projectile.NewProjectile 将传入坐标减去半宽高作为 position，故传 primary.Center 对齐出生中心。
            float ai0 = primary.ai is { Length: > 0 } ? primary.ai[0] : 0f;
            float ai1 = primary.ai is { Length: > 1 } ? primary.ai[1] : 0f;
            float ai2 = primary.ai is { Length: > 2 } ? primary.ai[2] : 0f;
            primary.velocity = RotateVelocity(baseVelocity, ProjectileSplitModifier.ComputeSplitAngleOffset(primarySlot, total, step), jitter);

            // 整批分裂仅分配一次来源对象，避免循环内重复堆分配。
            var splitSource = new EntitySource_ProjectileSplit(primary);
            for (int slot = 0; slot < total; slot++)
            {
                if (slot == primarySlot) continue;
                Vector2 velocity = RotateVelocity(baseVelocity, ProjectileSplitModifier.ComputeSplitAngleOffset(slot, total, step), jitter);
                int cloneIdx = Projectile.NewProjectile(splitSource, spawnCenter, velocity, primary.type, primary.damage, primary.knockBack, primary.owner, ai0, ai1, ai2);
                if (Main.projectile is Projectile[] projs && (uint)cloneIdx < (uint)Main.maxProjectiles && (uint)cloneIdx < (uint)projs.Length && projs[cloneIdx] is { active: true } clone)
                {
                    // 恢复可能被 aiStyle == 1 限速压低的初速，禁掉回收防刷物，并对齐穿甲与 maxPenetrate。
                    clone.velocity = velocity; clone.noDropItem = true; clone.ArmorPenetration = primary.ArmorPenetration;
                    clone.scale = primary.scale; clone.penetrate = primary.penetrate; clone.maxPenetrate = primary.maxPenetrate;
                    clone.tileCollide = primary.tileCollide; clone.CritChance = primary.CritChance; clone.DamageType = primary.DamageType; clone.originalDamage = primary.originalDamage;
                    context.TryAddSplitIndex(cloneIdx);
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector2 RotateVelocity(Vector2 velocity, float angleOffset, float jitterRadians)
        {
            float angle = jitterRadians > 0f && Main.rand is not null ? angleOffset + Main.rand.NextFloat(-jitterRadians, jitterRadians) : angleOffset;
            return angle != 0f ? velocity.RotatedBy(angle) : velocity;
        }
    }
}
