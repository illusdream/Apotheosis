#nullable enable

using System;
using Apotheosis.Runtime.Particles;
using Apotheosis.Runtime.Particles.Components;
using Apotheosis.Runtime.Particles.Emitters;
using Apotheosis.Runtime.Particles.Fragments;
using Apotheosis.Runtime.Rendering;
using Apotheosis.Runtime.Rendering.Materials;
using Apotheosis.Runtime.Rendering.Targets;
using Apotheosis.Runtime.Utils;
using Microsoft.Xna.Framework;
using Terraria;

namespace Apotheosis.Content.Particles
{
    /// <summary>A 界小范围相位折跃「落点空间切口 + 菱形珠光细胞微粒」静态触发入口。</summary>
    public static class PhaseWarpEmitter
    {
        /// <summary>单道空间切口默认持续帧数（60fps 下 16 帧 ≈ 0.267s）。</summary>
        public const int DurationFrames = 16;

        /// <summary>单道空间切口默认持续时长（秒）。</summary>
        public const float DurationSeconds = DurationFrames / 60f;

        /// <summary>落点空间切口撑开缝合方向标记（外侧放射线 FBM 向外流动 + 瞬开后短轴单向收缩缝合）。</summary>
        public const float ArrivalFlowDir = -1f;

        /// <summary>未缩放基准切口像素尺寸（长轴 84px × 短轴 28px，对齐原版 <c>Projectile_974</c> 水平切口长轴）。</summary>
        public static readonly Vector2 DefaultBaseSize = new(84f, 28f);

        /// <summary>A 界菱形珠光微粒未缩放基准尺寸（像素）。</summary>
        public static readonly Vector2 DefaultPearlBaseSize = new(10f, 10f);

        private const int MinPairedPearlCount = 5;
        private const int MaxPairedPearlCount = 6;
        private static readonly Vector3 SlashLightColor = new(0.86f, 0.90f, 1.00f);
        private static readonly Vector3 PearlLightColor = new(0.83f, 0.82f, 0.94f);

        private static readonly ParticleTemplate WarpTemplate = ParticleTemplate.Create("PhaseWarpSlash")
            .Add(BaseParticleFragments.Core)
            .With<ParticlePose2D>()
            .With<ParticleRenderBase>()
            .With<PhaseWarpRenderData>()
            .With<ParticleLight>()
            .Bake();

        private static readonly ParticleTemplate PearlTemplate = ParticleTemplate.Create("PhaseWarpPearlCell")
            .Add(BaseParticleFragments.Core)
            .With<ParticlePose2D>()
            .With<ParticleDrag>()
            .With<ParticleCellularStep>()
            .With<ParticleRenderBase>()
            .With<ARealmPearlRenderData>()
            .With<ParticleLight>()
            .Bake();

        /// <summary>在指定世界坐标触发折跃落点空间切口与伴生细胞珠光微粒，切口长轴垂直于 <paramref name="direction"/>。</summary>
        public static void SpawnArrival(Vector2 worldPos, Vector2 direction, float scale = 1f, BuiltInRenderTarget target = BuiltInRenderTarget.AfterDust)
        {
            if (Main.dedServ || RenderManager.IsUnloading || !ParticleManager.IsAvailable)
                return;

            // Projectile_974 长轴沿局部 +X，叠加 +π/2 使空间切口自然垂直于弹幕折跃出射方向
            float rot;
            if (direction.LengthSquared() > 1e-6f)
                rot = MathF.Atan2(direction.Y, direction.X) + MathHelper.PiOver2;
            else
                rot = Main.rand is not null ? Main.rand.NextFloat(MathHelper.TwoPi) : 0f;

            SpawnArrival(worldPos, rot, scale, target);
        }

        /// <summary>在指定世界坐标按显式旋转弧度触发折跃落点空间切口与伴生细胞珠光微粒。</summary>
        public static void SpawnArrival(Vector2 worldPos, float rotation, float scale = 1f, BuiltInRenderTarget target = BuiltInRenderTarget.AfterDust)
        {
            if (Main.dedServ || RenderManager.IsUnloading || !ParticleManager.IsAvailable)
                return;

            EmitSpaceSlash(worldPos, rotation, ArrivalFlowDir, scale, target);

            int pearlCount = Main.rand is not null ? Main.rand.Next(MinPairedPearlCount, MaxPairedPearlCount + 1) : MinPairedPearlCount;
            EmitWarpPearls(worldPos, rotation, scale, pearlCount, target);
        }

        private static void EmitSpaceSlash(Vector2 worldPos, float rotation, float flowDir, float scale, BuiltInRenderTarget target)
        {
            float safeScale = float.IsFinite(scale) && scale > 0f ? scale : 1f;
            Vector2 slashScale = new(safeScale, safeScale);
            RenderTargetHandle targetHandle = BuiltInRenderTargets.Get(target);

            ParticleManager.EmitGlobal(WarpTemplate, count: 1, worldPos, (in ParticleSpawnBatch batch, in ParticleEmitContext ctx, ref ParticleRandom rng) =>
            {
                Span<ParticleLife> lives = batch.GetSpan<ParticleLife>();
                Span<ParticleSpatial> spatials = batch.GetSpan<ParticleSpatial>();
                Span<ParticlePose2D> poses = batch.GetSpan<ParticlePose2D>();
                Span<ParticleRenderBase> renders = batch.GetSpan<ParticleRenderBase>();
                Span<PhaseWarpRenderData> warps = batch.GetSpan<PhaseWarpRenderData>();
                Span<ParticleLight> lights = batch.GetSpan<ParticleLight>();

                lives[0] = new ParticleLife(DurationSeconds);
                spatials[0] = new ParticleSpatial(new Vector3(worldPos, 0f));
                poses[0] = new ParticlePose2D(rotation, 0f, slashScale);
                renders[0] = new ParticleRenderBase(targetHandle, MaterialHandle.Invalid, DefaultBaseSize, Vector4.One);
                warps[0] = new PhaseWarpRenderData(rng.NextFloat(), flowDir);
                lights[0] = new ParticleLight(SlashLightColor, intensity: 0.95f, fadeOverLife: true, fadeEase: EaseType.OutQuad);
            });
        }

        private static void EmitWarpPearls(Vector2 worldPos, float slashRotation, float scale, int count, BuiltInRenderTarget target)
        {
            if (count <= 0)
                return;

            float safeScale = float.IsFinite(scale) && scale > 0f ? scale : 1f;
            RenderTargetHandle targetHandle = BuiltInRenderTargets.Get(target);
            (float sinRot, float cosRot) = MathF.SinCos(slashRotation);
            Vector2 axisLong = new(cosRot, sinRot);
            Vector2 axisNormal = new(-sinRot, cosRot);

            ParticleManager.EmitGlobal(PearlTemplate, count, worldPos, (in ParticleSpawnBatch batch, in ParticleEmitContext ctx, ref ParticleRandom rng) =>
            {
                Span<ParticleLife> lives = batch.GetSpan<ParticleLife>();
                Span<ParticleSpatial> spatials = batch.GetSpan<ParticleSpatial>();
                Span<ParticlePose2D> poses = batch.GetSpan<ParticlePose2D>();
                Span<ParticleDrag> drags = batch.GetSpan<ParticleDrag>();
                Span<ParticleCellularStep> steps = batch.GetSpan<ParticleCellularStep>();
                Span<ParticleRenderBase> renders = batch.GetSpan<ParticleRenderBase>();
                Span<ARealmPearlRenderData> pearls = batch.GetSpan<ARealmPearlRenderData>();
                Span<ParticleLight> lights = batch.GetSpan<ParticleLight>();

                const byte pairedStepInterval = 3;
                const float stepPeriod = pairedStepInterval / 60f;

                for (int i = 0; i < lives.Length; i++)
                {
                    // 落点：紧贴切口脊线窄带生成（长轴 ±24px、法向 ±4px），顺法向与轻度切向短距利落弹出并强阻尼刹停于 12~16 帧收干
                    float along = (rng.NextFloat() * 2f - 1f) * 24f * safeScale;
                    float across = (rng.NextFloat() * 2f - 1f) * 4f * safeScale;
                    Vector2 spawnPos = worldPos + axisLong * along + axisNormal * across;

                    float sideSign = across >= 0f ? 1f : -1f;
                    // 指数阻尼 LinearDrag=12.5 (exp(-12.5/60)≈0.81/帧) 下短距爆发 12~21px 后迅速刹停消隐
                    float normalSpeed = sideSign * (160f + rng.NextFloat() * 120f) * safeScale;
                    float tangentSpeed = (rng.NextFloat() * 2f - 1f) * 55f * safeScale;
                    Vector2 velocity = axisNormal * normalSpeed + axisLong * tangentSpeed;
                    float lifeSec = (12f + rng.NextFloat() * 4f) / 60f;

                    Vector2 pxSize = SampleDiamondPixelSize(ref rng) * safeScale;
                    Vector2 particleScale = new(pxSize.X / DefaultPearlBaseSize.X, pxSize.Y / DefaultPearlBaseSize.Y);

                    uint cellSeed = rng.NextUInt32();
                    if (cellSeed == 0u)
                        cellSeed = unchecked((uint)(i + 1) * 0x9E3779B9u);

                    lives[i] = new ParticleLife(lifeSec);
                    spatials[i] = new ParticleSpatial(new Vector3(spawnPos, 0f), new Vector3(velocity, 0f));
                    poses[i] = new ParticlePose2D(0f, 0f, particleScale);
                    drags[i] = new ParticleDrag(linearDrag: 12.5f, angularDrag: 0f);
                    steps[i] = new ParticleCellularStep(CellularStepRule.RandomWalk8, cellSize: 1f, stepInterval: pairedStepInterval, stayChance: 0.25f,
                        enableDiscreteStepFade: false, initialDir: (byte)(cellSeed & 3u), rngState: cellSeed, initialAccumulator: rng.NextFloat() * stepPeriod);
                    renders[i] = new ParticleRenderBase(targetHandle, MaterialHandle.Invalid, DefaultPearlBaseSize, Vector4.One);
                    pearls[i] = new ARealmPearlRenderData(rng.NextFloat(), brightness: 1f);
                    lights[i] = new ParticleLight(PearlLightColor, intensity: 0.42f, fadeOverLife: true, fadeEase: EaseType.Bell);
                }
            });
        }

        private static Vector2 SampleDiamondPixelSize(ref ParticleRandom rng)
        {
            float d = 5f + rng.NextSignedFloat() * 3f;
            return new Vector2(d, d);
        }
    }
}
