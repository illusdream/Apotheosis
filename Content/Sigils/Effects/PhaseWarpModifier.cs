#nullable enable

using System;
using System.Runtime.CompilerServices;
using Apotheosis.Content.Particles;
using Apotheosis.Runtime.Projectiles.Modifiers;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace Apotheosis.Content.Sigils.Effects
{
    /// <summary>相位折跃弹幕修饰的数据载荷。</summary>
    public readonly record struct PhaseWarpModifierData
    {
        /// <summary>默认鼠标索敌半径（像素）。</summary>
        public const float DefaultLockRadius = 50f;

        /// <summary>默认基础折跃半径（像素）。</summary>
        public const float DefaultBaseWarpRadius = 100f;

        /// <summary>鼠标索敌半径（像素）。</summary>
        public float LockRadius { get; init; } = DefaultLockRadius;

        /// <summary>无目标时及目标外扩的基础折跃半径（像素）。</summary>
        public float BaseWarpRadius { get; init; } = DefaultBaseWarpRadius;

        /// <summary>构造默认参数的相位折跃数据。</summary>
        public PhaseWarpModifierData()
        {
        }

        /// <summary>构造指定索敌半径与基础折跃半径的相位折跃数据。</summary>
        public PhaseWarpModifierData(float lockRadius, float baseWarpRadius)
        {
            LockRadius = lockRadius;
            BaseWarpRadius = baseWarpRadius;
        }
    }

    /// <summary>在弹幕出生管线末段将主弹与分裂副弹折跃至目标周围并重定向弹道的修饰通道。</summary>
    public sealed class PhaseWarpProjectileModifierKind : ProjectileModifierKind<PhaseWarpModifierData>
    {
        /// <summary>相位折跃阶段排序权重（位于内置数值、弹道与分裂通道之后）。</summary>
        public const int PhaseWarpOrder = 100;

        private const int DirectionCount = 8;
        private const float AngleStep = MathHelper.TwoPi / DirectionCount;

        public override int Order => PhaseWarpOrder;

        public override bool SupportsNumericOnly => false;

        /// <summary>按当前血量、最大血量与距鼠标平方距离的顺序比较目标优先级（负数表示左侧更优）。</summary>
        public static int CompareTargetPriority(int leftLife, int leftLifeMax, float leftDistanceSquared, int rightLife, int rightLifeMax, float rightDistanceSquared)
        {
            if (leftLife != rightLife)
                return leftLife < rightLife ? -1 : 1;

            if (leftLifeMax != rightLifeMax)
                return leftLifeMax < rightLifeMax ? -1 : 1;

            if (leftDistanceSquared != rightDistanceSquared)
                return leftDistanceSquared < rightDistanceSquared ? -1 : 1;

            return 0;
        }

        /// <summary>根据锁定目标或鼠标位置计算折跃圆心与折跃半径。</summary>
        public static void ComputeWarpCircle(NPC? target, Vector2 mouseWorld, float baseWarpRadius, out Vector2 center, out float radius)
        {
            float safeBase = float.IsFinite(baseWarpRadius) && baseWarpRadius > 0f ? baseWarpRadius : PhaseWarpModifierData.DefaultBaseWarpRadius + 25 * Main.rand.NextFloat(-1f,1f);
            if (target is not null)
            {
                center = target.Center;
                radius = MathF.Max(target.width, target.height) + safeBase;
                return;
            }

            center = mouseWorld;
            radius = safeBase;
        }

        protected override void Accumulate(ref PhaseWarpModifierData combined, in PhaseWarpModifierData addition)
        {
            float lockRadius = MathF.Max(PositiveFiniteOrZero(combined.LockRadius), PositiveFiniteOrZero(addition.LockRadius));
            float baseWarpRadius = MathF.Max(PositiveFiniteOrZero(combined.BaseWarpRadius), PositiveFiniteOrZero(addition.BaseWarpRadius));
            combined = new PhaseWarpModifierData(lockRadius, baseWarpRadius);
        }

        protected override void ApplyToProjectile(Projectile projectile, in PhaseWarpModifierData data, in ProjectileModifierContext context)
        {
            if (Main.netMode == NetmodeID.Server || context.OwnerPlayer is not { active: true } owner || owner.whoAmI != Main.myPlayer)
                return;

            float lockRadius = PositiveFiniteOrDefault(data.LockRadius, PhaseWarpModifierData.DefaultLockRadius);
            float baseWarpRadius = PositiveFiniteOrDefault(data.BaseWarpRadius, PhaseWarpModifierData.DefaultBaseWarpRadius);
            Vector2 mouseWorld = Main.MouseWorld;
            NPC? target = FindTarget(projectile, mouseWorld, lockRadius);
            ComputeWarpCircle(target, mouseWorld, baseWarpRadius, out Vector2 center, out float radius);

            // 随机起始相位按 8 方向顺次探测，遇首个无阻挡点立即采用，全阻挡时兜底采用末点。
            float startAngle = Main.rand is not null ? Main.rand.NextFloat(MathHelper.TwoPi) : 0f;
            int checkW = Math.Max(1, projectile.width);
            int checkH = Math.Max(1, projectile.height);
            Vector2 half = new(checkW * 0.5f, checkH * 0.5f);
            Vector2 chosenPos = center;
            for (int i = 0; i < DirectionCount; i++)
            {
                float angle = startAngle + i * AngleStep;
                Vector2 candidate = center + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * radius;
                chosenPos = candidate;
                if (!Collision.SolidCollision(candidate - half, checkW, checkH) && Collision.CanHitLine(candidate - half, checkW, checkH, center - half, checkW, checkH))
                    break;
            }

            projectile.Center = chosenPos;
            float speed = projectile.velocity.Length();
            Vector2 toCenter = center - chosenPos;
            bool hasDirection = toCenter.LengthSquared() > 0f;
            if (speed > 0f && hasDirection)
                projectile.velocity = Vector2.Normalize(toCenter) * speed;

            Vector2 shootDir = hasDirection ? toCenter : projectile.velocity;
            PhaseWarpEmitter.SpawnArrival(chosenPos, shootDir);
            projectile.netUpdate = true;
        }

        private static NPC? FindTarget(Projectile projectile, Vector2 mouseWorld, float lockRadius)
        {
            if (Main.npc is not NPC[] npcs)
                return null;

            int limit = Math.Min(Main.maxNPCs, npcs.Length);
            NPC? best = null;
            float bestDistSq = float.PositiveInfinity;
            for (int i = 0; i < limit; i++)
            {
                NPC? npc = npcs[i];
                if (npc is not { active: true } || !npc.CanBeChasedBy(projectile) || npc.Hitbox.Distance(mouseWorld) > lockRadius)
                    continue;

                float distSq = Vector2.DistanceSquared(npc.Center, mouseWorld);
                if (best is null || CompareTargetPriority(npc.life, npc.lifeMax, distSq, best.life, best.lifeMax, bestDistSq) < 0)
                {
                    best = npc;
                    bestDistSq = distSq;
                }
            }

            return best;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float PositiveFiniteOrZero(float value) => float.IsFinite(value) && value > 0f ? value : 0f;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float PositiveFiniteOrDefault(float value, float fallback) => float.IsFinite(value) && value > 0f ? value : fallback;
    }
}
