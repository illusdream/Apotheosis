#nullable enable

using System;
using Apotheosis.Runtime.Particles;
using Apotheosis.Runtime.Particles.Components;
using Apotheosis.Runtime.Particles.Emitters;
using Apotheosis.Runtime.Particles.Emitters.Modules;
using Apotheosis.Runtime.Particles.Fragments;
using Apotheosis.Runtime.Rendering;
using Apotheosis.Runtime.Rendering.Materials;
using Apotheosis.Runtime.Rendering.Targets;
using Apotheosis.Runtime.Utils;
using Microsoft.Xna.Framework;
using Terraria;

namespace Apotheosis.Content.Particles
{
    /// <summary>A 界小范围相位折跃「空间切口 + 菱形珠光细胞微粒」特效发射器预设与静态触发入口。</summary>
    public static class PhaseWarpEmitter
    {
        /// <summary>单道空间切口默认持续帧数（60fps 下 16 帧 ≈ 0.267s）。</summary>
        public const int DurationFrames = 16;

        /// <summary>单道空间切口默认持续时长（秒）。</summary>
        public const float DurationSeconds = DurationFrames / 60f;

        /// <summary>起点空间切口收缩闭合方向标记（外侧放射线 FBM 向内流动 + 短轴快速压扁闭合）。</summary>
        public const float DepartureFlowDir = 1f;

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

        /// <summary>折跃起点空间切口 + 吸入细胞珠光微粒调试预览预设（面板名：<c>PhaseWarp_Departure</c>）。</summary>
        public static readonly ParticleEmitter Departure = Create(name: "PhaseWarp_Departure", flowDir: DepartureFlowDir);

        /// <summary>折跃落点空间切口 + 迸发细胞珠光微粒调试预览预设（面板名：<c>PhaseWarp_Arrival</c>）。</summary>
        public static readonly ParticleEmitter Arrival = Create(name: "PhaseWarp_Arrival", flowDir: ArrivalFlowDir);

        /// <summary>A 界通用菱形珠光微粒 8 向康威/Noita 细胞步进独立调试预设（面板名：<c>ARealmPearl_Random8</c>）。</summary>
        public static readonly ParticleEmitter ARealmPearlRandom8 = CreateARealmPearlPreset("ARealmPearl_Random8", CellularStepRule.RandomWalk8, cellSize: 1f, stepInterval: 2, stayChance: 0.20f);

        /// <summary>A 界通用菱形珠光微粒 4 向正交 90° 折线细胞步进独立调试预设（面板名：<c>ARealmPearl_Ortho90</c>）。</summary>
        public static readonly ParticleEmitter ARealmPearlOrtho90 = CreateARealmPearlPreset("ARealmPearl_Ortho90", CellularStepRule.OrthogonalTurn90, cellSize: 1f, stepInterval: 2, stayChance: 0.15f);

        /// <summary>按可调参数构建一个已烘焙的相位折跃空间切口发射器蓝图（默认成对附带 5~6 颗细胞珠光微粒，兼容工作台预览）。</summary>
        public static ParticleEmitter Create(string name = "PhaseWarp_Arrival", float flowDir = ArrivalFlowDir,
            float durationSeconds = DurationSeconds, float burstIntervalSeconds = 0.70f, float scale = 1f, bool emitPairedPearls = true,
            Vector2? baseSize = null, Vector4? startColor = null, BuiltInRenderTarget target = BuiltInRenderTarget.AfterDust)
        {
            Vector2 size = baseSize ?? DefaultBaseSize;
            float safeScale = float.IsFinite(scale) && scale > 0f ? scale : 1f;
            float safeLife = float.IsFinite(durationSeconds) && durationSeconds > 0.02f ? durationSeconds : DurationSeconds;
            float safeCycle = float.IsFinite(burstIntervalSeconds) && burstIntervalSeconds > 0.1f ? burstIntervalSeconds : 0.70f;

            ParticleEmitter builder = ParticleEmitter.Create(name)
                .WithDuration(safeCycle, loop: true)
                .WithBurst(time: 0f, count: 1)
                .AddModule(new InitLifeModule(safeLife))
                .AddModule(new SpawnShapeModule(EmitterShape.Point()))
                .AddModule(new InitPose2DModule(scale: new FloatRange(safeScale), randomRotation: false, inheritOriginRotation: true))
                .AddModule(new InitPhaseWarpRenderModule(target, size, flowDir, startColor))
                .AddModule(new InitLightModule(color: SlashLightColor, intensity: 0.35f, fadeOverLife: true, fadeEase: EaseType.OutQuad));

            if (emitPairedPearls)
            {
                bool isDeparture = flowDir >= 0f;
                builder.AddModule(new CustomSpawnModule((in ParticleSpawnBatch batch, in ParticleEmitContext ctx, ref ParticleRandom rng) =>
                {
                    if (batch.Count <= 0 || !batch.Has<ParticleSpatial>() || !batch.Has<ParticlePose2D>())
                        return;

                    ReadOnlySpan<ParticleSpatial> spatials = batch.GetSpan<ParticleSpatial>();
                    ReadOnlySpan<ParticlePose2D> poses = batch.GetSpan<ParticlePose2D>();
                    Vector2 worldPos = ctx.IsLocalSpace
                        ? new Vector2(ctx.Origin.Position.X + spatials[0].Position.X, ctx.Origin.Position.Y + spatials[0].Position.Y)
                        : new Vector2(spatials[0].Position.X, spatials[0].Position.Y);
                    float rot = poses[0].Rotation + (ctx.IsLocalSpace ? MathF.Atan2(ctx.Origin.WorldMatrix.M12, ctx.Origin.WorldMatrix.M11) : 0f);
                    int pearlCount = rng.NextInt(MinPairedPearlCount, MaxPairedPearlCount + 1);
                    EmitWarpPearls(worldPos, rot, isDeparture, safeScale, pearlCount, target);
                }, ParticleSpawnPhase.PostInit));
            }

            return builder.Bake();
        }

        /// <summary>构建独立可调的 A 界通用菱形珠光细胞微粒发射器蓝图（支持 8 向随机游走或 4 向正交 90° 折线规则）。</summary>
        public static ParticleEmitter CreateARealmPearlPreset(string name, CellularStepRule rule, float cellSize = 1f, byte stepInterval = 2,
            float stayChance = 0.20f, BuiltInRenderTarget target = BuiltInRenderTarget.AfterDust)
        {
            float speedMin = rule == CellularStepRule.OrthogonalTurn90 ? 14f : 18f;
            float speedMax = rule == CellularStepRule.OrthogonalTurn90 ? 32f : 56f;
            float drag = rule == CellularStepRule.OrthogonalTurn90 ? 0.5f : 1.3f;

            return ParticleEmitter.Create(name)
                .WithDuration(1.0f, loop: true)
                .WithRate(18f)
                .AddModule(new InitLifeModule(new FloatRange(0.55f, 0.95f)))
                .AddModule(new SpawnShapeModule(EmitterShape.Circle(radius: 18f, emitFromEdge: false), speed: new FloatRange(speedMin, speedMax)))
                .AddModule(new InitPose2DModule(scale: new FloatRange(1f), randomRotation: true))
                .AddModule(new InitDragModule(linearDrag: drag))
                .AddModule(new InitCellularStepModule(rule, cellSize, stepInterval, stayChance, enableDiscreteStepFade: false))
                .AddModule(new InitARealmPearlRenderModule(target, DefaultPearlBaseSize))
                .AddModule(new InitLightModule(color: PearlLightColor, intensity: 0.2f, fadeOverLife: true, fadeEase: EaseType.Bell))
                .AddModule(new CustomSpawnModule((in ParticleSpawnBatch batch, in ParticleEmitContext ctx, ref ParticleRandom rng) =>
                {
                    if (!batch.Has<ParticlePose2D>())
                        return;

                    Span<ParticlePose2D> poses = batch.GetSpan<ParticlePose2D>();
                    for (int i = 0; i < poses.Length; i++)
                    {
                        Vector2 pxSize = SampleDiamondPixelSize(ref rng, isPairedWarp: false);
                        poses[i].Scale = new Vector2(pxSize.X / DefaultPearlBaseSize.X, pxSize.Y / DefaultPearlBaseSize.Y);
                    }
                }, ParticleSpawnPhase.PostInit))
                .Bake();
        }

        /// <summary>在折跃起点与落点配对触发单道空间切口与细胞珠光微粒（起点向内闭合吸入，落点垂直于 <paramref name="toCenter"/> 撑开迸发）。</summary>
        public static void SpawnWarpPair(Vector2 departurePos, Vector2 arrivalPos, Vector2 toCenter, float scale = 1f,
            float? departureRotation = null, BuiltInRenderTarget target = BuiltInRenderTarget.AfterDust)
        {
            if (Main.dedServ || RenderManager.IsUnloading || !ParticleManager.IsAvailable)
                return;

            SpawnDeparture(departurePos, departureRotation, scale, target);
            SpawnArrival(arrivalPos, toCenter, scale, target);
        }

        /// <summary>在指定世界坐标单点触发折跃起点空间切口并成对发射 5~6 颗向内吸入的细胞珠光微粒。</summary>
        public static void SpawnDeparture(Vector2 worldPos, float? rotation = null, float scale = 1f, BuiltInRenderTarget target = BuiltInRenderTarget.AfterDust)
        {
            if (Main.dedServ || RenderManager.IsUnloading || !ParticleManager.IsAvailable)
                return;

            float rot = rotation ?? (Main.rand is not null ? Main.rand.NextFloat(MathHelper.TwoPi) : 0f);
            EmitSpaceSlash(worldPos, rot, DepartureFlowDir, scale, target);

            int pearlCount = Main.rand is not null ? Main.rand.Next(MinPairedPearlCount, MaxPairedPearlCount + 1) : MinPairedPearlCount;
            EmitWarpPearls(worldPos, rot, isDeparture: true, scale, pearlCount, target);
        }

        /// <summary>在指定世界坐标单点触发折跃落点空间切口并成对发射 5~6 颗短距阻尼迸发的细胞珠光微粒，切口长轴垂直于 <paramref name="direction"/>。</summary>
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

        /// <summary>在指定世界坐标按显式旋转弧度单点触发折跃落点空间切口并成对发射 5~6 颗短距阻尼迸发的细胞珠光微粒。</summary>
        public static void SpawnArrival(Vector2 worldPos, float rotation, float scale = 1f, BuiltInRenderTarget target = BuiltInRenderTarget.AfterDust)
        {
            if (Main.dedServ || RenderManager.IsUnloading || !ParticleManager.IsAvailable)
                return;

            EmitSpaceSlash(worldPos, rotation, ArrivalFlowDir, scale, target);

            int pearlCount = Main.rand is not null ? Main.rand.Next(MinPairedPearlCount, MaxPairedPearlCount + 1) : MinPairedPearlCount;
            EmitWarpPearls(worldPos, rotation, isDeparture: false, scale, pearlCount, target);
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

        private static void EmitWarpPearls(Vector2 worldPos, float slashRotation, bool isDeparture, float scale, int count, BuiltInRenderTarget target)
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
                    Vector2 spawnPos;
                    Vector2 velocity;
                    float lifeSec;
                    float linearDrag;

                    if (isDeparture)
                    {
                        // 起点：紧贴切口窄带生成（长轴 ±26px、法向 ±5..12px），明确高速向切口中心吸入并于 10~14 帧同步收干
                        float along = (rng.NextFloat() * 2f - 1f) * 26f * safeScale;
                        float sideSign = rng.NextFloat() < 0.5f ? -1f : 1f;
                        float across = sideSign * (5f + rng.NextFloat() * 7f) * safeScale;
                        Vector2 offset = axisLong * along + axisNormal * across;
                        spawnPos = worldPos + offset;

                        float offsetLen = offset.Length();
                        Vector2 toCenter = offsetLen > 1e-4f ? (-offset / offsetLen) : -axisNormal;
                        // 指数阻尼 LinearDrag=3.7 (exp(-3.7/60)≈0.94/帧) 下，按距心比例给足初速使微粒清晰吸进切口中心
                        float pullSpeed = MathF.Max(offsetLen * 7.2f, 85f * safeScale) * (0.90f + rng.NextFloat() * 0.22f);
                        velocity = toCenter * pullSpeed;
                        lifeSec = (10f + rng.NextFloat() * 4f) / 60f;
                        linearDrag = 3.7f;
                    }
                    else
                    {
                        // 落点：紧贴切口脊线窄带生成（长轴 ±24px、法向 ±4px），顺法向与轻度切向短距利落弹出并强阻尼刹停于 12~16 帧收干
                        float along = (rng.NextFloat() * 2f - 1f) * 24f * safeScale;
                        float across = (rng.NextFloat() * 2f - 1f) * 4f * safeScale;
                        spawnPos = worldPos + axisLong * along + axisNormal * across;

                        float sideSign = across >= 0f ? 1f : -1f;
                        // 指数阻尼 LinearDrag=12.5 (exp(-12.5/60)≈0.81/帧) 下短距爆发 12~21px 后迅速刹停消隐
                        float normalSpeed = sideSign * (160f + rng.NextFloat() * 120f) * safeScale;
                        float tangentSpeed = (rng.NextFloat() * 2f - 1f) * 55f * safeScale;
                        velocity = axisNormal * normalSpeed + axisLong * tangentSpeed;
                        lifeSec = (12f + rng.NextFloat() * 4f) / 60f;
                        linearDrag = 12.5f;
                    }

                    Vector2 pxSize = SampleDiamondPixelSize(ref rng, isPairedWarp: true) * safeScale;
                    Vector2 particleScale = new(pxSize.X / DefaultPearlBaseSize.X, pxSize.Y / DefaultPearlBaseSize.Y);

                    uint cellSeed = rng.NextUInt32();
                    if (cellSeed == 0u)
                        cellSeed = unchecked((uint)(i + 1) * 0x9E3779B9u);

                    lives[i] = new ParticleLife(lifeSec);
                    spatials[i] = new ParticleSpatial(new Vector3(spawnPos, 0f), new Vector3(velocity, 0f));
                    poses[i] = new ParticlePose2D(0f, 0f, particleScale);
                    drags[i] = new ParticleDrag(linearDrag: linearDrag, angularDrag: 0f);
                    steps[i] = new ParticleCellularStep(CellularStepRule.RandomWalk8, cellSize: 1f, stepInterval: pairedStepInterval, stayChance: 0.25f,
                        enableDiscreteStepFade: false, initialDir: (byte)(cellSeed & 3u), rngState: cellSeed, initialAccumulator: rng.NextFloat() * stepPeriod);
                    renders[i] = new ParticleRenderBase(targetHandle, MaterialHandle.Invalid, DefaultPearlBaseSize, Vector4.One);
                    pearls[i] = new ARealmPearlRenderData(rng.NextFloat(), brightness: 1f);
                    lights[i] = new ParticleLight(PearlLightColor, intensity: 0.42f, fadeOverLife: true, fadeEase: EaseType.Bell);
                }
            });
        }

        private static Vector2 SampleDiamondPixelSize(ref ParticleRandom rng, bool isPairedWarp)
        {
            // 三段层次采样：碎尘 (5~8px) + 主体正菱晶 (11~18px / 伴生 10~15px) + 克制瘦长星芒针 (5~8 × 13~18px)
            float d = 5f + rng.NextSignedFloat() * 3f;
            return new Vector2(d, d);
        }
    }
}
