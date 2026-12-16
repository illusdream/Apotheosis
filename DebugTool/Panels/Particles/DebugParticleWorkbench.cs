#if DEBUG
#nullable enable

using System;
using System.Collections.Generic;
using System.Numerics;
using Apotheosis.DebugTool.Handles;
using Apotheosis.DebugTool.Theme;
using Apotheosis.Runtime.Foundation.Transform;
using Apotheosis.Runtime.Particles;
using Apotheosis.Runtime.Particles.Core;
using Apotheosis.Runtime.Particles.Emitters;
using Apotheosis.Runtime.Particles.Fields;
using Apotheosis.Runtime.Rendering;
using Apotheosis.Runtime.Rendering.Materials;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.ModLoader;
using XnaQuat = Microsoft.Xna.Framework.Quaternion;
using XnaVec2 = Microsoft.Xna.Framework.Vector2;
using XnaVec3 = Microsoft.Xna.Framework.Vector3;
using XnaVec4 = Microsoft.Xna.Framework.Vector4;

namespace Apotheosis.DebugTool.Panels.Particles
{
    /// <summary>粒子原型与力场快速调试工作台核心控制器：负责实例列表管理、静态资产反解析/覆盖/撤销、热更新与世界手柄交互。</summary>
    [NoJIT]
    internal sealed class DebugParticleWorkbench
    {
        private readonly object _lock = new();
        private readonly List<DebugEmitterEntry> _emitters = new();
        private readonly List<DebugForceFieldEntry> _fields = new();

        private int _nextId = 1;
        private int _emitterSerial = 1;
        private int _fieldSerial = 1;
        private int _cachedMaterialEpoch = -1;
        private volatile bool _unloaded;

        public StaticParticleCatalog Catalog { get; } = new();
        public StaticOverrideRegistry Overrides { get; } = new();
        public int SelectedEmitterId { get; set; }
        public int SelectedFieldId { get; set; }
        public int EmitterCount { get { lock (_lock) return _emitters.Count; } }
        public int ForceFieldCount { get { lock (_lock) return _fields.Count; } }

        internal object SyncRoot => _lock;
        internal List<DebugEmitterEntry> EmittersUnsafe => _emitters;
        internal List<DebugForceFieldEntry> FieldsUnsafe => _fields;

        /// <summary>返回当前默认放置坐标（优先本地玩家偏上方，避免遮挡角色本体）。</summary>
        public static XnaVec2 GetDefaultSpawnWorldPos()
        {
            if (Main.LocalPlayer is { active: true } player)
                return player.Center + new XnaVec2(0f, -64f);
            return Main.screenPosition + new XnaVec2(Main.screenWidth * 0.5f, Main.screenHeight * 0.5f);
        }

        // ==================== 发射器 CRUD 与静态覆盖/撤销 ====================

        public DebugEmitterEntry AddCustomEmitter(XnaVec2? worldPos = null)
        {
            lock (_lock)
            {
                int id = _nextId++;
                int serial = _emitterSerial++;
                XnaVec2 pos = worldPos ?? GetDefaultSpawnWorldPos() + new XnaVec2(((serial - 1) % 4) * 32f, 0f);
                var entry = new DebugEmitterEntry(id, $"Emitter_{serial}", pos);
                _emitters.Add(entry);
                SelectedEmitterId = id;
                return entry;
            }
        }

        public DebugEmitterEntry AddStaticEmitter(StaticEmitterAsset asset, XnaVec2? worldPos = null)
        {
            lock (_lock)
            {
                int id = _nextId++;
                int serial = _emitterSerial++;
                XnaVec2 pos = worldPos ?? GetDefaultSpawnWorldPos();
                string name = string.IsNullOrWhiteSpace(asset.Emitter.Name) ? $"Static_{serial}" : asset.Emitter.Name;
                var entry = new DebugEmitterEntry(id, name, pos)
                {
                    IsStaticPreset = true,
                    StaticEmitter = asset.Emitter,
                    StaticSourceLabel = asset.SourcePath,
                    NeedsInstanceRecreate = true,
                };
                // 反解析当前生效版本（若已存在覆盖则延续覆盖后的参数，点击“还原原参数”可随时回到原静态定义）
                StaticParticleDecompiler.PopulateFromEmitter(entry, asset.Emitter.EffectiveBlueprint);
                _emitters.Add(entry);
                SelectedEmitterId = id;
                return entry;
            }
        }

        /// <summary>将工作台内编辑好的静态发射器配方直接烘焙并热覆盖到原静态 <see cref="ParticleEmitter"/>。</summary>
        public bool ApplyStaticEmitterOverrideLocked(DebugEmitterEntry entry)
        {
            if (!entry.IsStaticPreset || entry.StaticEmitter is null)
                return false;

            ParticleEmitter? built = ResolveBlueprint(entry);
            if (built is null)
                return false;

            Overrides.ApplyEmitterOverride(entry.StaticEmitter, built);
            entry.HasLocalEdits = false;
            entry.NeedsRebuild = true;
            return true;
        }

        /// <summary>撤销原静态 <see cref="ParticleEmitter"/> 的运行时覆盖，并同步将工作台参数还原至原始定义。</summary>
        public bool RevertStaticEmitterOverrideLocked(DebugEmitterEntry entry)
        {
            if (!entry.IsStaticPreset || entry.StaticEmitter is null)
                return false;

            Overrides.RevertEmitterOverride(entry.StaticEmitter);
            StaticParticleDecompiler.PopulateFromEmitter(entry, entry.StaticEmitter);
            return true;
        }

        /// <summary>仅将工作台编辑区参数重新从原静态定义反解析还原（不改动其他覆盖）。</summary>
        public void ResetStaticEmitterParamsLocked(DebugEmitterEntry entry)
        {
            if (!entry.IsStaticPreset || entry.StaticEmitter is null)
                return;

            StaticParticleDecompiler.PopulateFromEmitter(entry, entry.StaticEmitter);
            entry.HasLocalEdits = Overrides.IsEmitterOverridden(entry.StaticEmitter);
        }

        public DebugEmitterEntry DuplicateEmitterLocked(DebugEmitterEntry source)
        {
            int id = _nextId++;
            int serial = _emitterSerial++;
            DebugEmitterEntry copy = source.CloneWith(id, $"{source.Name}_{serial}", source.Position + new XnaVec2(48f, 0f));
            _emitters.Add(copy);
            SelectedEmitterId = id;
            return copy;
        }

        public void RemoveEmitterLocked(DebugEmitterEntry entry)
        {
            DestroyEmitterHandles(entry, ParticleHostLostPolicy.ClearImmediate);
            _emitters.Remove(entry);
            if (SelectedEmitterId == entry.UniqueId)
                SelectedEmitterId = _emitters.Count > 0 ? _emitters[^1].UniqueId : 0;
        }

        public void TriggerBurstLocked(DebugEmitterEntry entry)
        {
            int count = Math.Clamp(entry.ManualBurstCount, 1, 5000);
            if (entry.MainEmitterHandle.IsValid)
                ParticleManager.TriggerEmitterBurst(entry.MainEmitterHandle, count);
            if (entry.BloomEmitterHandle.IsValid)
                ParticleManager.TriggerEmitterBurst(entry.BloomEmitterHandle, count);
        }

        // ==================== 力场 CRUD 与静态覆盖/撤销 ====================

        public DebugForceFieldEntry AddForceFieldPreset(ForceFieldKind kind, XnaVec2? worldPos = null)
        {
            lock (_lock)
            {
                int id = _nextId++;
                int serial = _fieldSerial++;
                XnaVec2 pos = worldPos ?? GetDefaultSpawnWorldPos() + new XnaVec2(96f, 0f);
                DebugForceFieldEntry entry = DebugForceFieldEntry.CreatePreset(id, kind, pos, serial);
                _fields.Add(entry);
                SelectedFieldId = id;
                return entry;
            }
        }

        public DebugForceFieldEntry AddStaticForceField(StaticForceFieldAsset asset, XnaVec2? worldPos = null)
        {
            lock (_lock)
            {
                int id = _nextId++;
                int serial = _fieldSerial++;
                asset.TryReadCurrent(out ForceFieldData data);
                XnaVec2 pos = worldPos ?? GetDefaultSpawnWorldPos() + new XnaVec2(96f, 0f);
                data.Position = new XnaVec3(pos.X, pos.Y, data.Position.Z);
                if (data.BoxHalfExtents.X <= 0f || data.BoxHalfExtents.Y <= 0f)
                    data.BoxHalfExtents = new XnaVec3(220f, 100f, data.BoxHalfExtents.Z);

                var entry = new DebugForceFieldEntry(id, $"{asset.SourcePath}_{serial}", in data, asset);
                _fields.Add(entry);
                SelectedFieldId = id;
                return entry;
            }
        }

        /// <summary>将当前编辑好的力场参数直接写回对应的可写静态 <see cref="ForceFieldData"/> 成员。</summary>
        public bool ApplyStaticFieldOverrideLocked(DebugForceFieldEntry entry)
        {
            if (entry.StaticAsset is not { } asset)
                return false;

            entry.SyncDirectionFromAngle();
            if (!Overrides.ApplyForceFieldOverride(in asset, in entry.Data, out string? error))
            {
                entry.LastError = error;
                return false;
            }

            entry.LastError = null;
            entry.HasLocalEdits = false;
            return true;
        }

        /// <summary>撤销静态 <see cref="ForceFieldData"/> 覆盖并同步将工作台参数还原至原始快照。</summary>
        public bool RevertStaticFieldOverrideLocked(DebugForceFieldEntry entry)
        {
            if (entry.StaticAsset is not { } asset)
                return false;

            Overrides.RevertForceFieldOverride(in asset, out ForceFieldData original, out string? error);
            entry.ApplyDataKeepingDebugPos(in original);
            entry.LastError = error;
            return error is null;
        }

        /// <summary>仅将工作台编辑区力场参数还原至原始快照。</summary>
        public void ResetStaticFieldParamsLocked(DebugForceFieldEntry entry)
        {
            if (entry.StaticAsset is not { } asset)
                return;

            Overrides.TryGetOriginalForceField(in asset, out ForceFieldData original);
            entry.ApplyDataKeepingDebugPos(in original);
            entry.HasLocalEdits = Overrides.IsForceFieldOverridden(asset.SourcePath);
        }

        public DebugForceFieldEntry DuplicateFieldLocked(DebugForceFieldEntry source)
        {
            int id = _nextId++;
            int serial = _fieldSerial++;
            DebugForceFieldEntry copy = source.CloneWith(id, $"{source.Name}_{serial}", source.Position2D + new XnaVec2(48f, 0f));
            _fields.Add(copy);
            SelectedFieldId = id;
            return copy;
        }

        public void RemoveFieldLocked(DebugForceFieldEntry entry)
        {
            RemoveFieldHandle(entry);
            _fields.Remove(entry);
            if (SelectedFieldId == entry.UniqueId)
                SelectedFieldId = _fields.Count > 0 ? _fields[^1].UniqueId : 0;
        }

        /// <summary>一键撤销全部已激活的静态粒子与力场运行时覆盖，并同步还原工作台内对应的静态条目。</summary>
        public void RevertAllStaticOverridesLocked()
        {
            Overrides.RevertAll();

            for (int i = 0; i < _emitters.Count; i++)
            {
                DebugEmitterEntry e = _emitters[i];
                if (e.IsStaticPreset && e.StaticEmitter is not null)
                    StaticParticleDecompiler.PopulateFromEmitter(e, e.StaticEmitter);
            }

            for (int i = 0; i < _fields.Count; i++)
            {
                DebugForceFieldEntry f = _fields[i];
                if (f.StaticAsset is { } asset)
                {
                    asset.TryReadCurrent(out ForceFieldData original);
                    f.ApplyDataKeepingDebugPos(in original);
                }
            }
        }

        public void ClearAllLocked()
        {
            for (int i = 0; i < _emitters.Count; i++)
                DestroyEmitterHandles(_emitters[i], ParticleHostLostPolicy.ClearImmediate);
            _emitters.Clear();
            SelectedEmitterId = 0;

            for (int i = 0; i < _fields.Count; i++)
                RemoveFieldHandle(_fields[i]);
            _fields.Clear();
            SelectedFieldId = 0;
        }

        // ==================== 每帧运行时同步 ====================

        public void OnUpdate()
        {
            if (_unloaded || Main.dedServ || RenderManager.IsUnloading)
                return;

            lock (_lock)
            {
                if (_unloaded)
                    return;

                if (Main.gameMenu || !ParticleManager.IsAvailable)
                {
                    ResetRuntimeHandlesOnlyLocked();
                    return;
                }

                int epoch = RenderManager.Materials.Epoch;
                bool epochChanged = _cachedMaterialEpoch != epoch;
                if (epochChanged)
                    _cachedMaterialEpoch = epoch;

                for (int i = 0; i < _emitters.Count; i++)
                    SyncEmitterLocked(_emitters[i], epochChanged);

                for (int i = 0; i < _fields.Count; i++)
                    SyncForceFieldLocked(_fields[i]);
            }
        }

        // ==================== 世界空间可拖拽手柄渲染 ====================

        public void OnDrawHandles(DebugHandleContext ctx)
        {
            if (_unloaded || Main.dedServ || Main.gameMenu)
                return;

            lock (_lock)
            {
                if (_unloaded)
                    return;

                for (int i = 0; i < _fields.Count; i++)
                    DrawForceFieldHandleLocked(ctx, _fields[i]);

                for (int i = 0; i < _emitters.Count; i++)
                    DrawEmitterHandleLocked(ctx, _emitters[i]);
            }
        }

        public void OnWorldUnload()
        {
            lock (_lock)
            {
                for (int i = 0; i < _emitters.Count; i++)
                    DestroyEmitterHandles(_emitters[i], ParticleHostLostPolicy.ClearImmediate);

                for (int i = 0; i < _fields.Count; i++)
                    RemoveFieldHandle(_fields[i]);
            }
        }

        public void OnUnload()
        {
            lock (_lock)
            {
                _unloaded = true;
                Overrides.RevertAll();
                ClearAllLocked();
                _cachedMaterialEpoch = -1;
            }
        }

        // ==================== 内部同步细节 ====================

        private void SyncEmitterLocked(DebugEmitterEntry entry, bool materialEpochChanged)
        {
            if (materialEpochChanged)
            {
                // 材质代际切换时同步刷新未本地改动的静态预设（使自定义渲染模块持有的 MaterialHandle 随新代际更新）
                if (entry.IsStaticPreset && entry.StaticEmitter is not null && entry.HasPreservedRenderModule && !entry.HasLocalEdits)
                    StaticParticleDecompiler.PopulateFromEmitter(entry, entry.StaticEmitter.EffectiveBlueprint);
                entry.NeedsRebuild = true;
            }

            bool mainDead = !ParticleManager.IsInstanceAlive(entry.MainInstanceHandle);
            bool bloomMismatch = entry.EmitToBloomMask
                ? !ParticleManager.IsInstanceAlive(entry.BloomInstanceHandle)
                : entry.BloomInstanceHandle.IsValid;

            if (entry.NeedsInstanceRecreate || mainDead || bloomMismatch)
            {
                DestroyEmitterHandles(entry, ParticleHostLostPolicy.ClearImmediate);

                var cfg = new ParticleInstanceConfig
                {
                    Origin = CreateLiveOriginBinding(entry),
                    SimulationSpace = entry.SimulationSpace,
                    HostLostPolicy = ParticleHostLostPolicy.StopAndFade,
                    TimeScale = entry.TimeScale,
                };

                entry.MainInstanceHandle = ParticleManager.CreateInstance(in cfg);
                if (entry.EmitToBloomMask)
                {
                    var bloomCfg = cfg;
                    bloomCfg.TargetOverride = RenderManager.PostProcess.BloomMask;
                    entry.BloomInstanceHandle = ParticleManager.CreateInstance(in bloomCfg);
                }

                entry.NeedsInstanceRecreate = false;
                entry.NeedsRebuild = true;
                entry.AppliedTimeScale = entry.TimeScale;
            }

            if (entry.NeedsRebuild)
            {
                ParticleEmitter? blueprint = ResolveBlueprint(entry);
                if (blueprint is not null)
                {
                    ParticleManager.ClearEmitters(entry.MainInstanceHandle);
                    entry.MainEmitterHandle = ParticleManager.AttachEmitter(entry.MainInstanceHandle, blueprint, autoStopWhenComplete: false);

                    if (entry.BloomInstanceHandle.IsValid)
                    {
                        ParticleManager.ClearEmitters(entry.BloomInstanceHandle);
                        entry.BloomEmitterHandle = ParticleManager.AttachEmitter(entry.BloomInstanceHandle, blueprint, autoStopWhenComplete: false);
                    }
                    else
                    {
                        entry.BloomEmitterHandle = ParticleEmitterHandle.Invalid;
                    }

                    entry.NeedsRebuild = false;
                    entry.AppliedEnabled = true;
                    entry.AppliedRateScale = 1f;
                }
            }

            if (entry.MainEmitterHandle.IsValid)
            {
                if (entry.AppliedEnabled != entry.Enabled)
                {
                    entry.AppliedEnabled = entry.Enabled;
                    ParticleManager.SetEmitterEnabled(entry.MainEmitterHandle, entry.Enabled);
                    if (entry.BloomEmitterHandle.IsValid)
                        ParticleManager.SetEmitterEnabled(entry.BloomEmitterHandle, entry.Enabled);
                }

                if (MathF.Abs(entry.AppliedRateScale - entry.RateScale) > 1e-3f)
                {
                    entry.AppliedRateScale = entry.RateScale;
                    ParticleManager.SetEmitterRateScale(entry.MainEmitterHandle, entry.RateScale);
                    if (entry.BloomEmitterHandle.IsValid)
                        ParticleManager.SetEmitterRateScale(entry.BloomEmitterHandle, entry.RateScale);
                }
            }

            if (MathF.Abs(entry.AppliedTimeScale - entry.TimeScale) > 1e-3f)
            {
                entry.AppliedTimeScale = entry.TimeScale;
                if (entry.MainInstanceHandle.IsValid)
                    ParticleManager.SetInstanceTimeScale(entry.MainInstanceHandle, entry.TimeScale);
                if (entry.BloomInstanceHandle.IsValid)
                    ParticleManager.SetInstanceTimeScale(entry.BloomInstanceHandle, entry.TimeScale);
            }
        }

        private static ParticleEmitter? ResolveBlueprint(DebugEmitterEntry entry)
        {
            MaterialHandle mat = MaterialHandle.Invalid;
            XnaVec4? uvRect = null;

            if (entry.HasPreservedRenderModule)
            {
                // 保留的自定义 Shader 渲染模块（如 Fog / EndGlitch / PhaseWarp）自带材质，无需解析 DefaultBatch 贴图
            }
            else if (entry.UsePreservedMaterial && entry.PreservedMaterialHandle.IsValid)
            {
                mat = entry.PreservedMaterialHandle;
            }
            else
            {
                Texture2D? tex = DebugParticleTextureCatalog.ResolveTexture(entry.TexturePresetIndex, entry.CustomTexturePath, out uvRect);
                if (tex is null)
                    return null; // 贴图异步加载中，下一帧重试

                BlendState blend = entry.AdditiveBlend ? BlendState.Additive : BlendState.AlphaBlend;
                mat = RenderManager.Materials.GetOrCreateInstancedMaterial(tex, blend, SamplerState.LinearClamp);
                if (!mat.IsValid)
                    return null;
            }

            try
            {
                ParticleEmitter emitter = entry.BuildCustomEmitter(mat, uvRect);
                entry.LastError = null;
                return emitter;
            }
            catch (Exception ex)
            {
                entry.LastError = ex.Message;
                return null;
            }
        }

        private static ParticleOriginBinding CreateLiveOriginBinding(DebugEmitterEntry entry)
        {
            return ParticleOriginBinding.FromCustom(_ =>
            {
                if (Main.gameMenu)
                    return ParticleOriginSnapshot.Identity.AsDead();

                var tf = new Transform3D(new XnaVec3(entry.Position, 0f), XnaQuat.CreateFromAxisAngle(XnaVec3.UnitZ, entry.RotationRad), XnaVec3.One);
                return ParticleOriginSnapshot.FromTransform(in tf, isAlive: true);
            });
        }

        private static void SyncForceFieldLocked(DebugForceFieldEntry entry)
        {
            if (!entry.Enabled)
            {
                RemoveFieldHandle(entry);
                return;
            }

            entry.SyncDirectionFromAngle();

            if (!entry.ActiveHandle.IsValid)
                entry.ActiveHandle = ParticleManager.AddGlobalForceField(in entry.Data);
            else
                ParticleManager.UpdateForceField(entry.ActiveHandle, in entry.Data);
        }

        private void DrawEmitterHandleLocked(DebugHandleContext ctx, DebugEmitterEntry entry)
        {
            bool selected = entry.UniqueId == SelectedEmitterId;
            int baseId = 0x10000 + entry.UniqueId * 64;
            Vector4 color = entry.IsStaticPreset ? CyberpunkTheme.NeonGreen : CyberpunkTheme.NeonCyan;
            if (!entry.Enabled)
                color = new Vector4(color.X * 0.55f, color.Y * 0.55f, color.Z * 0.55f, 0.70f);

            bool shapeChanged = false;
            switch (entry.ShapeKind)
            {
                case EmitterShapeKind.Circle:
                case EmitterShapeKind.Sphere:
                    shapeChanged |= DebugHandles.Radius2D(ctx, DebugHandles.SubId(baseId, 30), entry.Position, ref entry.ShapeRadius, color, 0f, showKnobs: selected);
                    break;

                case EmitterShapeKind.Ring:
                    shapeChanged |= DebugHandles.Radius2D(ctx, DebugHandles.SubId(baseId, 30), entry.Position, ref entry.ShapeRadius, color, 0f, showKnobs: selected);
                    shapeChanged |= DebugHandles.Radius2D(ctx, DebugHandles.SubId(baseId, 31), entry.Position, ref entry.ShapeInnerRadius, CyberpunkTheme.AcidYellow, MathF.PI * 0.25f, showKnobs: selected, fourWayKnobs: false);
                    break;

                case EmitterShapeKind.Box2D:
                    shapeChanged |= DebugHandles.Box2D(ctx, baseId, entry.Position, ref entry.BoxHalfExtents, ref entry.RotationRad, color, showKnobs: selected, allowRotate: true);
                    break;

                case EmitterShapeKind.Cone2D:
                {
                    float worldAngle = entry.ConeAngleRad + entry.RotationRad;
                    DebugHandles.DrawCone2DOutline(ctx, entry.Position, worldAngle, entry.ConeHalfSpreadDeg * (MathF.PI / 180f), 90f, color, selected);
                    if (DebugHandles.Direction2D(ctx, DebugHandles.SubId(baseId, 32), entry.Position, ref worldAngle, 76f, color, showKnob: selected))
                    {
                        entry.ConeAngleRad = worldAngle - entry.RotationRad;
                        shapeChanged = true;
                    }
                    break;
                }

                case EmitterShapeKind.Line:
                    shapeChanged |= DebugHandles.Line2D(ctx, baseId, entry.Position, ref entry.LineStart, ref entry.LineEnd, color, showKnobs: selected);
                    break;
            }

            if (shapeChanged)
            {
                entry.NeedsRebuild = true;
                entry.HasLocalEdits = true;
            }

            string tag = entry.Enabled ? entry.Name : $"{entry.Name} [OFF]";
            DebugHandles.Position2D(ctx, baseId, ref entry.Position, color, tag, selected, out bool clicked);
            if (clicked)
                SelectedEmitterId = entry.UniqueId;
        }

        private void DrawForceFieldHandleLocked(DebugHandleContext ctx, DebugForceFieldEntry entry)
        {
            bool selected = entry.UniqueId == SelectedFieldId;
            int baseId = 0x40000 + entry.UniqueId * 64;
            Vector4 color = entry.Data.Kind switch
            {
                ForceFieldKind.Directional => CyberpunkTheme.NeonGreen,
                ForceFieldKind.PointRadial => CyberpunkTheme.AcidYellow,
                ForceFieldKind.Vortex => CyberpunkTheme.NeonMagenta,
                _ => new Vector4(0.72f, 0.50f, 1.0f, 1f),
            };
            if (!entry.Enabled)
                color = new Vector4(color.X * 0.55f, color.Y * 0.55f, color.Z * 0.55f, 0.70f);

            XnaVec2 pos = entry.Position2D;
            bool fieldChanged = false;

            if (entry.Data.Shape == ForceFieldShape.Box)
            {
                XnaVec2 half = entry.BoxHalfExtents2D;
                float rot = entry.Data.BoxRotation2D;
                if (DebugHandles.Box2D(ctx, baseId, pos, ref half, ref rot, color, showKnobs: selected, allowRotate: true))
                {
                    entry.BoxHalfExtents2D = half;
                    entry.Data.BoxRotation2D = rot;
                    fieldChanged = true;
                }
            }
            else if (entry.Data.Radius > 0f)
            {
                float radius = entry.Data.Radius;
                if (DebugHandles.Radius2D(ctx, DebugHandles.SubId(baseId, 30), pos, ref radius, color, 0f, showKnobs: selected))
                {
                    entry.Data.Radius = radius;
                    fieldChanged = true;
                }
            }

            switch (entry.Data.Kind)
            {
                case ForceFieldKind.Directional:
                    if (DebugHandles.Direction2D(ctx, DebugHandles.SubId(baseId, 35), pos, ref entry.DirectionAngleRad, 74f, color, showKnob: selected))
                    {
                        entry.SyncDirectionFromAngle();
                        fieldChanged = true;
                    }
                    break;

                case ForceFieldKind.Vortex:
                    DebugHandles.DrawVortexCue(ctx, pos, entry.Data.Radius, entry.Data.Strength >= 0f, color);
                    break;

                case ForceFieldKind.PointRadial:
                    DebugHandles.DrawRadialForceCue(ctx, pos, entry.Data.Radius, entry.Data.Strength >= 0f, color);
                    break;
            }

            if (fieldChanged)
                entry.HasLocalEdits = true;

            string tag = entry.Enabled ? $"{entry.Name} [{entry.Data.Kind}]" : $"{entry.Name} [OFF]";
            if (DebugHandles.Position2D(ctx, baseId, ref pos, color, tag, selected, out bool clicked))
                entry.Position2D = pos;

            if (clicked)
                SelectedFieldId = entry.UniqueId;
        }

        private void ResetRuntimeHandlesOnlyLocked()
        {
            for (int i = 0; i < _emitters.Count; i++)
            {
                DebugEmitterEntry e = _emitters[i];
                e.MainInstanceHandle = ParticleSystemHandle.Invalid;
                e.MainEmitterHandle = ParticleEmitterHandle.Invalid;
                e.BloomInstanceHandle = ParticleSystemHandle.Invalid;
                e.BloomEmitterHandle = ParticleEmitterHandle.Invalid;
                e.NeedsInstanceRecreate = true;
                e.NeedsRebuild = true;
            }

            for (int i = 0; i < _fields.Count; i++)
                _fields[i].ActiveHandle = ForceFieldHandle.Invalid;
        }

        private static void DestroyEmitterHandles(DebugEmitterEntry entry, ParticleHostLostPolicy policy)
        {
            if (entry.MainInstanceHandle.IsValid)
            {
                ParticleManager.DestroyInstance(entry.MainInstanceHandle, policy);
                entry.MainInstanceHandle = ParticleSystemHandle.Invalid;
            }
            if (entry.BloomInstanceHandle.IsValid)
            {
                ParticleManager.DestroyInstance(entry.BloomInstanceHandle, policy);
                entry.BloomInstanceHandle = ParticleSystemHandle.Invalid;
            }
            entry.MainEmitterHandle = ParticleEmitterHandle.Invalid;
            entry.BloomEmitterHandle = ParticleEmitterHandle.Invalid;
        }

        private static void RemoveFieldHandle(DebugForceFieldEntry entry)
        {
            if (entry.ActiveHandle.IsValid)
            {
                ParticleManager.RemoveForceField(entry.ActiveHandle);
                entry.ActiveHandle = ForceFieldHandle.Invalid;
            }
        }
    }
}
#endif
