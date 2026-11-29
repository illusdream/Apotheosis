#if DEBUG
#nullable enable

using System;
using System.Numerics;
using Apotheosis.Runtime.Particles.Components;
using Apotheosis.Runtime.Particles.Emitters;
using Apotheosis.Runtime.Particles.Emitters.Modules;
using Apotheosis.Runtime.Particles.Emitters.SpawnRules;
using Apotheosis.Runtime.Rendering;
using Apotheosis.Runtime.Rendering.Materials;
using Apotheosis.Runtime.Rendering.Targets;
using Microsoft.Xna.Framework.Graphics;
using Terraria.ModLoader;
using XnaVec2 = Microsoft.Xna.Framework.Vector2;
using XnaVec3 = Microsoft.Xna.Framework.Vector3;

namespace Apotheosis.DebugTool.Panels.Particles
{
    /// <summary>静态 <see cref="ParticleEmitter"/> 反解析器：将已烘焙蓝图的规则与模块栈还原为可编辑工作台配方，并保留自定义模块与原始材质。</summary>
    [NoJIT]
    internal static class StaticParticleDecompiler
    {
        /// <summary>从原始静态 <see cref="ParticleEmitter"/> 解析并填充 <see cref="DebugEmitterEntry"/> 的全部可编辑参数。</summary>
        public static void PopulateFromEmitter(DebugEmitterEntry entry, ParticleEmitter source)
        {
            // 基础调度参数
            entry.Duration = Math.Max(0.05f, source.Duration > 0f ? source.Duration : 1f);
            entry.Loop = source.Loop;
            entry.StartDelay = source.StartDelay;
            entry.MaxParticlesPerTick = source.MaxParticlesPerTick > 0 ? source.MaxParticlesPerTick : 2048;
            entry.MaxStoreParticles = source.MaxStoreParticles;

            // 重置可选模块开关与保留列表，确保按原蓝图精确还原
            entry.RateOverTime = 0f;
            entry.EnableBurst = false;
            entry.BurstTime = 0f;
            entry.BurstMin = 30;
            entry.BurstMax = 30;
            entry.BurstCycles = 1;
            entry.BurstInterval = 0f;

            entry.UseGravity = false;
            entry.UseDrag = false;
            entry.UseColorOverLife = false;
            entry.UseScaleOverLife = false;
            entry.UseVelocityAlign = false;
            entry.UseFieldReceiver = false;
            entry.UseTileCollision = false;
            entry.Use3DPose = false;

            entry.PreservedExtraRules.Clear();
            entry.PreservedExtraModules.Clear();
            entry.PreservedMaterialHandle = MaterialHandle.Invalid;
            entry.UsePreservedMaterial = false;
            entry.PreservedUvRect = null;
            entry.PreservedCustomTarget = null;
            entry.PreservedSubLayer = 0;
            entry.PreservedSortOrder = 0;
            entry.PreservedPivot = XnaVec2.Zero;

            // 1. 解析生成规则
            IParticleSpawnRule[] rules = source.DebugRules;
            bool parsedRate = false;
            bool parsedBurst = false;
            for (int i = 0; i < rules.Length; i++)
            {
                IParticleSpawnRule rule = rules[i];
                if (rule is SpawnRateRule rateRule && !parsedRate)
                {
                    entry.RateOverTime = rateRule.RateOverTime;
                    parsedRate = true;
                }
                else if (rule is SpawnBurstRule burstRule && !parsedBurst)
                {
                    entry.EnableBurst = true;
                    entry.BurstTime = burstRule.Burst.Time;
                    entry.BurstMin = burstRule.Burst.MinCount;
                    entry.BurstMax = burstRule.Burst.MaxCount;
                    entry.BurstCycles = burstRule.Burst.Cycles;
                    entry.BurstInterval = burstRule.Burst.Interval;
                    parsedBurst = true;
                }
                else
                {
                    entry.PreservedExtraRules.Add(rule);
                }
            }

            // 2. 解析初始化模块栈
            IParticleSpawnModule[] modules = source.DebugModules;
            for (int i = 0; i < modules.Length; i++)
            {
                switch (modules[i])
                {
                    case InitLifeModule life:
                        entry.LifeMin = life.Lifetime.Min;
                        entry.LifeMax = life.Lifetime.Max;
                        break;

                    case SpawnShapeModule shapeMod:
                        ParseShapeModule(entry, shapeMod);
                        break;

                    case InitPose2DModule pose2D:
                        entry.Use3DPose = false;
                        entry.ScaleMin = pose2D.Scale.Min;
                        entry.ScaleMax = pose2D.Scale.Max;
                        entry.ScaleMultiplier = pose2D.ScaleMultiplier;
                        entry.RandomRotation = pose2D.RandomRotation;
                        entry.RotationMinDeg = pose2D.Rotation.Min * (180f / MathF.PI);
                        entry.RotationMaxDeg = pose2D.Rotation.Max * (180f / MathF.PI);
                        entry.AngularVelMin = pose2D.AngularVelocity.Min;
                        entry.AngularVelMax = pose2D.AngularVelocity.Max;
                        break;

                    case InitPose3DModule pose3D:
                        entry.Use3DPose = true;
                        entry.ScaleMin = pose3D.Scale.Min;
                        entry.ScaleMax = pose3D.Scale.Max;
                        entry.ScaleMultiplier = new XnaVec2(pose3D.ScaleMultiplier.X, pose3D.ScaleMultiplier.Y);
                        entry.RandomRotation = pose3D.RandomRotation;
                        entry.BillboardMode = pose3D.Billboard;
                        entry.PerspectiveFactor = pose3D.PerspectiveFactor;
                        entry.AngularVel3D = new XnaVec3(
                            MathF.Max(MathF.Abs(pose3D.AngularVelocityMin.X), MathF.Abs(pose3D.AngularVelocityMax.X)),
                            MathF.Max(MathF.Abs(pose3D.AngularVelocityMin.Y), MathF.Abs(pose3D.AngularVelocityMax.Y)),
                            MathF.Max(MathF.Abs(pose3D.AngularVelocityMin.Z), MathF.Abs(pose3D.AngularVelocityMax.Z)));
                        break;

                    case InitQuadRenderModule quad:
                        ParseQuadRenderModule(entry, quad);
                        break;

                    case InitGravityModule grav:
                        entry.UseGravity = true;
                        entry.Gravity = new XnaVec2(grav.Gravity.Acceleration.X, grav.Gravity.Acceleration.Y);
                        break;

                    case InitDragModule drag:
                        entry.UseDrag = true;
                        entry.LinearDrag = drag.Drag.LinearDrag;
                        entry.AngularDrag = drag.Drag.AngularDrag;
                        break;

                    case InitColorOverLifeModule colLife:
                        entry.UseColorOverLife = true;
                        entry.EndColor = new Vector4(colLife.EndColor.X, colLife.EndColor.Y, colLife.EndColor.Z, colLife.EndColor.W);
                        entry.ColorEase = colLife.Ease;
                        break;

                    case InitScaleOverLifeModule sclLife:
                        entry.UseScaleOverLife = true;
                        entry.EndScale = sclLife.EndScale.X;
                        entry.ScaleEase = sclLife.Ease;
                        break;

                    case InitVelocityAlignModule velAlign:
                        entry.UseVelocityAlign = true;
                        entry.VelocityAlignRotOffsetDeg = velAlign.VelocityAlign.RotationOffset * (180f / MathF.PI);
                        entry.VelocityAlignStretch = velAlign.VelocityAlign.LengthStretchFactor;
                        entry.VelocityAlignMinSpeedSq = velAlign.VelocityAlign.MinSpeedSq;
                        break;

                    case InitFieldReceiverModule fieldRec:
                        entry.UseFieldReceiver = true;
                        entry.FieldMask = fieldRec.FieldReceiver.Mask;
                        entry.FieldForceScale = fieldRec.FieldReceiver.ForceScale;
                        break;

                    case InitTileCollisionModule tileCol:
                        entry.UseTileCollision = true;
                        entry.CollisionMode = tileCol.TileCollision.Mode;
                        entry.CollisionRestitution = tileCol.TileCollision.Restitution;
                        entry.CollisionFriction = tileCol.TileCollision.Friction;
                        entry.CollisionRadius = tileCol.TileCollision.Radius;
                        entry.CollisionMaxBounces = tileCol.TileCollision.MaxBounces;
                        break;

                    default:
                        // 保留未内置编辑的扩展模块（如 InitSheetAnimModule / CustomSpawnModule / 玩法自定义模块）
                        entry.PreservedExtraModules.Add(modules[i]);
                        break;
                }
            }

            entry.HasLocalEdits = false;
            entry.NeedsRebuild = true;
            entry.LastError = null;
        }

        private static void ParseShapeModule(DebugEmitterEntry entry, SpawnShapeModule mod)
        {
            EmitterShape shape = mod.Shape;
            entry.ShapeKind = shape.Kind switch
            {
                EmitterShapeKind.Box3D => EmitterShapeKind.Box2D,
                EmitterShapeKind.Cone3D => EmitterShapeKind.Cone2D,
                _ => shape.Kind,
            };

            switch (shape.Kind)
            {
                case EmitterShapeKind.Circle:
                case EmitterShapeKind.Sphere:
                    entry.ShapeRadius = shape.Radius;
                    entry.EmitFromEdge = shape.EmitFromEdge;
                    break;

                case EmitterShapeKind.Ring:
                    entry.ShapeInnerRadius = shape.SecondaryParam;
                    entry.ShapeRadius = shape.Radius;
                    break;

                case EmitterShapeKind.Box2D:
                case EmitterShapeKind.Box3D:
                    entry.BoxHalfExtents = new XnaVec2(MathF.Max(4f, shape.VectorParam.X), MathF.Max(4f, shape.VectorParam.Y));
                    break;

                case EmitterShapeKind.Cone2D:
                    entry.ConeAngleRad = shape.SecondaryParam;
                    entry.ConeHalfSpreadDeg = shape.HalfSpreadRad * (180f / MathF.PI);
                    entry.ConeBaseRadius = shape.Radius;
                    break;

                case EmitterShapeKind.Cone3D:
                    entry.ConeAngleRad = MathF.Atan2(shape.VectorParam.Y, shape.VectorParam.X);
                    entry.ConeHalfSpreadDeg = shape.HalfSpreadRad * (180f / MathF.PI);
                    entry.ConeBaseRadius = shape.Radius;
                    break;

                case EmitterShapeKind.Line:
                    entry.LineStart = new XnaVec2(shape.Offset.X, shape.Offset.Y);
                    entry.LineEnd = new XnaVec2(shape.VectorParam.X, shape.VectorParam.Y);
                    break;
            }

            entry.SpeedMin = mod.Speed.Min;
            entry.SpeedMax = mod.Speed.Max;
            entry.ConstantVelocityOffset = new XnaVec2(mod.ConstantVelocityOffset.X, mod.ConstantVelocityOffset.Y);
            entry.InheritOriginRotation = mod.InheritOriginRotation;
        }

        private static void ParseQuadRenderModule(DebugEmitterEntry entry, InitQuadRenderModule quad)
        {
            if (quad.Target == BuiltInRenderTarget.AfterTiles)
                entry.RenderTargetIndex = 0;
            else if (quad.Target == BuiltInRenderTarget.AfterProjectiles)
                entry.RenderTargetIndex = 1;
            else if (quad.Target == BuiltInRenderTarget.AfterDust)
                entry.RenderTargetIndex = 2;
            else
            {
                entry.RenderTargetIndex = 2;
                entry.PreservedCustomTarget = quad.Target;
            }

            entry.BaseSize = quad.BaseSize;
            entry.StartColorMin = new Vector4(quad.StartColor.X, quad.StartColor.Y, quad.StartColor.Z, quad.StartColor.W);
            entry.UseRandomStartColor = quad.StartColorMax.HasValue;
            if (quad.StartColorMax is { } cMax)
                entry.StartColorMax = new Vector4(cMax.X, cMax.Y, cMax.Z, cMax.W);

            entry.PreservedMaterialHandle = quad.Material;
            entry.UsePreservedMaterial = quad.Material.IsValid;
            entry.PreservedUvRect = quad.UvRect;
            entry.PreservedSubLayer = quad.SubLayer;
            entry.PreservedSortOrder = quad.SortOrder;
            entry.PreservedPivot = quad.Pivot;

            // 尝试从受管材质反推混合模式与内置贴图预设，便于用户在 UI 中直观查看与修改
            if (quad.Material.IsValid && RenderManager.Materials.TryGet(quad.Material, out ManagedMaterial? mat))
            {
                entry.AdditiveBlend = ReferenceEquals(mat.BlendState, BlendState.Additive);
                Texture? primaryTex = mat.TryGetDebugPrimaryTexture();
                if (primaryTex is Texture2D tex2D)
                {
                    for (int i = 0; i < DebugParticleTextureCatalog.Presets.Length; i++)
                    {
                        var asset = DebugParticleTextureCatalog.Presets[i].Getter();
                        if (asset.IsLoaded && ReferenceEquals(asset.Value, tex2D))
                        {
                            entry.TexturePresetIndex = i;
                            break;
                        }
                    }
                }
            }
        }
    }
}
#endif
