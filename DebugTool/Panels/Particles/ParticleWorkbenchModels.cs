#if DEBUG
#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Text;
using Apotheosis.Runtime.Particles.Components;
using Apotheosis.Runtime.Particles.Core;
using Apotheosis.Runtime.Particles.Emitters;
using Apotheosis.Runtime.Particles.Emitters.Modules;
using Apotheosis.Runtime.Particles.Emitters.SpawnRules;
using Apotheosis.Runtime.Particles.Fields;
using Apotheosis.Runtime.Rendering.Materials;
using Apotheosis.Runtime.Rendering.Targets;
using Apotheosis.Runtime.Utils;
using Microsoft.Xna.Framework.Graphics;
using ReLogic.Content;
using Terraria.ModLoader;
using XnaVec2 = Microsoft.Xna.Framework.Vector2;
using XnaVec3 = Microsoft.Xna.Framework.Vector3;
using XnaVec4 = Microsoft.Xna.Framework.Vector4;

namespace Apotheosis.DebugTool.Panels.Particles
{
    /// <summary>粒子原型调试内置原版特效贴图预设目录。</summary>
    [NoJIT]
    internal static class DebugParticleTextureCatalog
    {
        public readonly struct Entry
        {
            public readonly string Label;
            public readonly string CodeExpression;
            public readonly Func<Asset<Texture2D>> Getter;
            public readonly bool IsMagicPixel;

            public Entry(string label, string codeExpression, Func<Asset<Texture2D>> getter, bool isMagicPixel = false)
            {
                Label = label;
                CodeExpression = codeExpression;
                Getter = getter;
                IsMagicPixel = isMagicPixel;
            }
        }

        public static readonly Entry[] Presets =
        {
            new("柔光球 (ThePerfectGlow)", "VanillaAssets.Vfx.ThePerfectGlow.Value", static () => VanillaAssets.Vfx.ThePerfectGlow),
            new("锐利星芒 (Extra98)", "VanillaAssets.Vfx.Extra98.Value", static () => VanillaAssets.Vfx.Extra98),
            new("柔和光点 (PointBlurry)", "VanillaAssets.Vfx.PointBlurry.Value", static () => VanillaAssets.Vfx.PointBlurry),
            new("锐利圆点 (PointSharp)", "VanillaAssets.Vfx.PointSharp.Value", static () => VanillaAssets.Vfx.PointSharp),
            new("通用实心圆 (GenericCircle)", "VanillaAssets.Vfx.GenericCircle.Value", static () => VanillaAssets.Vfx.GenericCircle),
            new("圆环冲击波 (KeybrandRing)", "VanillaAssets.Vfx.KeybrandRing.Value", static () => VanillaAssets.Vfx.KeybrandRing),
            new("火焰圆环 (FlameRing)", "VanillaAssets.Vfx.FlameRing.Value", static () => VanillaAssets.Vfx.FlameRing),
            new("魔法光环 (MagicAura)", "VanillaAssets.Vfx.MagicAura.Value", static () => VanillaAssets.Vfx.MagicAura),
            new("纯白像素 (MagicPixel 1x1)", "VanillaAssets.Vfx.MagicPixel.Value", static () => VanillaAssets.Vfx.MagicPixel, isMagicPixel: true),
        };

        public static readonly string[] PresetLabels = BuildLabels();

        private static string[] BuildLabels()
        {
            var labels = new string[Presets.Length];
            for (int i = 0; i < Presets.Length; i++)
                labels[i] = Presets[i].Label;
            return labels;
        }

        /// <summary>解析内置预设或自定义路径对应的已加载 <see cref="Texture2D"/>。</summary>
        public static Texture2D? ResolveTexture(int presetIndex, string? customPath, out XnaVec4? uvRectOverride)
        {
            uvRectOverride = null;

            if (!string.IsNullOrWhiteSpace(customPath))
            {
                try
                {
                    Asset<Texture2D> custom = ModContent.Request<Texture2D>(customPath.Trim());
                    if (custom.IsLoaded && custom.Value is { IsDisposed: false } customTex)
                        return customTex;
                }
                catch { /* 无效路径回退到内置预设 */ }
            }

            int idx = Math.Clamp(presetIndex, 0, Presets.Length - 1);
            Entry preset = Presets[idx];
            Asset<Texture2D> asset = preset.Getter();
            if (!asset.IsLoaded || asset.Value is not { IsDisposed: false } tex)
                return null;

            // 原版 MagicPixel 实际尺寸为 1x1000，按 1x1 像素裁剪 UV 避免拉伸
            if (preset.IsMagicPixel)
                uvRectOverride = new XnaVec4(0f, 0f, 1f, 1f / Math.Max(1, tex.Height));

            return tex;
        }
    }

    /// <summary>工作台中的单个可调试粒子发射器实例（支持自定义构建，以及对静态蓝图反解析、编辑、覆盖与撤销）。</summary>
    [NoJIT]
    internal sealed class DebugEmitterEntry
    {
        public int UniqueId;
        public string Name;
        public bool IsStaticPreset;
        public ParticleEmitter? StaticEmitter;
        public string? StaticSourceLabel;
        public bool HasLocalEdits;

        // 实时运行态参数（修改无需重建蓝图）
        public XnaVec2 Position;
        public float RotationRad;
        public bool Enabled = true;
        public float RateScale = 1f;
        public float TimeScale = 1f;
        public int ManualBurstCount = 50;
        public ParticleSimulationSpace SimulationSpace = ParticleSimulationSpace.World;
        public bool EmitToBloomMask;

        // 调度参数
        public float Duration = 2f;
        public bool Loop = true;
        public float StartDelay;
        public float RateOverTime = 120f;
        public bool EnableBurst;
        public float BurstTime;
        public int BurstMin = 30;
        public int BurstMax = 30;
        public int BurstCycles = 1;
        public float BurstInterval = 0.5f;
        public int MaxParticlesPerTick = 512;
        public int MaxStoreParticles;

        // 形状与初速度（SpawnShapeModule）
        public EmitterShapeKind ShapeKind = EmitterShapeKind.Circle;
        public float ShapeRadius = 48f;
        public float ShapeInnerRadius = 24f;
        public bool EmitFromEdge;
        public XnaVec2 BoxHalfExtents = new(64f, 32f);
        public float ConeAngleRad = -MathF.PI * 0.5f;
        public float ConeHalfSpreadDeg = 28f;
        public float ConeBaseRadius = 8f;
        public XnaVec2 LineStart = new(-64f, 0f);
        public XnaVec2 LineEnd = new(64f, 0f);
        public float SpeedMin = 70f;
        public float SpeedMax = 190f;
        public XnaVec2 ConstantVelocityOffset;
        public bool InheritOriginRotation = true;

        // 寿命与姿态
        public float LifeMin = 0.65f;
        public float LifeMax = 1.30f;
        public bool Use3DPose;
        public float ScaleMin = 0.70f;
        public float ScaleMax = 1.25f;
        public XnaVec2 ScaleMultiplier = XnaVec2.One;
        public bool RandomRotation = true;
        public float RotationMinDeg;
        public float RotationMaxDeg;
        public float AngularVelMin = -2.0f;
        public float AngularVelMax = 2.0f;
        public ParticleBillboardMode BillboardMode = ParticleBillboardMode.None;
        public float PerspectiveFactor = 0.002f;
        public XnaVec3 AngularVel3D = new(3.5f, 3.5f, 3.5f);

        // 渲染配置（InitQuadRenderModule）
        public int TexturePresetIndex;
        public string CustomTexturePath = string.Empty;
        public bool AdditiveBlend = true;
        public int RenderTargetIndex = 2; // 0=AfterTiles, 1=AfterProjectiles, 2=AfterDust
        public XnaVec2 BaseSize = new(18f, 18f);
        public Vector4 StartColorMin = new(0.25f, 0.95f, 1.25f, 1f);
        public bool UseRandomStartColor = true;
        public Vector4 StartColorMax = new(1.15f, 0.40f, 1.25f, 1f);

        // 静态反解析保真字段（保留自定义材质、UV 裁剪、排序权重以及非内置扩展规则/模块）
        public MaterialHandle PreservedMaterialHandle;
        public bool UsePreservedMaterial;
        public XnaVec4? PreservedUvRect;
        public RenderTargetHandle? PreservedCustomTarget;
        public byte PreservedSubLayer;
        public short PreservedSortOrder;
        public XnaVec2 PreservedPivot;
        public List<IParticleSpawnRule> PreservedExtraRules = new();
        public List<IParticleSpawnModule> PreservedExtraModules = new();

        // 行为模块开关与参数
        public bool UseGravity;
        public XnaVec2 Gravity = new(0f, 520f);
        public bool UseDrag = true;
        public float LinearDrag = 1.2f;
        public float AngularDrag;
        public bool UseColorOverLife = true;
        public Vector4 EndColor = new(0.15f, 0.45f, 1.0f, 0f);
        public EaseType ColorEase = EaseType.OutQuad;
        public bool UseScaleOverLife = true;
        public float EndScale = 0.1f;
        public EaseType ScaleEase = EaseType.OutQuad;
        public bool UseVelocityAlign;
        public float VelocityAlignRotOffsetDeg;
        public float VelocityAlignStretch = 0.0035f;
        public float VelocityAlignMinSpeedSq = 16f;
        public bool UseFieldReceiver = true;
        public ParticleFieldMask FieldMask = ParticleFieldMask.All;
        public float FieldForceScale = 1f;
        public bool UseTileCollision;
        public ParticleTileCollisionMode CollisionMode = ParticleTileCollisionMode.Bounce;
        public float CollisionRestitution = 0.6f;
        public float CollisionFriction = 0.2f;
        public float CollisionRadius = 2.5f;
        public int CollisionMaxBounces;

        // 运行时托管句柄与增量同步快照
        public ParticleSystemHandle MainInstanceHandle;
        public ParticleEmitterHandle MainEmitterHandle;
        public ParticleSystemHandle BloomInstanceHandle;
        public ParticleEmitterHandle BloomEmitterHandle;
        public bool NeedsRebuild = true;
        public bool NeedsInstanceRecreate = true;
        public bool AppliedEnabled = true;
        public float AppliedRateScale = -1f;
        public float AppliedTimeScale = -1f;
        public string? LastError;

        public DebugEmitterEntry(int uniqueId, string name, XnaVec2 position)
        {
            UniqueId = uniqueId;
            Name = name;
            Position = position;
        }

        /// <summary>克隆为独立的自定义调试条目（脱离原静态绑定，不复制运行时句柄）。</summary>
        public DebugEmitterEntry CloneWith(int newId, string newName, XnaVec2 newPos)
        {
            var copy = (DebugEmitterEntry)MemberwiseClone();
            copy.UniqueId = newId;
            copy.Name = newName;
            copy.Position = newPos;
            copy.IsStaticPreset = false;
            copy.StaticEmitter = null;
            copy.StaticSourceLabel = null;
            copy.HasLocalEdits = false;
            copy.PreservedExtraRules = new List<IParticleSpawnRule>(PreservedExtraRules);
            copy.PreservedExtraModules = new List<IParticleSpawnModule>(PreservedExtraModules);
            copy.MainInstanceHandle = ParticleSystemHandle.Invalid;
            copy.MainEmitterHandle = ParticleEmitterHandle.Invalid;
            copy.BloomInstanceHandle = ParticleSystemHandle.Invalid;
            copy.BloomEmitterHandle = ParticleEmitterHandle.Invalid;
            copy.NeedsRebuild = true;
            copy.NeedsInstanceRecreate = true;
            copy.AppliedRateScale = -1f;
            copy.AppliedTimeScale = -1f;
            copy.LastError = null;
            return copy;
        }

        /// <summary>解析目标渲染时机句柄（优先保留自定义目标）。</summary>
        public RenderTargetHandle ResolveRenderTarget()
        {
            if (PreservedCustomTarget is { } customTarget)
                return customTarget;

            return RenderTargetIndex switch
            {
                0 => BuiltInRenderTarget.AfterTiles,
                1 => BuiltInRenderTarget.AfterProjectiles,
                _ => BuiltInRenderTarget.AfterDust,
            };
        }

        /// <summary>根据当前形状字段构造 <see cref="EmitterShape"/>。</summary>
        public EmitterShape BuildShape() => ShapeKind switch
        {
            EmitterShapeKind.Circle => EmitterShape.Circle(ShapeRadius, EmitFromEdge),
            EmitterShapeKind.Ring => EmitterShape.Ring(Math.Min(ShapeInnerRadius, ShapeRadius), Math.Max(ShapeInnerRadius, ShapeRadius)),
            EmitterShapeKind.Box2D => EmitterShape.Box2D(BoxHalfExtents),
            EmitterShapeKind.Sphere => EmitterShape.Sphere(ShapeRadius, EmitFromEdge),
            EmitterShapeKind.Cone2D => EmitterShape.Cone2D(ConeAngleRad, ConeHalfSpreadDeg * (MathF.PI / 180f), ConeBaseRadius),
            EmitterShapeKind.Line => EmitterShape.Line2D(LineStart, LineEnd),
            _ => EmitterShape.Point(),
        };

        /// <summary>保留的扩展模块中是否包含自定义渲染阶段模块（如 Fog / EndGlitch / PhaseWarp）。</summary>
        public bool HasPreservedRenderModule
        {
            get
            {
                for (int i = 0; i < PreservedExtraModules.Count; i++)
                {
                    if (PreservedExtraModules[i].Phase == ParticleSpawnPhase.Render)
                        return true;
                }

                return false;
            }
        }

        /// <summary>返回保留的自定义渲染阶段模块类型名列表（供工作台 UI 提示）。</summary>
        public string GetPreservedRenderModuleSummary()
        {
            var sb = new StringBuilder();
            for (int i = 0; i < PreservedExtraModules.Count; i++)
            {
                if (PreservedExtraModules[i].Phase != ParticleSpawnPhase.Render)
                    continue;

                if (sb.Length > 0)
                    sb.Append(", ");
                sb.Append(PreservedExtraModules[i].GetType().Name);
            }

            return sb.Length > 0 ? sb.ToString() : "CustomRenderModule";
        }

        /// <summary>按当前配方重新构建并烘焙不可变 <see cref="ParticleEmitter"/> 蓝图。</summary>
        public ParticleEmitter BuildCustomEmitter(MaterialHandle material, XnaVec4? uvRectOverride)
        {
            string blueprintName = IsStaticPreset && StaticEmitter is not null ? StaticEmitter.Name : $"Debug.{Name}";
            ParticleEmitter builder = ParticleEmitter.Create(blueprintName)
                .WithSchedule(duration: Math.Max(0.05f, Duration), loop: Loop, startDelay: Math.Max(0f, StartDelay),
                    maxParticlesPerTick: Math.Clamp(MaxParticlesPerTick, 16, 4096), maxStoreParticles: Math.Max(0, MaxStoreParticles));

            if (RateOverTime > 0f)
                builder.WithRate(RateOverTime);

            if (EnableBurst)
            {
                int minC = Math.Max(1, Math.Min(BurstMin, BurstMax));
                int maxC = Math.Max(minC, Math.Max(BurstMin, BurstMax));
                builder.WithBurst(Math.Max(0f, BurstTime), minC, maxC, Math.Max(1, BurstCycles), Math.Max(0f, BurstInterval));
            }

            for (int i = 0; i < PreservedExtraRules.Count; i++)
                builder.AddSpawnRule(PreservedExtraRules[i]);

            float lifeMin = Math.Max(0.02f, Math.Min(LifeMin, LifeMax));
            float lifeMax = Math.Max(lifeMin, Math.Max(LifeMin, LifeMax));
            builder.AddModule(new InitLifeModule(lifeMin, lifeMax));

            float spdMin = Math.Min(SpeedMin, SpeedMax);
            float spdMax = Math.Max(SpeedMin, SpeedMax);
            builder.AddModule(new SpawnShapeModule(BuildShape(), new FloatRange(spdMin, spdMax),
                new XnaVec3(ConstantVelocityOffset, 0f), inheritOriginRotation: InheritOriginRotation));

            float sclMin = Math.Max(0.01f, Math.Min(ScaleMin, ScaleMax));
            float sclMax = Math.Max(sclMin, Math.Max(ScaleMin, ScaleMax));
            if (Use3DPose)
            {
                builder.AddModule(new InitPose3DModule(
                    scale: new FloatRange(sclMin, sclMax),
                    scaleMultiplier: new XnaVec3(ScaleMultiplier.X, ScaleMultiplier.Y, 1f),
                    randomRotation: RandomRotation,
                    angularVelocityMin: -AngularVel3D,
                    angularVelocityMax: AngularVel3D,
                    billboard: BillboardMode,
                    perspectiveFactor: Math.Max(0f, PerspectiveFactor)));
            }
            else
            {
                const float deg2Rad = MathF.PI / 180f;
                float rMin = Math.Min(RotationMinDeg, RotationMaxDeg) * deg2Rad;
                float rMax = Math.Max(RotationMinDeg, RotationMaxDeg) * deg2Rad;
                float avMin = Math.Min(AngularVelMin, AngularVelMax);
                float avMax = Math.Max(AngularVelMin, AngularVelMax);

                builder.AddModule(new InitPose2DModule(
                    scale: new FloatRange(sclMin, sclMax),
                    scaleMultiplier: ScaleMultiplier,
                    rotation: new FloatRange(rMin, rMax),
                    randomRotation: RandomRotation,
                    angularVelocity: new FloatRange(avMin, avMax)));
            }

            if (!HasPreservedRenderModule)
            {
                MaterialHandle effectiveMat = UsePreservedMaterial && PreservedMaterialHandle.IsValid ? PreservedMaterialHandle : material;
                XnaVec4? effectiveUv = UsePreservedMaterial ? PreservedUvRect : uvRectOverride;
                XnaVec4 c0 = ToXnaVec4(StartColorMin);
                XnaVec4? c1 = UseRandomStartColor ? ToXnaVec4(StartColorMax) : null;
                builder.AddModule(new InitQuadRenderModule(ResolveRenderTarget(), effectiveMat, BaseSize, c0, c1, effectiveUv,
                    PreservedSubLayer, PreservedSortOrder, PreservedPivot));
            }

            if (UseGravity)
                builder.AddModule(new InitGravityModule(Gravity));

            if (UseDrag)
                builder.AddModule(new InitDragModule(LinearDrag, AngularDrag));

            if (UseColorOverLife)
                builder.AddModule(new InitColorOverLifeModule(ToXnaVec4(EndColor), ColorEase));

            if (UseScaleOverLife)
                builder.AddModule(new InitScaleOverLifeModule(EndScale, ScaleEase));

            if (UseVelocityAlign && !Use3DPose)
                builder.AddModule(new InitVelocityAlignModule(VelocityAlignRotOffsetDeg * (MathF.PI / 180f), VelocityAlignStretch, Math.Max(0.01f, VelocityAlignMinSpeedSq)));

            if (UseFieldReceiver)
                builder.AddModule(new InitFieldReceiverModule(FieldMask, FieldForceScale));

            if (UseTileCollision)
                builder.AddModule(new InitTileCollisionModule(CollisionMode, CollisionRestitution, CollisionFriction, CollisionRadius, (byte)Math.Clamp(CollisionMaxBounces, 0, 255)));

            for (int i = 0; i < PreservedExtraModules.Count; i++)
                builder.AddModule(PreservedExtraModules[i]);

            return builder.Bake();
        }

        /// <summary>生成可直接粘贴至业务代码的 C# 构造代码片段。</summary>
        public string ExportCSharpCode()
        {
            int texIdx = Math.Clamp(TexturePresetIndex, 0, DebugParticleTextureCatalog.Presets.Length - 1);
            string texExpr = string.IsNullOrWhiteSpace(CustomTexturePath)
                ? DebugParticleTextureCatalog.Presets[texIdx].CodeExpression
                : $"ModContent.Request<Texture2D>(\"{CustomTexturePath.Trim()}\").Value";
            string blendExpr = AdditiveBlend ? "BlendState.Additive" : "BlendState.AlphaBlend";
            string targetExpr = RenderTargetIndex switch
            {
                0 => "BuiltInRenderTarget.AfterTiles",
                1 => "BuiltInRenderTarget.AfterProjectiles",
                _ => "BuiltInRenderTarget.AfterDust",
            };

            var sb = new StringBuilder(1024);
            if (IsStaticPreset && !string.IsNullOrEmpty(StaticSourceLabel))
                sb.AppendLine($"// 源自静态配置: {StaticSourceLabel}");
            if (UsePreservedMaterial && PreservedMaterialHandle.IsValid)
                sb.AppendLine("// 注意: 当前仍沿用原静态蓝图材质句柄，下方 mat 为参考示例");

            sb.AppendLine($"MaterialHandle mat = RenderManager.Materials.GetOrCreateInstancedMaterial({texExpr}, {blendExpr}, SamplerState.LinearClamp);");
            sb.AppendLine($"ParticleEmitter emitter = ParticleEmitter.Create(\"{Name}\")");
            sb.AppendLine($"    .WithSchedule(duration: {F(Duration)}, loop: {(Loop ? "true" : "false")}, startDelay: {F(StartDelay)}, maxParticlesPerTick: {MaxParticlesPerTick})");
            if (RateOverTime > 0f)
                sb.AppendLine($"    .WithRate({F(RateOverTime)})");
            if (EnableBurst)
                sb.AppendLine($"    .WithBurst({F(BurstTime)}, {Math.Min(BurstMin, BurstMax)}, {Math.Max(BurstMin, BurstMax)}, cycles: {Math.Max(1, BurstCycles)}, interval: {F(BurstInterval)})");
            sb.AppendLine($"    .AddModule(new InitLifeModule({F(Math.Min(LifeMin, LifeMax))}, {F(Math.Max(LifeMin, LifeMax))}))");
            sb.AppendLine($"    .AddModule(new SpawnShapeModule({FormatShapeCode()}, new FloatRange({F(Math.Min(SpeedMin, SpeedMax))}, {F(Math.Max(SpeedMin, SpeedMax))}), new Vector3({F(ConstantVelocityOffset.X)}, {F(ConstantVelocityOffset.Y)}, 0f), inheritOriginRotation: {(InheritOriginRotation ? "true" : "false")}))");

            if (Use3DPose)
            {
                sb.AppendLine($"    .AddModule(new InitPose3DModule(scale: new FloatRange({F(ScaleMin)}, {F(ScaleMax)}), scaleMultiplier: new Vector3({F(ScaleMultiplier.X)}, {F(ScaleMultiplier.Y)}, 1f), randomRotation: {(RandomRotation ? "true" : "false")}, angularVelocityMin: new Vector3({F(-AngularVel3D.X)}, {F(-AngularVel3D.Y)}, {F(-AngularVel3D.Z)}), angularVelocityMax: new Vector3({F(AngularVel3D.X)}, {F(AngularVel3D.Y)}, {F(AngularVel3D.Z)}), billboard: ParticleBillboardMode.{BillboardMode}, perspectiveFactor: {F(PerspectiveFactor)}))");
            }
            else
            {
                sb.AppendLine($"    .AddModule(new InitPose2DModule(scale: new FloatRange({F(ScaleMin)}, {F(ScaleMax)}), scaleMultiplier: new Vector2({F(ScaleMultiplier.X)}, {F(ScaleMultiplier.Y)}), randomRotation: {(RandomRotation ? "true" : "false")}, angularVelocity: new FloatRange({F(AngularVelMin)}, {F(AngularVelMax)})))");
            }

            if (!HasPreservedRenderModule)
            {
                string colorMaxArg = UseRandomStartColor ? $", {FormatVec4(StartColorMax)}" : string.Empty;
                sb.AppendLine($"    .AddModule(new InitQuadRenderModule({targetExpr}, mat, new Vector2({F(BaseSize.X)}, {F(BaseSize.Y)}), {FormatVec4(StartColorMin)}{colorMaxArg}))");
            }

            if (UseGravity)
                sb.AppendLine($"    .AddModule(new InitGravityModule(new Vector2({F(Gravity.X)}, {F(Gravity.Y)})))");
            if (UseDrag)
                sb.AppendLine($"    .AddModule(new InitDragModule({F(LinearDrag)}, {F(AngularDrag)}))");
            if (UseColorOverLife)
                sb.AppendLine($"    .AddModule(new InitColorOverLifeModule({FormatVec4(EndColor)}, EaseType.{ColorEase}))");
            if (UseScaleOverLife)
                sb.AppendLine($"    .AddModule(new InitScaleOverLifeModule({F(EndScale)}, EaseType.{ScaleEase}))");
            if (UseVelocityAlign && !Use3DPose)
                sb.AppendLine($"    .AddModule(new InitVelocityAlignModule({F(VelocityAlignRotOffsetDeg * (MathF.PI / 180f))}, {F(VelocityAlignStretch)}, {F(VelocityAlignMinSpeedSq)}))");
            if (UseFieldReceiver)
                sb.AppendLine($"    .AddModule(new InitFieldReceiverModule({FormatFieldMask(FieldMask)}, {F(FieldForceScale)}))");
            if (UseTileCollision)
                sb.AppendLine($"    .AddModule(new InitTileCollisionModule(ParticleTileCollisionMode.{CollisionMode}, {F(CollisionRestitution)}, {F(CollisionFriction)}, {F(CollisionRadius)}, {(byte)Math.Clamp(CollisionMaxBounces, 0, 255)}))");
            if (PreservedExtraModules.Count > 0)
                sb.AppendLine($"    // + {PreservedExtraModules.Count} 个原自定义模块保持不变");

            sb.AppendLine("    .Bake();");
            return sb.ToString();
        }

        private string FormatShapeCode() => ShapeKind switch
        {
            EmitterShapeKind.Circle => $"EmitterShape.Circle({F(ShapeRadius)}, emitFromEdge: {(EmitFromEdge ? "true" : "false")})",
            EmitterShapeKind.Ring => $"EmitterShape.Ring({F(Math.Min(ShapeInnerRadius, ShapeRadius))}, {F(Math.Max(ShapeInnerRadius, ShapeRadius))})",
            EmitterShapeKind.Box2D => $"EmitterShape.Box2D(new Vector2({F(BoxHalfExtents.X)}, {F(BoxHalfExtents.Y)}))",
            EmitterShapeKind.Sphere => $"EmitterShape.Sphere({F(ShapeRadius)}, emitFromSurface: {(EmitFromEdge ? "true" : "false")})",
            EmitterShapeKind.Cone2D => $"EmitterShape.Cone2D({F(ConeAngleRad)}, {F(ConeHalfSpreadDeg * (MathF.PI / 180f))}, {F(ConeBaseRadius)})",
            EmitterShapeKind.Line => $"EmitterShape.Line2D(new Vector2({F(LineStart.X)}, {F(LineStart.Y)}), new Vector2({F(LineEnd.X)}, {F(LineEnd.Y)}))",
            _ => "EmitterShape.Point()",
        };

        internal static string F(float v) => v.ToString("0.###", CultureInfo.InvariantCulture) + "f";

        internal static string FormatVec4(Vector4 v) => $"new Vector4({F(v.X)}, {F(v.Y)}, {F(v.Z)}, {F(v.W)})";

        internal static string FormatFieldMask(ParticleFieldMask mask)
        {
            if (mask == ParticleFieldMask.All) return "ParticleFieldMask.All";
            if (mask == ParticleFieldMask.None) return "ParticleFieldMask.None";
            var sb = new StringBuilder();
            void AppendFlag(ParticleFieldMask flag, string name)
            {
                if ((mask & flag) == 0) return;
                if (sb.Length > 0) sb.Append(" | ");
                sb.Append("ParticleFieldMask.").Append(name);
            }
            AppendFlag(ParticleFieldMask.Wind, nameof(ParticleFieldMask.Wind));
            AppendFlag(ParticleFieldMask.GravityWell, nameof(ParticleFieldMask.GravityWell));
            AppendFlag(ParticleFieldMask.Shockwave, nameof(ParticleFieldMask.Shockwave));
            AppendFlag(ParticleFieldMask.Vortex, nameof(ParticleFieldMask.Vortex));
            AppendFlag(ParticleFieldMask.Turbulence, nameof(ParticleFieldMask.Turbulence));
            AppendFlag(ParticleFieldMask.Magic, nameof(ParticleFieldMask.Magic));
            return sb.Length > 0 ? sb.ToString() : $"(ParticleFieldMask){(uint)mask}u";
        }

        private static XnaVec4 ToXnaVec4(Vector4 v) => new(v.X, v.Y, v.Z, v.W);
    }

    /// <summary>工作台中的单个可调试粒子力场实例（支持静态预设绑定、覆盖与撤销）。</summary>
    [NoJIT]
    internal sealed class DebugForceFieldEntry
    {
        public int UniqueId;
        public string Name;
        public bool Enabled = true;
        public StaticForceFieldAsset? StaticAsset;
        public string? StaticSourceLabel;
        public bool HasLocalEdits;
        public string? LastError;
        public ForceFieldData Data;
        public float DirectionAngleRad;
        public ForceFieldHandle ActiveHandle;

        public bool IsStaticPreset => StaticAsset.HasValue;

        public DebugForceFieldEntry(int uniqueId, string name, in ForceFieldData data, StaticForceFieldAsset? staticAsset = null)
        {
            UniqueId = uniqueId;
            Name = name;
            Data = data;
            StaticAsset = staticAsset;
            StaticSourceLabel = staticAsset?.SourcePath;
            DirectionAngleRad = data.Kind == ForceFieldKind.Directional
                ? MathF.Atan2(data.Direction.Y, data.Direction.X)
                : 0f;
        }

        public XnaVec2 Position2D
        {
            get => new(Data.Position.X, Data.Position.Y);
            set => Data.Position = new XnaVec3(value.X, value.Y, Data.Position.Z);
        }

        public XnaVec2 BoxHalfExtents2D
        {
            get => new(MathF.Max(8f, Data.BoxHalfExtents.X), MathF.Max(8f, Data.BoxHalfExtents.Y));
            set => Data.BoxHalfExtents = new XnaVec3(MathF.Max(8f, value.X), MathF.Max(8f, value.Y), Data.BoxHalfExtents.Z);
        }

        /// <summary>按力场类型快速创建默认调参预设。</summary>
        public static DebugForceFieldEntry CreatePreset(int id, ForceFieldKind kind, XnaVec2 pos, int serial)
        {
            ForceFieldData data = kind switch
            {
                ForceFieldKind.Directional => ForceFieldData.Directional2D(new XnaVec2(1f, 0f), strength: 900f, position: pos, radius: 260f),
                ForceFieldKind.PointRadial => ForceFieldData.PointRadial2D(pos, strength: 1600f, radius: 320f, minDistance: 24f),
                ForceFieldKind.Vortex => ForceFieldData.Vortex2D(pos, swirlStrength: 1400f, inwardStrength: 450f, radius: 320f, minDistance: 24f),
                _ => ForceFieldData.Turbulence(strength: 1100f, frequency: 0.018f, position: new XnaVec3(pos, 0f), radius: 320f),
            };
            data.BoxHalfExtents = new XnaVec3(220f, 100f, 0f);
            string label = kind switch
            {
                ForceFieldKind.Directional => $"Wind_{serial}",
                ForceFieldKind.PointRadial => $"Radial_{serial}",
                ForceFieldKind.Vortex => $"Vortex_{serial}",
                _ => $"Turbulence_{serial}",
            };
            return new DebugForceFieldEntry(id, label, in data);
        }

        public DebugForceFieldEntry CloneWith(int newId, string newName, XnaVec2 newPos)
        {
            ForceFieldData copyData = Data;
            copyData.Position = new XnaVec3(newPos.X, newPos.Y, Data.Position.Z);
            return new DebugForceFieldEntry(newId, newName, in copyData, staticAsset: null)
            {
                Enabled = Enabled,
                DirectionAngleRad = DirectionAngleRad,
            };
        }

        /// <summary>从指定 <see cref="ForceFieldData"/> 重置非位置参数（保留当前调试摆放坐标）。</summary>
        public void ApplyDataKeepingDebugPos(in ForceFieldData source)
        {
            XnaVec2 keepPos = Position2D;
            Data = source;
            Position2D = keepPos;
            if (Data.BoxHalfExtents.X <= 0f || Data.BoxHalfExtents.Y <= 0f)
                Data.BoxHalfExtents = new XnaVec3(220f, 100f, Data.BoxHalfExtents.Z);
            DirectionAngleRad = Data.Kind == ForceFieldKind.Directional ? MathF.Atan2(Data.Direction.Y, Data.Direction.X) : 0f;
            HasLocalEdits = false;
            LastError = null;
        }

        /// <summary>同步 2D 方向角至 <see cref="ForceFieldData.Direction"/>（仅定向风场生效）。</summary>
        public void SyncDirectionFromAngle()
        {
            if (Data.Kind == ForceFieldKind.Directional)
            {
                (float sinA, float cosA) = MathF.SinCos(DirectionAngleRad);
                Data.Direction = new XnaVec3(cosA, sinA, 0f);
            }
        }

        /// <summary>生成可直接粘贴至业务代码的 <see cref="ForceFieldData"/> C# 构造片段。</summary>
        public string ExportCSharpCode()
        {
            string F(float v) => DebugEmitterEntry.F(v);
            string mask = DebugEmitterEntry.FormatFieldMask(Data.Mask);
            string pos = $"new Vector2({F(Data.Position.X)}, {F(Data.Position.Y)})";
            string falloff = $"ForceFieldFalloff.{Data.Falloff}";

            string baseExpr = Data.Kind switch
            {
                ForceFieldKind.Directional => $"ForceFieldData.Directional2D(new Vector2({F(Data.Direction.X)}, {F(Data.Direction.Y)}), strength: {F(Data.Strength)}, mask: {mask}, position: {pos}, radius: {F(Data.Radius)}, falloff: {falloff})",
                ForceFieldKind.PointRadial => $"ForceFieldData.PointRadial2D({pos}, strength: {F(Data.Strength)}, radius: {F(Data.Radius)}, minDistance: {F(Data.MinDistance)}, falloff: {falloff}, mask: {mask})",
                ForceFieldKind.Vortex => $"ForceFieldData.Vortex2D({pos}, swirlStrength: {F(Data.Strength)}, inwardStrength: {F(Data.InwardStrength)}, radius: {F(Data.Radius)}, minDistance: {F(Data.MinDistance)}, falloff: {falloff}, mask: {mask})",
                _ => $"ForceFieldData.Turbulence(strength: {F(Data.Strength)}, frequency: {F(Data.Frequency)}, position: new Vector3({F(Data.Position.X)}, {F(Data.Position.Y)}, 0f), radius: {F(Data.Radius)}, falloff: {falloff}, mask: {mask})",
            };

            if (Data.Shape == ForceFieldShape.Box)
                baseExpr += $"\n    .WithBox2D(new Vector2({F(Data.BoxHalfExtents.X)}, {F(Data.BoxHalfExtents.Y)}), rotationRad: {F(Data.BoxRotation2D)})";

            string header = !string.IsNullOrEmpty(StaticSourceLabel) ? $"// 源自静态配置: {StaticSourceLabel}\n" : string.Empty;
            return $"{header}ForceFieldData field = {baseExpr};\nForceFieldHandle handle = ParticleManager.AddGlobalForceField(in field);";
        }
    }
}
#endif
