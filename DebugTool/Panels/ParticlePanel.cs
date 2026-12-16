#if DEBUG
#nullable enable

using System;
using System.Collections.Generic;
using System.Numerics;
using Apotheosis.DebugTool.Core;
using Apotheosis.DebugTool.Gizmos;
using Apotheosis.DebugTool.Handles;
using Apotheosis.DebugTool.Panels.Particles;
using Apotheosis.DebugTool.Theme;
using Apotheosis.Runtime.Particles;
using Apotheosis.Runtime.Particles.Components;
using Apotheosis.Runtime.Particles.Core;
using Apotheosis.Runtime.Particles.Emitters;
using Apotheosis.Runtime.Particles.Fields;
using Apotheosis.Runtime.Rendering;
using Apotheosis.Runtime.Rendering.Commands;
using Apotheosis.Runtime.Utils;
using Hexa.NET.ImGui;
using Terraria;
using Terraria.ModLoader;
using XnaVec2 = Microsoft.Xna.Framework.Vector2;
using XnaVec3 = Microsoft.Xna.Framework.Vector3;

namespace Apotheosis.DebugTool.Panels
{
    /// <summary>ECS 多线程粒子系统诊断遥测与快速原型工作台面板（支持发射器/力场构建、静态资产反解析热覆盖、世界手柄拖拽与代码导出）。</summary>
    [NoJIT]
    internal sealed class ParticlePanel : IDebugPanel, IDebugHandlePanel
    {
        private static readonly string[] SimSpaceNames = { "World (世界空间)", "Local (局部空间)" };
        private static readonly string[] TargetNames = { "AfterTiles", "AfterProjectiles", "AfterDust" };
        private static readonly string[] ShapeNames = { "Point", "Circle", "Ring", "Box2D", "Sphere", "Cone2D", "Line" };
        private static readonly EmitterShapeKind[] ShapeValues =
        {
            EmitterShapeKind.Point, EmitterShapeKind.Circle, EmitterShapeKind.Ring,
            EmitterShapeKind.Box2D, EmitterShapeKind.Sphere, EmitterShapeKind.Cone2D, EmitterShapeKind.Line,
        };
        private static readonly string[] EaseNames = Enum.GetNames<EaseType>();
        private static readonly string[] BillboardNames = { "None (3D 自由翻滚)", "CameraFacing (面向屏幕)" };
        private static readonly string[] CollisionModeNames = { "Destroy (销毁)", "Bounce (弹性反弹)", "Stick (表面黏附)" };
        private static readonly string[] FieldKindNames = { "Directional (定向风)", "PointRadial (引力/斥力)", "Vortex (旋涡)", "Turbulence (湍流)" };
        private static readonly string[] FalloffNames = { "None (恒定)", "Linear (线性)", "Quadratic (二次)" };
        private static readonly string[] FieldShapeNames = { "Sphere (圆形/无限)", "Box (可旋转 2D 矩形)" };

        private readonly DebugParticleWorkbench _workbench = new();

        private double _avgStepMs;
        private double _peakStepMs;
        private int _staticEmitterSelectIdx;
        private int _staticFieldSelectIdx;
        private string? _statusToastText;
        private Vector4 _statusToastColor = CyberpunkTheme.NeonGreen;
        private double _statusToastExpireTime;

        public string Id => "particles";
        public string DisplayName => "粒子系统";
        public int Order => 12;

        public void OnUpdate(float deltaSeconds)
        {
            if (Main.dedServ)
                return;

            if (!Main.gameMenu)
            {
                ParticleRuntimeStats stats = ParticleManager.GetStats();
                _avgStepMs = _avgStepMs <= 0.0 ? stats.LastStepMs : _avgStepMs * 0.92 + stats.LastStepMs * 0.08;
                if (stats.LastStepMs > _peakStepMs)
                    _peakStepMs = stats.LastStepMs;
            }

            _workbench.OnUpdate();
        }

        public void OnDrawHandles(DebugHandleContext ctx) => _workbench.OnDrawHandles(ctx);

        public void OnWorldUnload() => _workbench.OnWorldUnload();

        public void OnUnload() => _workbench.OnUnload();

        public void OnDraw()
        {
            if (Main.dedServ)
                return;

            DrawTelemetrySection();
            DrawWorkbenchSection();
        }

        private void DrawTelemetrySection()
        {
            ParticleRuntimeStats stats = ParticleManager.GetStats();
            RenderTimingStats renderStats = RenderManager.Commands.GetLastFrameTotalStats();

            CyberpunkWidgets.SectionHeader("PARTICLE_TELEMETRY", ParticleManager.IsAvailable ? "WORKER_ONLINE" : "OFFLINE");

            float availW = ImGui.GetContentRegionAvail().X;
            float cardW = Math.Max(105f, (availW - 8f) * 0.5f);

            CyberpunkWidgets.MetricCard("TOTAL_PARTICLES", $"{stats.TotalParticles:N0}", CyberpunkTheme.NeonCyan, cardW);
            ImGui.SameLine(0f, 8f);
            Vector4 stepColor = stats.LastStepMs switch
            {
                < 2.0 => CyberpunkTheme.NeonGreen,
                < 6.0 => CyberpunkTheme.AcidYellow,
                _ => CyberpunkTheme.NeonMagenta
            };
            CyberpunkWidgets.MetricCard("WORKER_STEP_MS", $"{stats.LastStepMs:F3} ms", stepColor, cardW);

            CyberpunkWidgets.MetricCard("GLOBAL / INST", $"{stats.GlobalParticles:N0} / {stats.InstanceParticles:N0}", CyberpunkTheme.AcidYellow, cardW);
            ImGui.SameLine(0f, 8f);
            CyberpunkWidgets.MetricCard("ACTIVE / POOL", $"{stats.ActiveInstances} / {stats.PooledStoreSlots}", CyberpunkTheme.NeonMagenta, cardW);

            ImGui.TextUnformatted($"Avg: {_avgStepMs:F3} ms  |  Peak: {_peakStepMs:F3} ms  |  Steps: {stats.WorkerSteps}");
            ImGui.TextUnformatted($"Render Frame: DC={renderStats.DrawCallsIssued}  |  Instances={renderStats.InstancesDrawn:N0}");
            if (ImGui.SmallButton("重置峰值计时"))
            {
                _avgStepMs = 0.0;
                _peakStepMs = 0.0;
            }
        }

        private void DrawWorkbenchSection()
        {
            GizmoSettings gizmos = DebugToolRuntime.GizmoSettings;
            string workbenchStatus = "ENTER_WORLD";
            if (!Main.gameMenu)
                workbenchStatus = gizmos.Enabled ? "HANDLES_ON" : "HANDLES_OFF";
            CyberpunkWidgets.SectionHeader("PROTOTYPE_WORKBENCH", workbenchStatus);

            if (Main.gameMenu)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, CyberpunkTheme.TextMuted);
                ImGui.TextWrapped("进入世界后即可快速创建/编辑粒子发射器、力场并在画面中直接拖拽手柄调试。");
                ImGui.PopStyleColor();
                return;
            }

            // 手柄隶属于 Gizmos，直接复用概览面板中的 GizmoSettings.Enabled 开关
            ImGui.Checkbox("世界 Gizmos / 拖拽手柄 (同步概览开关)", ref gizmos.Enabled);

            if (ImGui.SmallButton("刷新静态扫描"))
                _workbench.Catalog.Refresh();
            ImGui.SameLine(0f, 8f);
            if (ImGui.SmallButton("清空工作台"))
            {
                lock (_workbench.SyncRoot)
                    _workbench.ClearAllLocked();
            }

            int overrideCount = _workbench.Overrides.ActiveOverrideCount;
            if (overrideCount > 0)
            {
                ImGui.SameLine(0f, 8f);
                ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.55f, 0.14f, 0.28f, 0.95f));
                ImGui.PushStyleColor(ImGuiCol.ButtonHovered, CyberpunkTheme.NeonMagenta);
                if (ImGui.SmallButton($"撤销全部覆盖 ({overrideCount})"))
                {
                    lock (_workbench.SyncRoot)
                        _workbench.RevertAllStaticOverridesLocked();
                    ShowToast("已撤销全部静态覆盖", CyberpunkTheme.AcidYellow);
                }
                ImGui.PopStyleColor(2);
            }

            if (_statusToastText is not null && ImGui.GetTime() < _statusToastExpireTime)
            {
                ImGui.Spacing();
                CyberpunkWidgets.StatusBadge(_statusToastText, _statusToastColor);
            }

            ImGui.PushStyleColor(ImGuiCol.Text, CyberpunkTheme.TextMuted);
            ImGui.TextWrapped("提示: 开启 Gizmos 后可在场景直接点击并拖拽 Unity 风格手柄（按住 Shift 对齐网格，收起面板仍可拖拽）。");
            ImGui.PopStyleColor();

            ImGui.Spacing();

            lock (_workbench.SyncRoot)
            {
                if (ImGui.BeginTabBar("##ParticleWorkbenchTabs"))
                {
                    if (ImGui.BeginTabItem($"粒子发射器 ({_workbench.EmittersUnsafe.Count})###TabEmitters"))
                    {
                        DrawEmitterTabLocked();
                        ImGui.EndTabItem();
                    }

                    if (ImGui.BeginTabItem($"粒子力场 ({_workbench.FieldsUnsafe.Count})###TabFields"))
                    {
                        DrawForceFieldTabLocked();
                        ImGui.EndTabItem();
                    }

                    ImGui.EndTabBar();
                }
            }
        }

        // ==================== 1. 粒子发射器列表与编辑器 ====================

        private void DrawEmitterTabLocked()
        {
            if (ImGui.Button("+ 新建自定义发射器"))
                _workbench.AddCustomEmitter();

            IReadOnlyList<StaticEmitterAsset> staticEmitters = _workbench.Catalog.Emitters;
            if (staticEmitters.Count > 0)
            {
                _staticEmitterSelectIdx = Math.Clamp(_staticEmitterSelectIdx, 0, staticEmitters.Count - 1);
                float comboW = Math.Max(140f, ImGui.GetContentRegionAvail().X - 118f);
                ImGui.SetNextItemWidth(comboW);
                StaticEmitterAsset curAsset = staticEmitters[_staticEmitterSelectIdx];
                string preview = _workbench.Overrides.IsEmitterOverridden(curAsset.Emitter) ? $"[已覆盖] {curAsset.DisplayName}" : curAsset.DisplayName;
                if (ImGui.BeginCombo("##StaticEmitterCombo", preview))
                {
                    for (int i = 0; i < staticEmitters.Count; i++)
                    {
                        StaticEmitterAsset a = staticEmitters[i];
                        bool sel = i == _staticEmitterSelectIdx;
                        string itemLabel = _workbench.Overrides.IsEmitterOverridden(a.Emitter) ? $"[已覆盖] {a.DisplayName}##se_{i}" : $"{a.DisplayName}##se_{i}";
                        if (ImGui.Selectable(itemLabel, sel))
                            _staticEmitterSelectIdx = i;
                    }
                    ImGui.EndCombo();
                }

                ImGui.SameLine(0f, 6f);
                if (ImGui.Button("导入编辑##AddStaticEm"))
                    _workbench.AddStaticEmitter(staticEmitters[_staticEmitterSelectIdx]);
            }
            else
            {
                ImGui.SameLine(0f, 8f);
                ImGui.PushStyleColor(ImGuiCol.Text, CyberpunkTheme.TextMuted);
                ImGui.TextUnformatted("(无静态 ParticleEmitter)");
                ImGui.PopStyleColor();
            }

            // 必须在 BeginChild 之前先解析选中项，避免列表子窗口滚出可视区顶部返回 false 时导致下方编辑器闪失并触发滚动回弹
            List<DebugEmitterEntry> list = _workbench.EmittersUnsafe;
            DebugEmitterEntry? selected = FindEmitterById(list, _workbench.SelectedEmitterId);
            DebugEmitterEntry? toRemove = null;

            if (ImGui.BeginChild("##EmitterListBox", new Vector2(-1f, 136f), ImGuiChildFlags.Borders))
            {
                if (list.Count == 0)
                {
                    ImGui.PushStyleColor(ImGuiCol.Text, CyberpunkTheme.TextMuted);
                    ImGui.TextUnformatted("列表为空，点击上方按钮添加发射器实例。");
                    ImGui.PopStyleColor();
                }
                else if (ImGui.BeginTable("##EmitterListTbl", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit))
                {
                    ImGui.TableSetupColumn("En", ImGuiTableColumnFlags.WidthFixed, 28f);
                    ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableSetupColumn("Act", ImGuiTableColumnFlags.WidthFixed, 118f);

                    for (int i = 0; i < list.Count; i++)
                    {
                        DebugEmitterEntry item = list[i];
                        bool isSel = item.UniqueId == _workbench.SelectedEmitterId;

                        ImGui.TableNextRow();
                        ImGui.PushID(item.UniqueId);

                        ImGui.TableSetColumnIndex(0);
                        ImGui.Checkbox("##en", ref item.Enabled);

                        ImGui.TableSetColumnIndex(1);
                        string tag = FormatEmitterTag(item);
                        if (ImGui.Selectable($"{tag} {item.Name}##sel", isSel))
                        {
                            _workbench.SelectedEmitterId = item.UniqueId;
                            selected = item;
                        }

                        ImGui.TableSetColumnIndex(2);
                        if (ImGui.SmallButton("爆发"))
                            _workbench.TriggerBurstLocked(item);
                        ImGui.SameLine(0f, 4f);
                        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, CyberpunkTheme.NeonMagenta);
                        if (ImGui.SmallButton("删除"))
                            toRemove = item;
                        ImGui.PopStyleColor();

                        ImGui.PopID();
                    }

                    ImGui.EndTable();
                }
            }
            ImGui.EndChild();

            if (toRemove is not null)
            {
                bool wasSelected = ReferenceEquals(selected, toRemove);
                _workbench.RemoveEmitterLocked(toRemove);
                if (wasSelected)
                    selected = FindEmitterById(list, _workbench.SelectedEmitterId);
            }

            if (selected is not null)
                DrawEmitterInspectorLocked(selected);
        }

        private void DrawEmitterInspectorLocked(DebugEmitterEntry e)
        {
            ImGui.Spacing();
            ImGui.PushID($"em_insp_{e.UniqueId}");

            ImGui.SetNextItemWidth(Math.Max(140f, ImGui.GetContentRegionAvail().X - 60f));
            ImGui.InputText("名称", ref e.Name, 48);

            // 通用工具栏
            if (ImGui.Button("移到玩家位置"))
                e.Position = DebugParticleWorkbench.GetDefaultSpawnWorldPos();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("将此发射器的世界坐标重置到当前玩家正上方");

            ImGui.SameLine(0f, 6f);
            if (ImGui.Button("复制实例"))
                _workbench.DuplicateEmitterLocked(e);

            ImGui.SameLine(0f, 6f);
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.00f, 0.34f, 0.44f, 0.95f));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.00f, 0.54f, 0.68f, 0.98f));
            if (ImGui.Button("导出 C# 代码"))
                CopyToClipboard(e.ExportCSharpCode(), "已复制发射器 C# 代码");
            ImGui.PopStyleColor(2);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("生成当前发射器配方的 C# 构造代码并复制到系统剪贴板");

            // 静态配置专属覆盖/撤销条
            if (e.IsStaticPreset && e.StaticEmitter is not null)
                DrawStaticEmitterOverrideBarLocked(e);

            if (!string.IsNullOrEmpty(e.LastError))
            {
                ImGui.PushStyleColor(ImGuiCol.Text, CyberpunkTheme.NeonMagenta);
                ImGui.TextWrapped($"构建错误: {e.LastError}");
                ImGui.PopStyleColor();
            }

            // 通用实时控制（零重建）
            Vector2 pos = new(e.Position.X, e.Position.Y);
            if (ImGui.DragFloat2("世界坐标 (XY)", ref pos, 1f))
                e.Position = new XnaVec2(pos.X, pos.Y);

            float rotDeg = e.RotationRad * (180f / MathF.PI);
            if (ImGui.SliderFloat("原点旋转 (°)", ref rotDeg, -180f, 180f, "%.1f"))
                e.RotationRad = rotDeg * (MathF.PI / 180f);

            ImGui.SliderFloat("速率倍率 (RateScale)", ref e.RateScale, 0f, 5f, "%.2f");
            ImGui.SliderFloat("时间倍率 (TimeScale)", ref e.TimeScale, 0f, 3f, "%.2f");

            int simSpaceIdx = e.SimulationSpace == ParticleSimulationSpace.Local ? 1 : 0;
            if (ImGui.Combo("模拟空间", ref simSpaceIdx, SimSpaceNames, SimSpaceNames.Length))
            {
                e.SimulationSpace = simSpaceIdx == 1 ? ParticleSimulationSpace.Local : ParticleSimulationSpace.World;
                e.NeedsInstanceRecreate = true;
            }

            if (ImGui.Checkbox("同步写入 Selective BloomMask", ref e.EmitToBloomMask))
                e.NeedsInstanceRecreate = true;
            if (e.EmitToBloomMask && !RenderManager.PostProcess.Bloom.Enabled)
            {
                ImGui.SameLine(0f, 8f);
                if (ImGui.SmallButton("启用 Bloom"))
                    RenderManager.PostProcess.Bloom.Enabled = true;
            }

            ImGui.SetNextItemWidth(110f);
            ImGui.DragInt("##burstCnt", ref e.ManualBurstCount, 1f, 1, 5000, "数量: %d");
            ImGui.SameLine(0f, 6f);
            if (ImGui.Button("立即手动爆发"))
                _workbench.TriggerBurstLocked(e);

            bool dirty = false;

            // 1. 调度与形状
            if (ImGui.CollapsingHeader("调度与发射形状 (Schedule & Shape)", ImGuiTreeNodeFlags.DefaultOpen))
            {
                dirty |= ImGui.SliderFloat("周期时长 (s)", ref e.Duration, 0.1f, 10f, "%.2f");
                dirty |= ImGui.Checkbox("循环发射 (Loop)", ref e.Loop);
                dirty |= ImGui.SliderFloat("启动延迟 (s)", ref e.StartDelay, 0f, 5f, "%.2f");
                dirty |= ImGui.SliderFloat("恒定速率 (/s)", ref e.RateOverTime, 0f, 3000f, "%.0f");
                dirty |= ImGui.SliderInt("单步发射上限", ref e.MaxParticlesPerTick, 16, 2048);

                dirty |= ImGui.Checkbox("启用定时爆发规则 (Burst)", ref e.EnableBurst);
                if (e.EnableBurst)
                {
                    ImGui.Indent(14f);
                    dirty |= ImGui.SliderFloat("爆发触发时刻 (s)", ref e.BurstTime, 0f, MathF.Max(0.1f, e.Duration), "%.2f");
                    dirty |= ImGui.DragInt("爆发最小数量", ref e.BurstMin, 1f, 1, 2000);
                    dirty |= ImGui.DragInt("爆发最大数量", ref e.BurstMax, 1f, 1, 2000);
                    dirty |= ImGui.SliderInt("循环次数", ref e.BurstCycles, 1, 10);
                    dirty |= ImGui.SliderFloat("爆发间隔 (s)", ref e.BurstInterval, 0f, 3f, "%.2f");
                    ImGui.Unindent(14f);
                }

                ImGui.Separator();
                int shapeIdx = Array.IndexOf(ShapeValues, e.ShapeKind);
                if (shapeIdx < 0) shapeIdx = 0;
                if (ImGui.Combo("发射形状", ref shapeIdx, ShapeNames, ShapeNames.Length))
                {
                    e.ShapeKind = ShapeValues[shapeIdx];
                    dirty = true;
                }

                switch (e.ShapeKind)
                {
                    case EmitterShapeKind.Circle:
                    case EmitterShapeKind.Sphere:
                        dirty |= ImGui.SliderFloat("半径", ref e.ShapeRadius, 2f, 500f, "%.1f");
                        dirty |= ImGui.Checkbox("仅从边缘/表面发射", ref e.EmitFromEdge);
                        break;

                    case EmitterShapeKind.Ring:
                        dirty |= ImGui.SliderFloat("内半径", ref e.ShapeInnerRadius, 0f, 450f, "%.1f");
                        dirty |= ImGui.SliderFloat("外半径", ref e.ShapeRadius, 4f, 500f, "%.1f");
                        break;

                    case EmitterShapeKind.Box2D:
                    {
                        Vector2 half = new(e.BoxHalfExtents.X, e.BoxHalfExtents.Y);
                        if (ImGui.DragFloat2("半宽高 (HalfExtents)", ref half, 1f, 4f, 600f))
                        {
                            e.BoxHalfExtents = new XnaVec2(MathF.Max(4f, half.X), MathF.Max(4f, half.Y));
                            dirty = true;
                        }
                        break;
                    }

                    case EmitterShapeKind.Cone2D:
                    {
                        float coneDeg = e.ConeAngleRad * (180f / MathF.PI);
                        if (ImGui.SliderFloat("锥心方向 (°)", ref coneDeg, -180f, 180f, "%.1f"))
                        {
                            e.ConeAngleRad = coneDeg * (MathF.PI / 180f);
                            dirty = true;
                        }
                        dirty |= ImGui.SliderFloat("半张角 (°)", ref e.ConeHalfSpreadDeg, 0f, 180f, "%.1f");
                        dirty |= ImGui.SliderFloat("底圆半径", ref e.ConeBaseRadius, 0f, 120f, "%.1f");
                        break;
                    }

                    case EmitterShapeKind.Line:
                    {
                        Vector2 p0 = new(e.LineStart.X, e.LineStart.Y);
                        Vector2 p1 = new(e.LineEnd.X, e.LineEnd.Y);
                        if (ImGui.DragFloat2("局部起点", ref p0, 1f)) { e.LineStart = new XnaVec2(p0.X, p0.Y); dirty = true; }
                        if (ImGui.DragFloat2("局部终点", ref p1, 1f)) { e.LineEnd = new XnaVec2(p1.X, p1.Y); dirty = true; }
                        break;
                    }
                }

                dirty |= ImGui.DragFloatRange2("初速度范围 (px/s)", ref e.SpeedMin, ref e.SpeedMax, 2f, 0f, 2000f, "Min: %.0f", "Max: %.0f");
                Vector2 velOff = new(e.ConstantVelocityOffset.X, e.ConstantVelocityOffset.Y);
                if (ImGui.DragFloat2("恒定速度偏移", ref velOff, 2f))
                {
                    e.ConstantVelocityOffset = new XnaVec2(velOff.X, velOff.Y);
                    dirty = true;
                }
                dirty |= ImGui.Checkbox("继承原点旋转方向", ref e.InheritOriginRotation);
            }

            // 2. 寿命与姿态
            if (ImGui.CollapsingHeader("寿命与姿态 (Life & Pose)"))
            {
                dirty |= ImGui.DragFloatRange2("存活寿命 (s)", ref e.LifeMin, ref e.LifeMax, 0.02f, 0.02f, 15f, "Min: %.2f", "Max: %.2f");
                dirty |= ImGui.DragFloatRange2("初始缩放范围", ref e.ScaleMin, ref e.ScaleMax, 0.02f, 0.05f, 8f, "Min: %.2f", "Max: %.2f");
                Vector2 mul = new(e.ScaleMultiplier.X, e.ScaleMultiplier.Y);
                if (ImGui.DragFloat2("非等比乘数 (XY)", ref mul, 0.02f, 0.05f, 8f))
                {
                    e.ScaleMultiplier = new XnaVec2(mul.X, mul.Y);
                    dirty = true;
                }

                dirty |= ImGui.Checkbox("启用 3D 姿态 (ParticlePose3D)", ref e.Use3DPose);
                dirty |= ImGui.Checkbox("随机初始旋转", ref e.RandomRotation);

                if (e.Use3DPose)
                {
                    int bbIdx = (int)e.BillboardMode;
                    if (ImGui.Combo("3D 朝向模式", ref bbIdx, BillboardNames, BillboardNames.Length))
                    {
                        e.BillboardMode = (ParticleBillboardMode)bbIdx;
                        dirty = true;
                    }
                    dirty |= ImGui.SliderFloat("伪透视强度", ref e.PerspectiveFactor, 0f, 0.008f, "%.4f");
                    Vector3 av3 = new(e.AngularVel3D.X, e.AngularVel3D.Y, e.AngularVel3D.Z);
                    if (ImGui.DragFloat3("3D 角速度幅值 (±rad/s)", ref av3, 0.1f, 0f, 20f))
                    {
                        e.AngularVel3D = new XnaVec3(MathF.Abs(av3.X), MathF.Abs(av3.Y), MathF.Abs(av3.Z));
                        dirty = true;
                    }
                }
                else
                {
                    if (!e.RandomRotation)
                        dirty |= ImGui.DragFloatRange2("初始旋转 (°)", ref e.RotationMinDeg, ref e.RotationMaxDeg, 1f, -360f, 360f);
                    dirty |= ImGui.DragFloatRange2("2D 角速度 (rad/s)", ref e.AngularVelMin, ref e.AngularVelMax, 0.1f, -20f, 20f);
                }
            }

            // 3. 渲染与颜色
            if (ImGui.CollapsingHeader("渲染与颜色 (Render & Color)"))
            {
                if (e.HasPreservedRenderModule)
                {
                    ImGui.PushStyleColor(ImGuiCol.Text, CyberpunkTheme.TextMuted);
                    ImGui.TextWrapped($"当前预设由保留的自定义 Shader 渲染模块接管（{e.GetPreservedRenderModuleSummary()}），不走默认 Quad 贴图与配色配置。");
                    ImGui.PopStyleColor();
                }
                else
                {
                    if (e.PreservedMaterialHandle.IsValid)
                        dirty |= ImGui.Checkbox("保持原静态材质（取消后可替换下方贴图与混合模式）", ref e.UsePreservedMaterial);

                    if (!e.UsePreservedMaterial)
                    {
                        dirty |= ImGui.Combo("内置贴图", ref e.TexturePresetIndex, DebugParticleTextureCatalog.PresetLabels, DebugParticleTextureCatalog.PresetLabels.Length);
                        dirty |= ImGui.InputText("自定义贴图路径 (可选)", ref e.CustomTexturePath, 128);
                        dirty |= ImGui.Checkbox("Additive 加法混合（取消为 AlphaBlend）", ref e.AdditiveBlend);
                    }

                    if (ImGui.Combo("渲染层级", ref e.RenderTargetIndex, TargetNames, TargetNames.Length))
                    {
                        e.PreservedCustomTarget = null;
                        dirty = true;
                    }

                    Vector2 sz = new(e.BaseSize.X, e.BaseSize.Y);
                    if (ImGui.DragFloat2("基础尺寸 (px)", ref sz, 0.5f, 1f, 512f))
                    {
                        e.BaseSize = new XnaVec2(MathF.Max(1f, sz.X), MathF.Max(1f, sz.Y));
                        dirty = true;
                    }

                    dirty |= ImGui.ColorEdit4("起始 HDR 颜色 A", ref e.StartColorMin, ImGuiColorEditFlags.Float | ImGuiColorEditFlags.Hdr);
                    dirty |= ImGui.Checkbox("起始颜色在 A/B 间随机插值", ref e.UseRandomStartColor);
                    if (e.UseRandomStartColor)
                        dirty |= ImGui.ColorEdit4("起始 HDR 颜色 B", ref e.StartColorMax, ImGuiColorEditFlags.Float | ImGuiColorEditFlags.Hdr);
                }
            }

            // 4. 行为模块栈
            if (ImGui.CollapsingHeader("行为模块 (Behavior Modules)"))
            {
                dirty |= ImGui.Checkbox("重力加速度 (Gravity)", ref e.UseGravity);
                if (e.UseGravity)
                {
                    ImGui.Indent(14f);
                    Vector2 g = new(e.Gravity.X, e.Gravity.Y);
                    if (ImGui.DragFloat2("加速度 (px/s²)", ref g, 5f)) { e.Gravity = new XnaVec2(g.X, g.Y); dirty = true; }
                    ImGui.Unindent(14f);
                }

                dirty |= ImGui.Checkbox("空气阻尼 (Drag)", ref e.UseDrag);
                if (e.UseDrag)
                {
                    ImGui.Indent(14f);
                    dirty |= ImGui.SliderFloat("线性阻尼", ref e.LinearDrag, 0f, 10f, "%.2f");
                    dirty |= ImGui.SliderFloat("角速度阻尼", ref e.AngularDrag, 0f, 10f, "%.2f");
                    ImGui.Unindent(14f);
                }

                dirty |= ImGui.Checkbox("寿命颜色渐变 (ColorOverLife)", ref e.UseColorOverLife);
                if (e.UseColorOverLife)
                {
                    ImGui.Indent(14f);
                    dirty |= ImGui.ColorEdit4("末期 HDR 颜色", ref e.EndColor, ImGuiColorEditFlags.Float | ImGuiColorEditFlags.Hdr);
                    int ce = (int)e.ColorEase;
                    if (ImGui.Combo("颜色缓动##colEase", ref ce, EaseNames, EaseNames.Length)) { e.ColorEase = (EaseType)ce; dirty = true; }
                    ImGui.Unindent(14f);
                }

                dirty |= ImGui.Checkbox("寿命缩放渐变 (ScaleOverLife)", ref e.UseScaleOverLife);
                if (e.UseScaleOverLife)
                {
                    ImGui.Indent(14f);
                    dirty |= ImGui.SliderFloat("末期缩放倍率", ref e.EndScale, 0f, 4f, "%.2f");
                    int se = (int)e.ScaleEase;
                    if (ImGui.Combo("缩放缓动##sclEase", ref se, EaseNames, EaseNames.Length)) { e.ScaleEase = (EaseType)se; dirty = true; }
                    ImGui.Unindent(14f);
                }

                if (!e.Use3DPose)
                {
                    dirty |= ImGui.Checkbox("速度朝向对齐与拉伸 (VelocityAlign)", ref e.UseVelocityAlign);
                    if (e.UseVelocityAlign)
                    {
                        ImGui.Indent(14f);
                        dirty |= ImGui.SliderFloat("角度偏移 (°)", ref e.VelocityAlignRotOffsetDeg, -180f, 180f, "%.0f");
                        dirty |= ImGui.SliderFloat("速度拉伸系数", ref e.VelocityAlignStretch, 0f, 0.02f, "%.4f");
                        dirty |= ImGui.SliderFloat("最小触发速率²", ref e.VelocityAlignMinSpeedSq, 0.1f, 200f, "%.1f");
                        ImGui.Unindent(14f);
                    }
                }

                dirty |= ImGui.Checkbox("响应粒子力场 (FieldReceiver)", ref e.UseFieldReceiver);
                if (e.UseFieldReceiver)
                {
                    ImGui.Indent(14f);
                    dirty |= ImGui.SliderFloat("受力倍率", ref e.FieldForceScale, 0f, 4f, "%.2f");
                    dirty |= DrawFieldMaskCheckboxes("em_mask", ref e.FieldMask);
                    ImGui.Unindent(14f);
                }

                dirty |= ImGui.Checkbox("Terraria 物块碰撞 (TileCollision)", ref e.UseTileCollision);
                if (e.UseTileCollision)
                {
                    ImGui.Indent(14f);
                    int cm = (int)e.CollisionMode;
                    if (ImGui.Combo("碰撞模式", ref cm, CollisionModeNames, CollisionModeNames.Length)) { e.CollisionMode = (ParticleTileCollisionMode)cm; dirty = true; }
                    dirty |= ImGui.SliderFloat("弹性系数", ref e.CollisionRestitution, 0f, 1f, "%.2f");
                    dirty |= ImGui.SliderFloat("摩擦系数", ref e.CollisionFriction, 0f, 1f, "%.2f");
                    dirty |= ImGui.SliderFloat("碰撞半径", ref e.CollisionRadius, 0.5f, 16f, "%.1f");
                    dirty |= ImGui.SliderInt("最大反弹次数 (0=无限)", ref e.CollisionMaxBounces, 0, 16);
                    ImGui.Unindent(14f);
                }
            }

            DrawCodePreviewNode("预览导出代码##em_code", e.ExportCSharpCode);

            if (dirty)
            {
                e.NeedsRebuild = true;
                e.HasLocalEdits = true;
            }

            ImGui.PopID();
        }

        private void DrawStaticEmitterOverrideBarLocked(DebugEmitterEntry e)
        {
            bool overridden = _workbench.Overrides.IsEmitterOverridden(e.StaticEmitter);

            ImGui.Spacing();
            ImGui.PushStyleColor(ImGuiCol.Text, CyberpunkTheme.TextMuted);
            ImGui.TextUnformatted($"静态源: {e.StaticSourceLabel}");
            ImGui.PopStyleColor();
            ImGui.SameLine(0f, 8f);
            if (overridden && e.HasLocalEdits)
                CyberpunkWidgets.StatusBadge("已覆盖 · 有新改动", CyberpunkTheme.AcidYellow);
            else if (overridden)
                CyberpunkWidgets.StatusBadge("已覆盖生效", CyberpunkTheme.NeonGreen);
            else if (e.HasLocalEdits)
                CyberpunkWidgets.StatusBadge("未应用修改", CyberpunkTheme.AcidYellow);
            else
                CyberpunkWidgets.StatusBadge("原配置", CyberpunkTheme.TextMuted);

            if (e.PreservedExtraModules.Count > 0 || e.PreservedExtraRules.Count > 0)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, CyberpunkTheme.TextMuted);
                ImGui.TextWrapped($"已自动保留 {e.PreservedExtraModules.Count} 个自定义模块、{e.PreservedExtraRules.Count} 条扩展规则，重烘焙时将原样带回。");
                ImGui.PopStyleColor();
            }

            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.10f, 0.42f, 0.24f, 0.95f));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.16f, 0.62f, 0.34f, 0.98f));
            if (ImGui.Button("覆盖静态配置##ov_em"))
            {
                if (_workbench.ApplyStaticEmitterOverrideLocked(e))
                    ShowToast($"已覆盖 {e.StaticSourceLabel}", CyberpunkTheme.NeonGreen);
            }
            ImGui.PopStyleColor(2);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("立即将当前参数热覆盖至原静态 ParticleEmitter，游戏内已引用的特效实时生效");

            ImGui.SameLine(0f, 6f);
            ImGui.BeginDisabled(!overridden);
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.50f, 0.14f, 0.24f, 0.95f));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, CyberpunkTheme.NeonMagenta);
            if (ImGui.Button("撤销覆盖##rev_em"))
            {
                _workbench.RevertStaticEmitterOverrideLocked(e);
                ShowToast($"已撤销 {e.StaticSourceLabel} 覆盖", CyberpunkTheme.AcidYellow);
            }
            ImGui.PopStyleColor(2);
            ImGui.EndDisabled();

            ImGui.SameLine(0f, 6f);
            if (ImGui.Button("还原原参数##rst_em"))
            {
                _workbench.ResetStaticEmitterParamsLocked(e);
                ShowToast("已从原静态定义重新解析", CyberpunkTheme.NeonCyan);
            }

            ImGui.Separator();
        }

        // ==================== 2. 粒子力场列表与编辑器 ====================

        private void DrawForceFieldTabLocked()
        {
            if (ImGui.Button("+ 旋涡")) _workbench.AddForceFieldPreset(ForceFieldKind.Vortex);
            ImGui.SameLine(0f, 6f);
            if (ImGui.Button("+ 引力/斥力")) _workbench.AddForceFieldPreset(ForceFieldKind.PointRadial);
            ImGui.SameLine(0f, 6f);
            if (ImGui.Button("+ 定向风")) _workbench.AddForceFieldPreset(ForceFieldKind.Directional);
            ImGui.SameLine(0f, 6f);
            if (ImGui.Button("+ 湍流")) _workbench.AddForceFieldPreset(ForceFieldKind.Turbulence);

            IReadOnlyList<StaticForceFieldAsset> staticFields = _workbench.Catalog.ForceFields;
            if (staticFields.Count > 0)
            {
                _staticFieldSelectIdx = Math.Clamp(_staticFieldSelectIdx, 0, staticFields.Count - 1);
                ImGui.SetNextItemWidth(Math.Max(140f, ImGui.GetContentRegionAvail().X - 118f));
                StaticForceFieldAsset curField = staticFields[_staticFieldSelectIdx];
                string preview = _workbench.Overrides.IsForceFieldOverridden(curField.SourcePath) ? $"[已覆盖] {curField.DisplayName}" : curField.DisplayName;
                if (ImGui.BeginCombo("##StaticFieldCombo", preview))
                {
                    for (int i = 0; i < staticFields.Count; i++)
                    {
                        StaticForceFieldAsset a = staticFields[i];
                        bool sel = i == _staticFieldSelectIdx;
                        string label = _workbench.Overrides.IsForceFieldOverridden(a.SourcePath) ? $"[已覆盖] {a.DisplayName}##sf_{i}" : $"{a.DisplayName}##sf_{i}";
                        if (ImGui.Selectable(label, sel))
                            _staticFieldSelectIdx = i;
                    }
                    ImGui.EndCombo();
                }

                ImGui.SameLine(0f, 6f);
                if (ImGui.Button("导入编辑##AddStaticFf"))
                    _workbench.AddStaticForceField(staticFields[_staticFieldSelectIdx]);
            }
            else
            {
                ImGui.PushStyleColor(ImGuiCol.Text, CyberpunkTheme.TextMuted);
                ImGui.TextUnformatted("(无静态 ForceFieldData 预设)");
                ImGui.PopStyleColor();
            }

            // 必须在 BeginChild 之前先解析选中项，避免列表滚出视野时下方编辑器消失触发滚动回弹
            List<DebugForceFieldEntry> list = _workbench.FieldsUnsafe;
            DebugForceFieldEntry? selected = FindFieldById(list, _workbench.SelectedFieldId);
            DebugForceFieldEntry? toRemove = null;

            if (ImGui.BeginChild("##FieldListBox", new Vector2(-1f, 136f), ImGuiChildFlags.Borders))
            {
                if (list.Count == 0)
                {
                    ImGui.PushStyleColor(ImGuiCol.Text, CyberpunkTheme.TextMuted);
                    ImGui.TextUnformatted("列表为空，点击上方快捷按钮添加力场实例。");
                    ImGui.PopStyleColor();
                }
                else if (ImGui.BeginTable("##FieldListTbl", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit))
                {
                    ImGui.TableSetupColumn("En", ImGuiTableColumnFlags.WidthFixed, 28f);
                    ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableSetupColumn("Act", ImGuiTableColumnFlags.WidthFixed, 60f);

                    for (int i = 0; i < list.Count; i++)
                    {
                        DebugForceFieldEntry item = list[i];
                        bool isSel = item.UniqueId == _workbench.SelectedFieldId;

                        ImGui.TableNextRow();
                        ImGui.PushID(item.UniqueId);

                        ImGui.TableSetColumnIndex(0);
                        ImGui.Checkbox("##en", ref item.Enabled);

                        ImGui.TableSetColumnIndex(1);
                        string tag = FormatFieldTag(item);
                        if (ImGui.Selectable($"{tag} {item.Name} [{item.Data.Kind}]##sel", isSel))
                        {
                            _workbench.SelectedFieldId = item.UniqueId;
                            selected = item;
                        }

                        ImGui.TableSetColumnIndex(2);
                        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, CyberpunkTheme.NeonMagenta);
                        if (ImGui.SmallButton("删除"))
                            toRemove = item;
                        ImGui.PopStyleColor();

                        ImGui.PopID();
                    }

                    ImGui.EndTable();
                }
            }
            ImGui.EndChild();

            if (toRemove is not null)
            {
                bool wasSelected = ReferenceEquals(selected, toRemove);
                _workbench.RemoveFieldLocked(toRemove);
                if (wasSelected)
                    selected = FindFieldById(list, _workbench.SelectedFieldId);
            }

            if (selected is not null)
                DrawForceFieldInspectorLocked(selected);
        }

        private void DrawForceFieldInspectorLocked(DebugForceFieldEntry f)
        {
            ImGui.Spacing();
            ImGui.PushID($"ff_insp_{f.UniqueId}");

            ImGui.SetNextItemWidth(Math.Max(140f, ImGui.GetContentRegionAvail().X - 60f));
            ImGui.InputText("名称", ref f.Name, 48);

            if (ImGui.Button("移到玩家位置"))
                f.Position2D = DebugParticleWorkbench.GetDefaultSpawnWorldPos();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("将此力场中心移动到当前玩家正上方");

            ImGui.SameLine(0f, 6f);
            if (ImGui.Button("复制实例"))
                _workbench.DuplicateFieldLocked(f);

            ImGui.SameLine(0f, 6f);
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.00f, 0.34f, 0.44f, 0.95f));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.00f, 0.54f, 0.68f, 0.98f));
            if (ImGui.Button("导出 C# 代码"))
                CopyToClipboard(f.ExportCSharpCode(), "已复制力场 C# 代码");
            ImGui.PopStyleColor(2);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("生成当前力场参数的 C# 构造代码并复制到系统剪贴板");

            if (f.StaticAsset is { } staticAsset)
                DrawStaticFieldOverrideBarLocked(f, in staticAsset);

            if (!string.IsNullOrEmpty(f.LastError))
            {
                ImGui.PushStyleColor(ImGuiCol.Text, CyberpunkTheme.NeonMagenta);
                ImGui.TextWrapped(f.LastError);
                ImGui.PopStyleColor();
            }

            bool edited = false;

            int kindIdx = (int)f.Data.Kind;
            if (ImGui.Combo("力场类型", ref kindIdx, FieldKindNames, FieldKindNames.Length))
            {
                ForceFieldKind newKind = (ForceFieldKind)kindIdx;
                f.Data.Kind = newKind;
                if (newKind == ForceFieldKind.Vortex)
                    f.Data.Direction = XnaVec3.UnitZ;
                else if (newKind == ForceFieldKind.Turbulence)
                {
                    f.Data.Direction = new XnaVec3(1f, 1f, 0f);
                    if (f.Data.Frequency <= 0f) f.Data.Frequency = 0.018f;
                }
                else if (newKind == ForceFieldKind.Directional)
                {
                    f.SyncDirectionFromAngle();
                }
                edited = true;
            }

            Vector2 pos = new(f.Data.Position.X, f.Data.Position.Y);
            if (ImGui.DragFloat2("中心坐标 (XY)", ref pos, 1f))
                f.Position2D = new XnaVec2(pos.X, pos.Y);

            edited |= ImGui.SliderFloat("主强度 (px/s²)", ref f.Data.Strength, -4000f, 4000f, "%.0f");

            switch (f.Data.Kind)
            {
                case ForceFieldKind.Directional:
                {
                    float deg = f.DirectionAngleRad * (180f / MathF.PI);
                    if (ImGui.SliderFloat("风向角度 (°)", ref deg, -180f, 180f, "%.1f"))
                    {
                        f.DirectionAngleRad = deg * (MathF.PI / 180f);
                        f.SyncDirectionFromAngle();
                        edited = true;
                    }
                    break;
                }

                case ForceFieldKind.PointRadial:
                    edited |= ImGui.SliderFloat("中心最小钳位距离", ref f.Data.MinDistance, 4f, 120f, "%.1f");
                    break;

                case ForceFieldKind.Vortex:
                    edited |= ImGui.SliderFloat("向心拉力 (正吸负甩)", ref f.Data.InwardStrength, -3000f, 3000f, "%.0f");
                    edited |= ImGui.SliderFloat("中心最小钳位距离", ref f.Data.MinDistance, 4f, 120f, "%.1f");
                    break;

                case ForceFieldKind.Turbulence:
                    edited |= ImGui.SliderFloat("空间频率", ref f.Data.Frequency, 0.002f, 0.08f, "%.4f");
                    break;
            }

            int falloffIdx = (int)f.Data.Falloff;
            if (ImGui.Combo("衰减曲线", ref falloffIdx, FalloffNames, FalloffNames.Length))
            {
                f.Data.Falloff = (ForceFieldFalloff)falloffIdx;
                edited = true;
            }

            int shapeIdx = (int)f.Data.Shape;
            if (ImGui.Combo("作用域形状", ref shapeIdx, FieldShapeNames, FieldShapeNames.Length))
            {
                f.Data.Shape = (ForceFieldShape)shapeIdx;
                if (f.Data.Shape == ForceFieldShape.Box && (f.Data.BoxHalfExtents.X <= 0f || f.Data.BoxHalfExtents.Y <= 0f))
                    f.BoxHalfExtents2D = new XnaVec2(220f, 100f);
                edited = true;
            }

            if (f.Data.Shape == ForceFieldShape.Box)
            {
                Vector2 half = new(f.Data.BoxHalfExtents.X, f.Data.BoxHalfExtents.Y);
                if (ImGui.DragFloat2("矩形半宽高", ref half, 2f, 8f, 1500f))
                {
                    f.BoxHalfExtents2D = new XnaVec2(half.X, half.Y);
                    edited = true;
                }

                float rotDeg = f.Data.BoxRotation2D * (180f / MathF.PI);
                if (ImGui.SliderFloat("矩形旋转角 (°)", ref rotDeg, -180f, 180f, "%.1f"))
                {
                    f.Data.BoxRotation2D = rotDeg * (MathF.PI / 180f);
                    edited = true;
                }
            }
            else
            {
                edited |= ImGui.SliderFloat("作用半径 (0=无限)", ref f.Data.Radius, 0f, 1200f, "%.0f");
            }

            ImGui.Separator();
            edited |= DrawFieldMaskCheckboxes("ff_mask", ref f.Data.Mask);

            if (edited)
                f.HasLocalEdits = true;

            DrawCodePreviewNode("预览导出代码##ff_code", f.ExportCSharpCode);

            ImGui.PopID();
        }

        private void DrawStaticFieldOverrideBarLocked(DebugForceFieldEntry f, in StaticForceFieldAsset asset)
        {
            bool overridden = _workbench.Overrides.IsForceFieldOverridden(asset.SourcePath);

            ImGui.Spacing();
            ImGui.PushStyleColor(ImGuiCol.Text, CyberpunkTheme.TextMuted);
            ImGui.TextUnformatted($"静态源: {asset.SourcePath}");
            ImGui.PopStyleColor();
            ImGui.SameLine(0f, 8f);
            if (!asset.CanOverrideRuntime)
                CyberpunkWidgets.StatusBadge("只读(仅预览/导出)", CyberpunkTheme.TextMuted);
            else if (overridden && f.HasLocalEdits)
                CyberpunkWidgets.StatusBadge("已覆盖 · 有新改动", CyberpunkTheme.AcidYellow);
            else if (overridden)
                CyberpunkWidgets.StatusBadge("已覆盖生效", CyberpunkTheme.NeonGreen);
            else if (f.HasLocalEdits)
                CyberpunkWidgets.StatusBadge("未应用修改", CyberpunkTheme.AcidYellow);
            else
                CyberpunkWidgets.StatusBadge("原配置", CyberpunkTheme.TextMuted);

            ImGui.BeginDisabled(!asset.CanOverrideRuntime);
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.10f, 0.42f, 0.24f, 0.95f));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.16f, 0.62f, 0.34f, 0.98f));
            if (ImGui.Button("覆盖静态配置##ov_ff"))
            {
                if (_workbench.ApplyStaticFieldOverrideLocked(f))
                    ShowToast($"已覆盖 {asset.SourcePath}", CyberpunkTheme.NeonGreen);
            }
            ImGui.PopStyleColor(2);
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled) && !asset.CanOverrideRuntime)
                ImGui.SetTooltip("该静态力场为 readonly 字段或只读计算属性，无法在运行时写回，请点击“导出 C# 代码”");

            ImGui.SameLine(0f, 6f);
            ImGui.BeginDisabled(!overridden);
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.50f, 0.14f, 0.24f, 0.95f));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, CyberpunkTheme.NeonMagenta);
            if (ImGui.Button("撤销覆盖##rev_ff"))
            {
                if (_workbench.RevertStaticFieldOverrideLocked(f))
                    ShowToast($"已撤销 {asset.SourcePath} 覆盖", CyberpunkTheme.AcidYellow);
            }
            ImGui.PopStyleColor(2);
            ImGui.EndDisabled();

            ImGui.SameLine(0f, 6f);
            if (ImGui.Button("还原原参数##rst_ff"))
            {
                _workbench.ResetStaticFieldParamsLocked(f);
                ShowToast("已还原为原静态力场参数", CyberpunkTheme.NeonCyan);
            }

            ImGui.Separator();
        }

        // ==================== 通用辅助 UI ====================

        private string FormatEmitterTag(DebugEmitterEntry item)
        {
            if (!item.IsStaticPreset)
                return "[自]";
            if (_workbench.Overrides.IsEmitterOverridden(item.StaticEmitter))
                return item.HasLocalEdits ? "[静*改]" : "[静*覆]";
            return item.HasLocalEdits ? "[静·改]" : "[静]";
        }

        private string FormatFieldTag(DebugForceFieldEntry item)
        {
            if (!item.IsStaticPreset)
                return "[自]";
            if (_workbench.Overrides.IsForceFieldOverridden(item.StaticSourceLabel))
                return item.HasLocalEdits ? "[静*改]" : "[静*覆]";
            return item.HasLocalEdits ? "[静·改]" : "[静]";
        }

        private void DrawCodePreviewNode(string headerLabel, Func<string> codeProvider)
        {
            ImGui.Spacing();
            if (ImGui.CollapsingHeader(headerLabel))
            {
                string code = codeProvider();
                if (ImGui.SmallButton("一键复制到剪贴板##cp_prev"))
                    CopyToClipboard(code, "已复制 C# 代码");

                ImGui.PushStyleColor(ImGuiCol.Text, CyberpunkTheme.NeonGreen);
                ImGui.TextWrapped(code);
                ImGui.PopStyleColor();
            }
        }

        private static bool DrawFieldMaskCheckboxes(string idPrefix, ref ParticleFieldMask mask)
        {
            bool changed = false;
            ImGui.PushStyleColor(ImGuiCol.Text, CyberpunkTheme.TextMuted);
            ImGui.TextUnformatted("力场掩码:");
            ImGui.PopStyleColor();
            ImGui.SameLine(0f, 8f);
            if (ImGui.SmallButton($"全选##{idPrefix}_all")) { mask = ParticleFieldMask.All; changed = true; }
            ImGui.SameLine(0f, 6f);
            if (ImGui.SmallButton($"清空##{idPrefix}_none")) { mask = ParticleFieldMask.None; changed = true; }

            changed |= MaskFlagCheckbox("Wind", ParticleFieldMask.Wind, idPrefix, ref mask, sameLine: false);
            changed |= MaskFlagCheckbox("GravityWell", ParticleFieldMask.GravityWell, idPrefix, ref mask, sameLine: true);
            changed |= MaskFlagCheckbox("Shockwave", ParticleFieldMask.Shockwave, idPrefix, ref mask, sameLine: true);
            changed |= MaskFlagCheckbox("Vortex", ParticleFieldMask.Vortex, idPrefix, ref mask, sameLine: false);
            changed |= MaskFlagCheckbox("Turbulence", ParticleFieldMask.Turbulence, idPrefix, ref mask, sameLine: true);
            changed |= MaskFlagCheckbox("Magic", ParticleFieldMask.Magic, idPrefix, ref mask, sameLine: true);
            return changed;
        }

        private static bool MaskFlagCheckbox(string label, ParticleFieldMask flag, string idPrefix, ref ParticleFieldMask mask, bool sameLine)
        {
            if (sameLine)
                ImGui.SameLine(0f, 10f);

            bool has = (mask & flag) != 0;
            if (!ImGui.Checkbox($"{label}##{idPrefix}_{label}", ref has))
                return false;

            mask = has ? (mask | flag) : (mask & ~flag);
            return true;
        }

        private void CopyToClipboard(string code, string badgeText)
        {
            ImGui.SetClipboardText(code);
            ShowToast(badgeText, CyberpunkTheme.NeonGreen);
        }

        private void ShowToast(string text, Vector4 color)
        {
            _statusToastText = text;
            _statusToastColor = color;
            _statusToastExpireTime = ImGui.GetTime() + 2.5;
        }

        private static DebugEmitterEntry? FindEmitterById(List<DebugEmitterEntry> list, int id)
        {
            for (int i = 0; i < list.Count; i++)
                if (list[i].UniqueId == id) return list[i];
            return null;
        }

        private static DebugForceFieldEntry? FindFieldById(List<DebugForceFieldEntry> list, int id)
        {
            for (int i = 0; i < list.Count; i++)
                if (list[i].UniqueId == id) return list[i];
            return null;
        }
    }
}
#endif
