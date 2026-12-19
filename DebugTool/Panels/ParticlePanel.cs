#if DEBUG
#nullable enable

using System;
using System.Collections.Generic;
using System.Numerics;
using Apotheosis.DebugTool.Core;
using Apotheosis.DebugTool.Gizmos;
using Apotheosis.DebugTool.Handles;
using Apotheosis.DebugTool.Inspector;
using Apotheosis.DebugTool.Panels.Particles;
using Apotheosis.DebugTool.Theme;
using Apotheosis.Runtime.Particles;
using Apotheosis.Runtime.Particles.Core;
using Apotheosis.Runtime.Particles.Emitters;
using Apotheosis.Runtime.Particles.Emitters.Modules;
using Apotheosis.Runtime.Particles.Emitters.SpawnRules;
using Apotheosis.Runtime.Particles.Fields;
using Hexa.NET.ImGui;
using Terraria;
using Terraria.ModLoader;
using XnaVec2 = Microsoft.Xna.Framework.Vector2;

namespace Apotheosis.DebugTool.Panels
{
    /// <summary>极简模块化粒子与力场调试面板（含 3D/2D 世界手柄拖拽）。</summary>
    [NoJIT]
    internal sealed class ParticlePanel : IDebugPanel, IDebugHandlePanel
    {
        private readonly ParticleDebugSession _session = new();
        private string? _statusToast;
        private Vector4 _statusToastColor = CyberpunkTheme.NeonGreen;
        private double _statusToastExpireTime;

        public string Id => "particles";
        public string DisplayName => "粒子系统";
        public int Order => 12;

        public void OnUpdate(float deltaSeconds)
        {
            if (Main.dedServ) return;
            _session.OnUpdate();
        }

        public void OnDrawHandles(DebugHandleContext ctx) => _session.OnDrawHandles(ctx);
        public void OnWorldUnload() => _session.OnWorldUnload();
        public void OnUnload() => _session.OnUnload();

        public void OnDraw()
        {
            if (Main.dedServ) return;
            DrawHeaderBar();

            if (Main.gameMenu)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, CyberpunkTheme.TextMuted);
                ImGui.TextWrapped("进入世界后即可创建/导入发射器、配置模块栈与力场，并在画面中拖拽世界手柄。");
                ImGui.PopStyleColor();
                return;
            }

            if (_statusToast is not null && ImGui.GetTime() < _statusToastExpireTime)
            {
                CyberpunkWidgets.StatusBadge(_statusToast, _statusToastColor);
                ImGui.Spacing();
            }

            lock (_session.SyncRoot)
            {
                if (ImGui.BeginTabBar("##ParticlePanelTabs"))
                {
                    if (ImGui.BeginTabItem($"Emitters ({_session.EmittersUnsafe.Count})###TabEmitters"))
                    {
                        DrawEmittersTabLocked();
                        ImGui.EndTabItem();
                    }
                    if (ImGui.BeginTabItem($"Force Fields ({_session.FieldsUnsafe.Count})###TabFields"))
                    {
                        DrawForceFieldsTabLocked();
                        ImGui.EndTabItem();
                    }
                    ImGui.EndTabBar();
                }
            }
        }

        private void DrawHeaderBar()
        {
            ParticleRuntimeStats stats = ParticleManager.GetStats();
            CyberpunkWidgets.SectionHeader("PARTICLES", ParticleManager.IsAvailable ? "WORKER_ONLINE" : "OFFLINE");

            ImGui.TextWrapped($"Active: {stats.TotalParticles:N0}  |  Instances: {stats.ActiveInstances}  |  Step: {stats.LastStepMs:F3} ms");

            GizmoSettings gizmos = DebugToolRuntime.GizmoSettings;
            ImGui.Checkbox("世界手柄 (Gizmos)", ref gizmos.Enabled);
            ImGui.SameLine(0f, 12f);
            if (ImGui.SmallButton("清空调试预览"))
            {
                lock (_session.SyncRoot) _session.ClearAllLocked();
                ShowToast("已清空全部调试预览", CyberpunkTheme.AcidYellow);
            }
            ImGui.Spacing();
        }

        // ==================== Tab 1: Emitters ====================

        private void DrawEmittersTabLocked()
        {
            List<DebugEmitterDraft> list = _session.EmittersUnsafe;
            DebugEmitterDraft? selected = FindEmitter(list, _session.SelectedEmitterId);

            // 第 1 行全宽下拉选择，第 2 行放置操作按钮避免窄窗右边界裁切
            ImGui.SetNextItemWidth(-1f);
            string preview = selected is not null ? $"{selected.Name} (#{selected.Id})" : "(无发射器)";
            if (ImGui.BeginCombo("##EmitterSelect", preview))
            {
                for (int i = 0; i < list.Count; i++)
                {
                    DebugEmitterDraft item = list[i];
                    bool isSel = item.Id == _session.SelectedEmitterId;
                    if (ImGui.Selectable($"{item.Name} (#{item.Id})##em_{item.Id}", isSel))
                    {
                        _session.SelectedEmitterId = item.Id;
                        selected = item;
                    }
                }
                ImGui.EndCombo();
            }

            if (ImGui.Button("New")) selected = _session.CreateDefaultEmitterLocked();
            ImGui.SameLine(0f, 4f);
            if (ImGui.Button("Import..."))
            {
                _session.RefreshStaticEmitters();
                ImGui.OpenPopup("##ImportStaticEmitterPopup");
            }
            if (selected is not null)
            {
                ImGui.SameLine(0f, 4f);
                if (ImGui.Button("Duplicate")) selected = _session.DuplicateEmitterLocked(selected);
                ImGui.SameLine(0f, 4f);
                ImGui.PushStyleColor(ImGuiCol.ButtonHovered, CyberpunkTheme.NeonMagenta);
                if (ImGui.Button("Delete"))
                {
                    _session.RemoveEmitterLocked(selected);
                    selected = FindEmitter(list, _session.SelectedEmitterId);
                }
                ImGui.PopStyleColor();
            }

            DrawImportEmitterPopupLocked(ref selected);

            if (selected is null)
            {
                ImGui.Spacing();
                ImGui.PushStyleColor(ImGuiCol.Text, CyberpunkTheme.TextMuted);
                ImGui.TextWrapped("点击 New 新建基础发射器，或 Import... 只读导入静态蓝图。");
                ImGui.PopStyleColor();
                return;
            }

            ImGui.PushID($"em_{selected.Id}");
            ImGui.Spacing();
            DrawEmitterPreviewSectionLocked(selected);
            DrawEmitterScheduleSectionLocked(selected);
            DrawEmitterRulesSectionLocked(selected);
            DrawEmitterModulesSectionLocked(selected);
            ImGui.PopID();
        }

        private void DrawImportEmitterPopupLocked(ref DebugEmitterDraft? selected)
        {
            if (!ImGui.BeginPopup("##ImportStaticEmitterPopup")) return;

            if (ImGui.SmallButton("刷新扫描")) _session.RefreshStaticEmitters();
            ImGui.Separator();

            IReadOnlyList<StaticEmitterRef> assets = _session.StaticEmitters;
            if (assets.Count == 0)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, CyberpunkTheme.TextMuted);
                ImGui.TextUnformatted("（未发现公开静态 ParticleEmitter）");
                ImGui.PopStyleColor();
            }
            else
            {
                for (int i = 0; i < assets.Count; i++)
                {
                    StaticEmitterRef asset = assets[i];
                    if (ImGui.Selectable($"{asset.DisplayName}##imp_{i}"))
                    {
                        DebugEmitterDraft? imported = _session.ImportStaticEmitterLocked(asset, out string? err);
                        if (imported is not null)
                        {
                            selected = imported;
                            ShowToast($"已导入 {asset.DisplayName}", CyberpunkTheme.NeonGreen);
                        }
                        else
                        {
                            ShowToast($"导入失败: {err}", CyberpunkTheme.NeonMagenta);
                        }
                        ImGui.CloseCurrentPopup();
                    }
                }
            }
            ImGui.EndPopup();
        }

        private void DrawEmitterPreviewSectionLocked(DebugEmitterDraft draft)
        {
            float rowRightX = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
            if (ImGui.Button("Move to Player")) draft.Position = ParticleDebugSession.GetDefaultSpawnWorldPos();
            ImGui.SameLine(0f, 4f);
            if (ImGui.Button(draft.IsPlaying ? "Pause###PlayToggle" : "Play###PlayToggle")) draft.IsPlaying = !draft.IsPlaying;
            ImGui.SameLine(0f, 4f);
            if (ImGui.Button("Burst")) _session.TriggerBurstLocked(draft);
            string spaceText = draft.UseLocalSpace ? "Local" : "World";
            string spaceLabel = draft.UseLocalSpace ? "Local###SpaceToggle" : "World###SpaceToggle";
            float spaceW = ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X + ImGui.CalcTextSize(spaceText).X;
            if (ImGui.GetItemRectMax().X + 8f + spaceW <= rowRightX) ImGui.SameLine(0f, 8f);
            if (ImGui.Checkbox(spaceLabel, ref draft.UseLocalSpace))
                draft.NeedsInstanceRecreate = true;

            if (ImGuiInspector.BeginPropertyTable("##em_preview", 128f))
            {
                object? name = draft.Name;
                if (ImGuiInspector.DrawValue("Name", typeof(string), ref name, idSuffix: "name"))
                {
                    draft.Name = name as string ?? draft.Name;
                    draft.IsDirty = true;
                }

                object? pos = draft.Position;
                if (ImGuiInspector.DrawValue("Position", typeof(XnaVec2), ref pos, idSuffix: "pos") && pos is XnaVec2 v2)
                    draft.Position = v2;

                object? rot = draft.RotationRad * (180f / MathF.PI);
                if (ImGuiInspector.DrawValue("Rotation (deg)", typeof(float), ref rot, idSuffix: "rot") && rot is float deg)
                    draft.RotationRad = deg * (MathF.PI / 180f);

                object? rateScale = draft.RateScale;
                if (ImGuiInspector.DrawValue("RateScale", typeof(float), ref rateScale, idSuffix: "rscale") && rateScale is float rs)
                    draft.RateScale = MathF.Max(0f, rs);

                object? timeScale = draft.TimeScale;
                if (ImGuiInspector.DrawValue("TimeScale", typeof(float), ref timeScale, idSuffix: "tscale") && timeScale is float ts)
                    draft.TimeScale = MathF.Max(0f, ts);

                object? burstCount = draft.ManualBurstCount;
                if (ImGuiInspector.DrawValue("BurstCount", typeof(int), ref burstCount, idSuffix: "bcnt") && burstCount is int bc)
                    draft.ManualBurstCount = Math.Clamp(bc, 1, 5000);

                ImGuiInspector.EndPropertyTable();
            }
        }

        private static void DrawEmitterScheduleSectionLocked(DebugEmitterDraft draft)
        {
            if (!ImGui.CollapsingHeader("Schedule")) return;

            if (ImGuiInspector.BeginPropertyTable("##em_sched", 128f))
            {
                object? duration = draft.Duration;
                if (ImGuiInspector.DrawValue("Duration", typeof(float), ref duration, idSuffix: "dur") && duration is float d)
                {
                    draft.Duration = float.IsFinite(d) && d > 0f ? d : 0f;
                    draft.IsDirty = true;
                }

                object? loop = draft.Loop;
                if (ImGuiInspector.DrawValue("Loop", typeof(bool), ref loop, idSuffix: "loop") && loop is bool lp)
                {
                    draft.Loop = lp;
                    draft.IsDirty = true;
                }

                object? startDelay = draft.StartDelay;
                if (ImGuiInspector.DrawValue("StartDelay", typeof(float), ref startDelay, idSuffix: "delay") && startDelay is float sd)
                {
                    draft.StartDelay = float.IsFinite(sd) && sd > 0f ? sd : 0f;
                    draft.IsDirty = true;
                }

                object? maxPerTick = draft.MaxParticlesPerTick;
                if (ImGuiInspector.DrawValue("MaxParticlesPerTick", typeof(int), ref maxPerTick, idSuffix: "mpt") && maxPerTick is int mpt)
                {
                    draft.MaxParticlesPerTick = mpt;
                    draft.IsDirty = true;
                }

                object? maxStore = draft.MaxStoreParticles;
                if (ImGuiInspector.DrawValue("MaxStoreParticles", typeof(int), ref maxStore, idSuffix: "msp") && maxStore is int msp)
                {
                    draft.MaxStoreParticles = msp;
                    draft.IsDirty = true;
                }

                ImGuiInspector.EndPropertyTable();
            }
        }

        private static void DrawEmitterRulesSectionLocked(DebugEmitterDraft draft)
        {
            if (!ImGui.CollapsingHeader($"Spawn Rules ({draft.Rules.Count})###RulesHdr", ImGuiTreeNodeFlags.DefaultOpen)) return;

            if (ImGui.SmallButton("+ Rate"))
            {
                draft.Rules.Add(new SpawnRateRule(20f));
                draft.IsDirty = true;
            }
            ImGui.SameLine(0f, 4f);
            if (ImGui.SmallButton("+ Burst"))
            {
                draft.Rules.Add(new SpawnBurstRule(0f, 15, 25, 1, 0f));
                draft.IsDirty = true;
            }

            int removeIdx = -1;
            for (int i = 0; i < draft.Rules.Count; i++)
            {
                ImGui.PushID($"rule_{i}");
                IParticleSpawnRule rule = draft.Rules[i];
                string label = rule switch
                {
                    SpawnRateRule => "Rate",
                    SpawnBurstRule => "Burst",
                    _ => rule.GetType().Name,
                };
                ImGui.Separator();
                float rowStartX = ImGui.GetCursorPosX();
                float rowRightX = rowStartX + ImGui.GetContentRegionAvail().X - 28f;
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted($"{label} #{i + 1}");
                if (rowRightX > rowStartX + 60f) ImGui.SameLine(rowRightX);
                else ImGui.SameLine();
                ImGui.PushStyleColor(ImGuiCol.ButtonHovered, CyberpunkTheme.NeonMagenta);
                if (ImGui.SmallButton("X")) removeIdx = i;
                ImGui.PopStyleColor();

                if (ParticleModuleInspector.DrawRuleEditor(ref rule))
                {
                    draft.Rules[i] = rule;
                    draft.IsDirty = true;
                }
                ImGui.PopID();
            }

            if (removeIdx >= 0)
            {
                draft.Rules.RemoveAt(removeIdx);
                draft.IsDirty = true;
            }
        }

        private void DrawEmitterModulesSectionLocked(DebugEmitterDraft draft)
        {
            if (!ImGui.CollapsingHeader($"Modules ({draft.Modules.Count})###ModsHdr", ImGuiTreeNodeFlags.DefaultOpen)) return;

            ParticleModuleInspector.ValidationResult validation = ParticleModuleInspector.ValidateModules(draft.Modules);
            if (validation.GlobalErrors.Count > 0 || !string.IsNullOrEmpty(draft.LastError))
            {
                ImGui.PushStyleColor(ImGuiCol.Text, CyberpunkTheme.NeonMagenta);
                for (int i = 0; i < validation.GlobalErrors.Count; i++)
                    ImGui.TextWrapped($"[依赖缺失] {validation.GlobalErrors[i]}");
                if (!string.IsNullOrEmpty(draft.LastError))
                    ImGui.TextWrapped($"[烘焙错误] {draft.LastError}");
                ImGui.PopStyleColor();
            }

            int removeIdx = -1, moveFrom = -1, moveTo = -1;
            for (int i = 0; i < draft.Modules.Count; i++)
            {
                IParticleSpawnModule mod = draft.Modules[i];
                string displayName = ParticleModuleInspector.GetDisplayName(mod.GetType());
                string? modError = i < validation.ModuleErrors.Length ? validation.ModuleErrors[i] : null;
                bool hasError = !string.IsNullOrEmpty(modError);

                ImGui.PushID($"mod_{i}");
                float rowStartX = ImGui.GetCursorPosX();
                float availW = ImGui.GetContentRegionAvail().X;
                float badgeX = rowStartX + ImGui.GetTreeNodeToLabelSpacing() + ImGui.CalcTextSize(displayName).X + 8f;
                float rightX = rowStartX + availW - 90f;

                if (hasError) ImGui.PushStyleColor(ImGuiCol.Text, CyberpunkTheme.NeonMagenta);
                bool open = ImGui.TreeNodeEx("##hdr", ImGuiTreeNodeFlags.AllowOverlap | ImGuiTreeNodeFlags.SpanAvailWidth | ImGuiTreeNodeFlags.DefaultOpen, displayName);
                if (hasError) ImGui.PopStyleColor();

                ImGui.SameLine(badgeX);
                CyberpunkWidgets.StatusBadge(mod.Phase.ToString(), GetPhaseColor(mod.Phase));

                float badgeEndLocal = badgeX + ImGui.CalcTextSize(mod.Phase.ToString()).X + 18f;
                ImGui.SameLine(rightX > badgeEndLocal ? rightX : badgeEndLocal);
                if (ImGui.SmallButton("^") && i > 0) { moveFrom = i; moveTo = i - 1; }
                ImGui.SameLine(0f, 2f);
                if (ImGui.SmallButton("v") && i + 1 < draft.Modules.Count) { moveFrom = i; moveTo = i + 1; }
                ImGui.SameLine(0f, 2f);
                ImGui.PushStyleColor(ImGuiCol.ButtonHovered, CyberpunkTheme.NeonMagenta);
                if (ImGui.SmallButton("X")) removeIdx = i;
                ImGui.PopStyleColor();

                if (open)
                {
                    if (hasError)
                    {
                        ImGui.PushStyleColor(ImGuiCol.Text, CyberpunkTheme.NeonMagenta);
                        ImGui.TextWrapped(modError!);
                        ImGui.PopStyleColor();
                    }
                    if (ParticleModuleInspector.DrawModuleEditor(ref mod, out string? rebuildError))
                    {
                        draft.Modules[i] = mod;
                        draft.IsDirty = true;
                    }
                    if (!string.IsNullOrEmpty(rebuildError))
                    {
                        ImGui.PushStyleColor(ImGuiCol.Text, CyberpunkTheme.NeonMagenta);
                        ImGui.TextWrapped($"[构造错误] {rebuildError}");
                        ImGui.PopStyleColor();
                    }
                    ImGui.TreePop();
                }
                ImGui.PopID();
            }

            if (removeIdx >= 0) { draft.Modules.RemoveAt(removeIdx); draft.IsDirty = true; }
            else if (moveFrom >= 0 && moveTo >= 0)
            {
                IParticleSpawnModule tmp = draft.Modules[moveFrom];
                draft.Modules[moveFrom] = draft.Modules[moveTo];
                draft.Modules[moveTo] = tmp;
                draft.IsDirty = true;
            }

            ImGui.Spacing();
            if (ImGui.Button("+ Add Module")) ImGui.OpenPopup("##AddModulePopup");
            if (ImGui.BeginPopup("##AddModulePopup"))
            {
                ParticleModuleInspector.PhaseGroup[] groups = ParticleModuleInspector.GetPhaseGroups();
                for (int g = 0; g < groups.Length; g++)
                {
                    if (ImGui.BeginMenu(groups[g].Phase.ToString()))
                    {
                        ParticleModuleInspector.ModuleMetadata[] mods = groups[g].Modules;
                        for (int m = 0; m < mods.Length; m++)
                        {
                            if (ImGui.MenuItem(mods[m].DisplayName))
                            {
                                IParticleSpawnModule? created = ParticleModuleInspector.CreateDefaultModule(mods[m], out string? err);
                                if (created is not null)
                                {
                                    draft.Modules.Add(created);
                                    draft.IsDirty = true;
                                }
                                else if (!string.IsNullOrEmpty(err))
                                {
                                    ShowToast($"添加失败: {err}", CyberpunkTheme.NeonMagenta);
                                }
                            }
                        }
                        ImGui.EndMenu();
                    }
                }
                ImGui.EndPopup();
            }
        }

        // ==================== Tab 2: Force Fields ====================

        private void DrawForceFieldsTabLocked()
        {
            List<DebugForceFieldDraft> list = _session.FieldsUnsafe;
            DebugForceFieldDraft? selected = FindField(list, _session.SelectedFieldId);

            // 第 1 行全宽下拉选择，第 2 行放置操作按钮（窄窗时 Enabled 自动换行）
            ImGui.SetNextItemWidth(-1f);
            string preview = selected is not null ? $"{selected.Name} [{selected.Data.Kind}]" : "(无力场)";
            if (ImGui.BeginCombo("##FieldSelect", preview))
            {
                for (int i = 0; i < list.Count; i++)
                {
                    DebugForceFieldDraft item = list[i];
                    bool isSel = item.Id == _session.SelectedFieldId;
                    if (ImGui.Selectable($"{item.Name} [{item.Data.Kind}]##ff_{item.Id}", isSel))
                    {
                        _session.SelectedFieldId = item.Id;
                        selected = item;
                    }
                }
                ImGui.EndCombo();
            }

            float rowRightX = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
            if (ImGui.Button("New")) selected = _session.CreateForceFieldLocked();
            if (selected is not null)
            {
                ImGui.SameLine(0f, 4f);
                ImGui.PushStyleColor(ImGuiCol.ButtonHovered, CyberpunkTheme.NeonMagenta);
                if (ImGui.Button("Delete"))
                {
                    _session.RemoveForceFieldLocked(selected);
                    selected = FindField(list, _session.SelectedFieldId);
                }
                ImGui.PopStyleColor();
            }

            if (selected is null)
            {
                ImGui.Spacing();
                ImGui.PushStyleColor(ImGuiCol.Text, CyberpunkTheme.TextMuted);
                ImGui.TextUnformatted("点击 New 添加全局调试力场。");
                ImGui.PopStyleColor();
                return;
            }

            ImGui.PushID($"ff_{selected.Id}");
            ImGui.SameLine(0f, 4f);
            if (ImGui.Button("Move to Player"))
            {
                XnaVec2 p = ParticleDebugSession.GetDefaultSpawnWorldPos();
                selected.Data.Position = new Microsoft.Xna.Framework.Vector3(p.X, p.Y, selected.Data.Position.Z);
                _session.SyncForceFieldNowLocked(selected);
            }
            float enabledW = ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X + ImGui.CalcTextSize("Enabled").X;
            if (ImGui.GetItemRectMax().X + 8f + enabledW <= rowRightX) ImGui.SameLine(0f, 8f);
            if (ImGui.Checkbox("Enabled", ref selected.Enabled))
                _session.SyncForceFieldNowLocked(selected);
            ImGui.Spacing();

            if (ImGuiInspector.BeginPropertyTable("##ff_props", 128f))
            {
                object? name = selected.Name;
                if (ImGuiInspector.DrawValue("Name", typeof(string), ref name, idSuffix: "name"))
                    selected.Name = name as string ?? selected.Name;

                ForceFieldKind prevKind = selected.Data.Kind;
                ForceFieldShape prevShape = selected.Data.Shape;
                if (ImGuiInspector.DrawStruct(ref selected.Data, memberName => FilterForceFieldMember(prevKind, prevShape, memberName)))
                {
                    if (prevShape != ForceFieldShape.Box && selected.Data.Shape == ForceFieldShape.Box
                        && (!(float.IsFinite(selected.Data.BoxHalfExtents.X) && selected.Data.BoxHalfExtents.X > 0f)
                            || !(float.IsFinite(selected.Data.BoxHalfExtents.Y) && selected.Data.BoxHalfExtents.Y > 0f)))
                    {
                        float hx = float.IsFinite(selected.Data.BoxHalfExtents.X) && selected.Data.BoxHalfExtents.X > 0f ? selected.Data.BoxHalfExtents.X : 50f;
                        float hy = float.IsFinite(selected.Data.BoxHalfExtents.Y) && selected.Data.BoxHalfExtents.Y > 0f ? selected.Data.BoxHalfExtents.Y : 50f;
                        selected.Data.BoxHalfExtents = new Microsoft.Xna.Framework.Vector3(hx, hy, selected.Data.BoxHalfExtents.Z);
                    }
                    if (prevKind != ForceFieldKind.Vortex && selected.Data.Kind == ForceFieldKind.Vortex
                        && MathF.Abs(selected.Data.Direction.Z) <= 1e-4f)
                    {
                        selected.Data.Direction = Microsoft.Xna.Framework.Vector3.UnitZ;
                    }
                    _session.SyncForceFieldNowLocked(selected);
                }

                ImGuiInspector.EndPropertyTable();
            }
            ImGui.PopID();
        }

        private static bool FilterForceFieldMember(ForceFieldKind kind, ForceFieldShape shape, string name) => name switch
        {
            nameof(ForceFieldData.Radius) => shape == ForceFieldShape.Sphere,
            nameof(ForceFieldData.BoxHalfExtents) or nameof(ForceFieldData.BoxRotation2D) => shape == ForceFieldShape.Box,
            nameof(ForceFieldData.MinDistance) => kind is ForceFieldKind.PointRadial or ForceFieldKind.Vortex,
            nameof(ForceFieldData.InwardStrength) => kind == ForceFieldKind.Vortex,
            nameof(ForceFieldData.Frequency) => kind == ForceFieldKind.Turbulence,
            nameof(ForceFieldData.Direction) => kind != ForceFieldKind.PointRadial,
            _ => true,
        };

        private void ShowToast(string text, Vector4 color)
        {
            _statusToast = text;
            _statusToastColor = color;
            _statusToastExpireTime = ImGui.GetTime() + 2.5;
        }

        private static Vector4 GetPhaseColor(ParticleSpawnPhase phase) => phase switch
        {
            ParticleSpawnPhase.Core => CyberpunkTheme.NeonCyan,
            ParticleSpawnPhase.Pose => CyberpunkTheme.NeonGreen,
            ParticleSpawnPhase.Render => CyberpunkTheme.NeonMagenta,
            ParticleSpawnPhase.Behavior => CyberpunkTheme.AcidYellow,
            _ => new Vector4(0.72f, 0.50f, 1.0f, 1f),
        };

        private static DebugEmitterDraft? FindEmitter(List<DebugEmitterDraft> list, int id)
        {
            for (int i = 0; i < list.Count; i++) if (list[i].Id == id) return list[i];
            return list.Count > 0 ? list[0] : null;
        }

        private static DebugForceFieldDraft? FindField(List<DebugForceFieldDraft> list, int id)
        {
            for (int i = 0; i < list.Count; i++) if (list[i].Id == id) return list[i];
            return list.Count > 0 ? list[0] : null;
        }
    }
}
#endif
