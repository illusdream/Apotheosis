#if DEBUG
#nullable enable

using System;
using System.Collections.Generic;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Apotheosis.DebugTool.Handles;
using Apotheosis.DebugTool.Theme;
using Apotheosis.Runtime.Foundation.Transform;
using Apotheosis.Runtime.Particles;
using Apotheosis.Runtime.Particles.Core;
using Apotheosis.Runtime.Particles.Emitters;
using Apotheosis.Runtime.Particles.Emitters.Modules;
using Apotheosis.Runtime.Particles.Emitters.SpawnRules;
using Apotheosis.Runtime.Particles.Fields;
using Apotheosis.Runtime.Rendering;
using Apotheosis.Runtime.Rendering.Materials;
using Apotheosis.Runtime.Rendering.Targets;
using Terraria;
using Terraria.ModLoader;
using XnaQuat = Microsoft.Xna.Framework.Quaternion;
using XnaVec2 = Microsoft.Xna.Framework.Vector2;
using XnaVec3 = Microsoft.Xna.Framework.Vector3;
using XnaVec4 = Microsoft.Xna.Framework.Vector4;

namespace Apotheosis.DebugTool.Panels.Particles
{
    /// <summary>轻量调试发射器草稿（直接持有真实 Schedule、规则列表与模块栈）。</summary>
    internal sealed class DebugEmitterDraft
    {
        public readonly int Id;
        public string Name;

        // 预览运行态参数（实时同步，不触发 Re-bake）
        public XnaVec2 Position;
        public float RotationRad;
        public bool IsPlaying = true;
        public float RateScale = 1f;
        public float TimeScale = 1f;
        public bool UseLocalSpace;
        public int ManualBurstCount = 30;

        // 真实发射器调度参数（保留 0 时长与不限预算语义）
        public float Duration = 1f;
        public bool Loop = true;
        public float StartDelay;
        public int MaxParticlesPerTick = 2048;
        public int MaxStoreParticles;

        public readonly List<IParticleSpawnRule> Rules = new();
        public readonly List<IParticleSpawnModule> Modules = new();

        // 运行态引用与增量同步标记
        public ParticleSystemHandle MainInstance;
        public ParticleEmitterHandle MainEmitter;
        public ParticleEmitter? LastValidEmitter;
        public string? LastError;
        public bool IsDirty = true;
        public bool NeedsInstanceRecreate = true;
        public bool AppliedPlaying = true;
        public float AppliedRateScale = -1f;
        public float AppliedTimeScale = -1f;

        public DebugEmitterDraft(int id, string name, XnaVec2 position) { Id = id; Name = name; Position = position; }
    }

    /// <summary>轻量调试力场草稿。</summary>
    internal sealed class DebugForceFieldDraft
    {
        public readonly int Id;
        public string Name;
        public ForceFieldData Data;
        public ForceFieldHandle Handle;
        public bool Enabled = true;
        public bool IsDirty = true;

        public DebugForceFieldDraft(int id, string name, in ForceFieldData data) { Id = id; Name = name; Data = data; }
    }

    /// <summary>按需扫描到的公开静态发射器元数据条目（仅在点选导入时懒取值）。</summary>
    internal readonly struct StaticEmitterRef
    {
        public readonly string DisplayName;
        public readonly MemberInfo Member;

        public StaticEmitterRef(string displayName, MemberInfo member) { DisplayName = displayName; Member = member; }

        public ParticleEmitter? Resolve()
            => Member is FieldInfo f ? f.GetValue(null) as ParticleEmitter : ((PropertyInfo)Member).GetValue(null) as ParticleEmitter;
    }

    /// <summary>轻量粒子与力场调试预览会话（管理草稿、按需只读导入、热重建与 3D/2D 世界手柄）。</summary>
    [NoJIT]
    internal sealed class ParticleDebugSession
    {
        private readonly object _lock = new();
        private readonly List<DebugEmitterDraft> _emitters = new();
        private readonly List<DebugForceFieldDraft> _fields = new();
        private readonly List<StaticEmitterRef> _staticEmitters = new();

        private int _nextId = 1;
        private int _emitterSerial = 1;
        private int _fieldSerial = 1;
        private int _cachedMaterialEpoch = -1;
        private volatile bool _unloaded;

        public object SyncRoot => _lock;
        public List<DebugEmitterDraft> EmittersUnsafe => _emitters;
        public List<DebugForceFieldDraft> FieldsUnsafe => _fields;
        public IReadOnlyList<StaticEmitterRef> StaticEmitters => _staticEmitters;
        public int SelectedEmitterId { get; set; }
        public int SelectedFieldId { get; set; }

        public static XnaVec2 GetDefaultSpawnWorldPos()
        {
            if (Main.LocalPlayer is { active: true } player)
                return player.Center + new XnaVec2(0f, -64f);
            return Main.screenPosition + new XnaVec2(Main.screenWidth * 0.5f, Main.screenHeight * 0.5f);
        }

        // ==================== 发射器 CRUD 与只读导入 ====================

        public DebugEmitterDraft CreateDefaultEmitterLocked()
        {
            int id = _nextId++;
            int serial = _emitterSerial++;
            var draft = new DebugEmitterDraft(id, $"Emitter_{serial}", GetDefaultSpawnWorldPos());
            draft.Rules.Add(new SpawnRateRule(25f));
            draft.Modules.Add(new InitLifeModule(new FloatRange(0.6f, 1.4f)));
            draft.Modules.Add(new SpawnShapeModule(EmitterShape.Circle(20f), speed: new FloatRange(40f, 120f)));
            draft.Modules.Add(new InitPose2DModule(scale: new FloatRange(0.6f, 1.1f), randomRotation: true));
            MaterialHandle mat = !Main.dedServ && !RenderManager.IsUnloading ? RenderManager.Materials.DefaultInstancedAdditive : MaterialHandle.Invalid;
            draft.Modules.Add(new InitQuadRenderModule((RenderTargetHandle)BuiltInRenderTarget.AfterProjectiles, mat, new XnaVec2(14f, 14f), new XnaVec4(0.35f, 0.90f, 1.25f, 1f)));
            draft.Modules.Add(new InitColorOverLifeModule(new XnaVec4(0.15f, 0.45f, 1.0f, 0f)));
            _emitters.Add(draft);
            SelectedEmitterId = id;
            return draft;
        }

        public DebugEmitterDraft? ImportStaticEmitterLocked(StaticEmitterRef asset, out string? error)
        {
            ParticleEmitter? src;
            try
            {
                src = asset.Resolve();
            }
            catch (Exception ex)
            {
                error = ex.InnerException?.Message ?? ex.Message;
                return null;
            }

            if (src is null)
            {
                error = $"{asset.DisplayName} 返回 null";
                return null;
            }
            if (!src.IsBaked)
            {
                error = $"{asset.DisplayName} 尚未调用 Bake()";
                return null;
            }

            error = null;
            int id = _nextId++;
            int serial = _emitterSerial++;
            string name = string.IsNullOrWhiteSpace(src.Name) ? $"Static_{serial}" : src.Name;
            var draft = new DebugEmitterDraft(id, name, GetDefaultSpawnWorldPos())
            {
                Duration = src.Duration,
                Loop = src.Loop,
                StartDelay = src.StartDelay,
                MaxParticlesPerTick = src.MaxParticlesPerTick,
                MaxStoreParticles = src.MaxStoreParticles,
                IsDirty = true,
                NeedsInstanceRecreate = true,
            };
            // 无损浅拷贝原始规则与模块栈，保留自定义模块与多渲染提交结构。
            draft.Rules.AddRange(src.DebugRules);
            draft.Modules.AddRange(src.DebugModules);
            _emitters.Add(draft);
            SelectedEmitterId = id;
            return draft;
        }

        public DebugEmitterDraft DuplicateEmitterLocked(DebugEmitterDraft source)
        {
            int id = _nextId++;
            int serial = _emitterSerial++;
            var copy = new DebugEmitterDraft(id, $"{source.Name}_{serial}", source.Position + new XnaVec2(48f, 0f))
            {
                RotationRad = source.RotationRad,
                IsPlaying = source.IsPlaying,
                RateScale = source.RateScale,
                TimeScale = source.TimeScale,
                UseLocalSpace = source.UseLocalSpace,
                ManualBurstCount = source.ManualBurstCount,
                Duration = source.Duration,
                Loop = source.Loop,
                StartDelay = source.StartDelay,
                MaxParticlesPerTick = source.MaxParticlesPerTick,
                MaxStoreParticles = source.MaxStoreParticles,
                IsDirty = true,
                NeedsInstanceRecreate = true,
            };
            copy.Rules.AddRange(source.Rules);
            copy.Modules.AddRange(source.Modules);
            _emitters.Add(copy);
            SelectedEmitterId = id;
            return copy;
        }

        public void RemoveEmitterLocked(DebugEmitterDraft draft)
        {
            DestroyEmitterHandles(draft);
            _emitters.Remove(draft);
            if (SelectedEmitterId == draft.Id)
                SelectedEmitterId = _emitters.Count > 0 ? _emitters[^1].Id : 0;
        }

        public void TriggerBurstLocked(DebugEmitterDraft draft)
        {
            int count = Math.Clamp(draft.ManualBurstCount, 1, 5000);
            if (draft.MainEmitter.IsValid) ParticleManager.TriggerEmitterBurst(draft.MainEmitter, count);
        }

        /// <summary>纯元数据扫描本程序集公开静态 <see cref="ParticleEmitter"/> 成员（绝不触发 getter）。</summary>
        public void RefreshStaticEmitters()
        {
            var list = new List<StaticEmitterRef>();
            const BindingFlags flags = BindingFlags.Static | BindingFlags.Public;

            foreach (Type type in typeof(ParticleDebugSession).Assembly.GetTypes())
            {
                if (type.ContainsGenericParameters || type.Namespace?.StartsWith("Apotheosis.DebugTool", StringComparison.Ordinal) == true) continue;
                if (type.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false)) continue;

                foreach (PropertyInfo prop in type.GetProperties(flags))
                {
                    if (prop.PropertyType != typeof(ParticleEmitter) || prop.GetMethod is not { IsPublic: true } || prop.GetIndexParameters().Length > 0) continue;
                    list.Add(new StaticEmitterRef($"{type.Name}.{prop.Name}", prop));
                }

                foreach (FieldInfo field in type.GetFields(flags))
                {
                    if (field.FieldType != typeof(ParticleEmitter)) continue;
                    list.Add(new StaticEmitterRef($"{type.Name}.{field.Name}", field));
                }
            }

            list.Sort(static (a, b) => string.CompareOrdinal(a.DisplayName, b.DisplayName));
            _staticEmitters.Clear();
            _staticEmitters.AddRange(list);
        }

        // ==================== 力场 CRUD ====================

        public DebugForceFieldDraft CreateForceFieldLocked()
        {
            int id = _nextId++;
            int serial = _fieldSerial++;
            ForceFieldData data = ForceFieldData.Directional2D(XnaVec2.UnitX, 180f, position: GetDefaultSpawnWorldPos() + new XnaVec2(96f, 0f), radius: 220f);
            var draft = new DebugForceFieldDraft(id, $"Field_{serial}", in data);
            _fields.Add(draft);
            SelectedFieldId = id;
            SyncForceFieldLocked(draft);
            return draft;
        }

        public void RemoveForceFieldLocked(DebugForceFieldDraft draft)
        {
            RemoveFieldHandle(draft);
            _fields.Remove(draft);
            if (SelectedFieldId == draft.Id)
                SelectedFieldId = _fields.Count > 0 ? _fields[^1].Id : 0;
        }

        public void SyncForceFieldNowLocked(DebugForceFieldDraft draft)
        {
            draft.IsDirty = true;
            SyncForceFieldLocked(draft);
        }

        public void ClearAllLocked()
        {
            for (int i = 0; i < _emitters.Count; i++) DestroyEmitterHandles(_emitters[i]);
            _emitters.Clear();
            SelectedEmitterId = 0;

            for (int i = 0; i < _fields.Count; i++) RemoveFieldHandle(_fields[i]);
            _fields.Clear();
            SelectedFieldId = 0;
        }

        // ==================== 生命周期与运行态同步 ====================

        public void OnUpdate()
        {
            if (_unloaded || Main.dedServ || RenderManager.IsUnloading) return;

            lock (_lock)
            {
                if (_unloaded) return;
                if (Main.gameMenu || !ParticleManager.IsAvailable)
                {
                    ResetRuntimeHandlesLocked();
                    return;
                }

                int epoch = RenderManager.Materials.Epoch;
                bool epochChanged = _cachedMaterialEpoch != epoch;
                if (epochChanged) _cachedMaterialEpoch = epoch;

                for (int i = 0; i < _emitters.Count; i++) SyncEmitterLocked(_emitters[i], epochChanged);
                for (int i = 0; i < _fields.Count; i++) SyncForceFieldLocked(_fields[i]);
            }
        }

        public void OnDrawHandles(DebugHandleContext ctx)
        {
            if (_unloaded || Main.dedServ || Main.gameMenu) return;

            lock (_lock)
            {
                if (_unloaded) return;
                for (int i = 0; i < _fields.Count; i++) DrawForceFieldHandleLocked(ctx, _fields[i]);
                for (int i = 0; i < _emitters.Count; i++) DrawEmitterHandleLocked(ctx, _emitters[i]);
            }
        }

        public void OnWorldUnload()
        {
            lock (_lock)
            {
                for (int i = 0; i < _emitters.Count; i++) DestroyEmitterHandles(_emitters[i]);
                for (int i = 0; i < _fields.Count; i++) RemoveFieldHandle(_fields[i]);
            }
        }

        public void OnUnload()
        {
            lock (_lock)
            {
                _unloaded = true;
                ClearAllLocked();
                _cachedMaterialEpoch = -1;
            }
        }

        private static void SyncEmitterLocked(DebugEmitterDraft draft, bool materialEpochChanged)
        {
            if (materialEpochChanged) draft.IsDirty = true;

            if (draft.NeedsInstanceRecreate || !ParticleManager.IsInstanceAlive(draft.MainInstance))
            {
                DestroyEmitterHandles(draft);
                var cfg = new ParticleInstanceConfig
                {
                    Origin = CreateLiveOriginBinding(draft),
                    SimulationSpace = draft.UseLocalSpace ? ParticleSimulationSpace.Local : ParticleSimulationSpace.World,
                    HostLostPolicy = ParticleHostLostPolicy.StopAndFade,
                    TimeScale = draft.TimeScale,
                };
                draft.MainInstance = ParticleManager.CreateInstance(in cfg);
                draft.NeedsInstanceRecreate = false;
                draft.AppliedTimeScale = draft.TimeScale;
                AttachOrRebakeEmitter(draft, forceReattach: true);
            }
            else if (draft.IsDirty)
            {
                AttachOrRebakeEmitter(draft, forceReattach: false);
            }

            if (draft.MainEmitter.IsValid)
            {
                if (draft.AppliedPlaying != draft.IsPlaying)
                {
                    draft.AppliedPlaying = draft.IsPlaying;
                    ParticleManager.SetEmitterEnabled(draft.MainEmitter, draft.IsPlaying);
                }
                if (MathF.Abs(draft.AppliedRateScale - draft.RateScale) > 1e-3f)
                {
                    draft.AppliedRateScale = draft.RateScale;
                    ParticleManager.SetEmitterRateScale(draft.MainEmitter, draft.RateScale);
                }
            }

            if (MathF.Abs(draft.AppliedTimeScale - draft.TimeScale) > 1e-3f)
            {
                draft.AppliedTimeScale = draft.TimeScale;
                if (draft.MainInstance.IsValid) ParticleManager.SetInstanceTimeScale(draft.MainInstance, draft.TimeScale);
            }
        }

        private static void AttachOrRebakeEmitter(DebugEmitterDraft draft, bool forceReattach)
        {
            if (draft.IsDirty)
            {
                try
                {
                    ParticleEmitter builder = ParticleEmitter.Create(draft.Name)
                        .WithSchedule(draft.Duration, draft.Loop, draft.StartDelay, draft.MaxParticlesPerTick, draft.MaxStoreParticles);
                    for (int i = 0; i < draft.Rules.Count; i++) builder.AddSpawnRule(draft.Rules[i]);
                    for (int i = 0; i < draft.Modules.Count; i++) builder.AddModule(draft.Modules[i]);
                    draft.LastValidEmitter = builder.Bake();
                    draft.LastError = null;
                    forceReattach = true;
                }
                catch (Exception ex)
                {
                    // 烘焙失败时记录错误并保留上一版有效蓝图继续预览。
                    draft.LastError = ex.Message;
                }
                draft.IsDirty = false;
            }

            if (!forceReattach || draft.LastValidEmitter is not { } valid) return;

            ParticleManager.ClearEmitters(draft.MainInstance);
            draft.MainEmitter = ParticleManager.AttachEmitter(draft.MainInstance, valid, autoStopWhenComplete: false);

            draft.AppliedPlaying = true;
            draft.AppliedRateScale = 1f;
        }

        private static ParticleOriginBinding CreateLiveOriginBinding(DebugEmitterDraft draft)
        {
            return ParticleOriginBinding.FromCustom(_ =>
            {
                if (Main.gameMenu) return ParticleOriginSnapshot.Identity.AsDead();
                var tf = new Transform3D(new XnaVec3(draft.Position, 0f), XnaQuat.CreateFromAxisAngle(XnaVec3.UnitZ, draft.RotationRad), XnaVec3.One);
                return ParticleOriginSnapshot.FromTransform(in tf, isAlive: true);
            });
        }

        private static void SyncForceFieldLocked(DebugForceFieldDraft draft)
        {
            if (!draft.Enabled)
            {
                RemoveFieldHandle(draft);
                draft.IsDirty = false;
                return;
            }
            if (!draft.IsDirty && draft.Handle.IsValid) return;

            if (!draft.Handle.IsValid) draft.Handle = ParticleManager.AddGlobalForceField(in draft.Data);
            else ParticleManager.UpdateForceField(draft.Handle, in draft.Data);
            draft.IsDirty = false;
        }

        private void DrawEmitterHandleLocked(DebugHandleContext ctx, DebugEmitterDraft draft)
        {
            bool selected = draft.Id == SelectedEmitterId;
            int baseId = 0x10000 + draft.Id * 64;
            Vector4 color = draft.IsPlaying ? CyberpunkTheme.NeonCyan : new Vector4(0.30f, 0.50f, 0.55f, 0.70f);

            if (selected)
                DebugHandles.Direction2D(ctx, DebugHandles.SubId(baseId, 32), draft.Position, ref draft.RotationRad, 74f, CyberpunkTheme.AcidYellow, showKnob: true);

            string tag = draft.IsPlaying ? draft.Name : $"{draft.Name} [PAUSED]";
            DebugHandles.Position2D(ctx, baseId, ref draft.Position, color, tag, selected, out bool clicked);
            if (clicked) SelectedEmitterId = draft.Id;
        }

        private void DrawForceFieldHandleLocked(DebugHandleContext ctx, DebugForceFieldDraft draft)
        {
            bool selected = draft.Id == SelectedFieldId;
            int baseId = 0x40000 + draft.Id * 64;
            Vector4 color = draft.Data.Kind switch
            {
                ForceFieldKind.Directional => CyberpunkTheme.NeonGreen,
                ForceFieldKind.PointRadial => CyberpunkTheme.AcidYellow,
                ForceFieldKind.Vortex => CyberpunkTheme.NeonMagenta,
                _ => new Vector4(0.72f, 0.50f, 1.0f, 1f),
            };
            if (!draft.Enabled) color = new Vector4(color.X * 0.55f, color.Y * 0.55f, color.Z * 0.55f, 0.70f);

            XnaVec2 pos = new(draft.Data.Position.X, draft.Data.Position.Y);
            bool changed = false;

            if (draft.Data.Shape == ForceFieldShape.Box)
            {
                XnaVec2 half = new(draft.Data.BoxHalfExtents.X, draft.Data.BoxHalfExtents.Y);
                float rot = draft.Data.BoxRotation2D;
                if (DebugHandles.Box2D(ctx, baseId, pos, ref half, ref rot, color, showKnobs: selected, allowRotate: true))
                {
                    draft.Data.BoxHalfExtents = new XnaVec3(half.X, half.Y, draft.Data.BoxHalfExtents.Z);
                    draft.Data.BoxRotation2D = rot;
                    changed = true;
                }
            }
            else if (draft.Data.Radius > 0f)
            {
                float radius = draft.Data.Radius;
                if (DebugHandles.Radius2D(ctx, DebugHandles.SubId(baseId, 30), pos, ref radius, color, 0f, showKnobs: selected))
                {
                    draft.Data.Radius = radius;
                    changed = true;
                }
            }

            switch (draft.Data.Kind)
            {
                case ForceFieldKind.Directional:
                    XnaVec3 oldDir = draft.Data.Direction;
                    float dirAngle = oldDir.X != 0f || oldDir.Y != 0f ? MathF.Atan2(oldDir.Y, oldDir.X) : 0f;
                    if (DebugHandles.Direction2D(ctx, DebugHandles.SubId(baseId, 35), pos, ref dirAngle, 74f, color, showKnob: selected))
                    {
                        float xyLen = new XnaVec2(oldDir.X, oldDir.Y).Length();
                        if (!float.IsFinite(xyLen) || xyLen <= 1e-4f) xyLen = 1f;
                        draft.Data.Direction = new XnaVec3(MathF.Cos(dirAngle) * xyLen, MathF.Sin(dirAngle) * xyLen, oldDir.Z);
                        changed = true;
                    }
                    break;
                case ForceFieldKind.Vortex:
                {
                    float dirLenSq = draft.Data.Direction.LengthSquared();
                    float axisZ = float.IsFinite(dirLenSq) && dirLenSq > 1e-12f ? draft.Data.Direction.Z : 1f;
                    float spin = axisZ * draft.Data.Strength;
                    // 屏幕坐标系 +Y 向下，Cross(+Z, radialToCenter) 呈逆时针；axisZ * Strength < 0 为顺时针。
                    if (spin != 0f)
                        DebugHandles.DrawVortexCue(ctx, pos, draft.Data.Radius, clockwise: spin < 0f, color);
                    break;
                }
                case ForceFieldKind.PointRadial:
                    DebugHandles.DrawRadialForceCue(ctx, pos, draft.Data.Radius, draft.Data.Strength >= 0f, color);
                    break;
            }

            string tag = draft.Enabled ? $"{draft.Name} [{draft.Data.Kind}]" : $"{draft.Name} [OFF]";
            if (DebugHandles.Position2D(ctx, baseId, ref pos, color, tag, selected, out bool clicked))
            {
                draft.Data.Position = new XnaVec3(pos.X, pos.Y, draft.Data.Position.Z);
                changed = true;
            }

            if (changed) SyncForceFieldNowLocked(draft);
            if (clicked) SelectedFieldId = draft.Id;
        }

        private void ResetRuntimeHandlesLocked()
        {
            for (int i = 0; i < _emitters.Count; i++)
            {
                DebugEmitterDraft d = _emitters[i];
                d.MainInstance = ParticleSystemHandle.Invalid;
                d.MainEmitter = ParticleEmitterHandle.Invalid;
                d.NeedsInstanceRecreate = true;
                d.IsDirty = true;
            }
            for (int i = 0; i < _fields.Count; i++)
            {
                _fields[i].Handle = ForceFieldHandle.Invalid;
                _fields[i].IsDirty = true;
            }
        }

        private static void DestroyEmitterHandles(DebugEmitterDraft draft)
        {
            if (draft.MainInstance.IsValid)
            {
                ParticleManager.DestroyInstance(draft.MainInstance, ParticleHostLostPolicy.ClearImmediate);
                draft.MainInstance = ParticleSystemHandle.Invalid;
            }
            draft.MainEmitter = ParticleEmitterHandle.Invalid;
        }

        private static void RemoveFieldHandle(DebugForceFieldDraft draft)
        {
            if (draft.Handle.IsValid)
            {
                ParticleManager.RemoveForceField(draft.Handle);
                draft.Handle = ForceFieldHandle.Invalid;
                draft.IsDirty = true;
            }
        }
    }
}
#endif
