#if DEBUG
#nullable enable

using System;
using System.Numerics;
using Apotheosis.DebugTool.Core;
using Apotheosis.DebugTool.Inspector;
using Apotheosis.DebugTool.Theme;
using Apotheosis.Runtime.Rendering;
using Apotheosis.Runtime.Rendering.PostProcess;
using Hexa.NET.ImGui;
using Terraria.ModLoader;

namespace Apotheosis.DebugTool.Panels
{
    /// <summary>后处理系统遥测与实时调参面板。</summary>
    [NoJIT]
    internal sealed class PostProcessPanel : IDebugPanel
    {
        private static readonly Func<string, bool> HideEnabledFilter = static name => name != nameof(BloomSettings.Enabled);

        public string Id => "post_process";
        public string DisplayName => "后处理";
        public int Order => 15;

        public void OnDraw()
        {
            PostProcessModule pp = RenderManager.PostProcess;
            PostProcessStats stats = pp.GetLastStats();

            CyberpunkWidgets.SectionHeader("POST_PROCESS_TELEMETRY", stats.ExecutedLastFrame ? "ACTIVE" : "IDLE");

            float availW = ImGui.GetContentRegionAvail().X;
            float cardW = Math.Max(105f, (availW - 8f) * 0.5f);

            CyberpunkWidgets.MetricCard("STATUS", stats.ExecutedLastFrame ? "ACTIVE" : "IDLE",
                stats.ExecutedLastFrame ? CyberpunkTheme.NeonGreen : CyberpunkTheme.TextMuted, cardW);
            ImGui.SameLine(0f, 8f);
            CyberpunkWidgets.MetricCard("PASSES", $"{stats.PassCount}", CyberpunkTheme.NeonCyan, cardW);

            CyberpunkWidgets.MetricCard("BLOOM_MIPS", $"{stats.BloomMipLevelsUsed}", CyberpunkTheme.AcidYellow, cardW);
            ImGui.SameLine(0f, 8f);
            CyberpunkWidgets.MetricCard("HDR_FORMAT", stats.EffectiveHdrFormat.ToString(), CyberpunkTheme.NeonMagenta, cardW);

            ImGui.TextUnformatted(
                $"Bloom: {(stats.BloomExecuted ? "ON" : "-")}  |  " +
                $"Distort: {(stats.DistortionExecuted ? "ON" : "-")}  |  " +
                $"ColorAdj: {(stats.ColorAdjustmentsExecuted ? "ON" : "-")}  |  " +
                $"SplitTone: {(stats.SplitToningExecuted ? "ON" : "-")}");

            if (ImGui.Button("全部重置为默认"))
                pp.ResetAllSettings();

            // 1. Selective Pyramid Bloom
            (string bloomBadge, Vector4 bloomBadgeColor) = ResolveBadge(pp.Bloom.Enabled, pp.Bloom.IsEffective, stats.BloomExecuted, "IDLE", CyberpunkTheme.AcidYellow);
            if (DrawSettingsGroup("1_SELECTIVE_BLOOM", "bloom", pp.Bloom, pp.Bloom.Enabled, "启用 Bloom", bloomBadge, bloomBadgeColor, pp.Bloom.Reset, out bool nextBloomEnabled))
                pp.Bloom.Enabled = nextBloomEnabled;

            // 2. Distortion
            (string distortBadge, Vector4 distortBadgeColor) = ResolveBadge(pp.Distortion.Enabled, pp.Distortion.IsEffective, stats.DistortionExecuted,
                "IDLE", CyberpunkTheme.AcidYellow, pp.IsDistortionSupported);
            if (DrawSettingsGroup("2_DISTORTION_FP16", "distortion", pp.Distortion, pp.Distortion.Enabled, "启用扭曲", distortBadge, distortBadgeColor, pp.Distortion.Reset, out bool nextDistortEnabled,
                !pp.IsDistortionSupported ? "当前显卡不支持有符号浮点 RT，扭曲通道已自动禁用。" : null))
                pp.Distortion.Enabled = nextDistortEnabled;

            // 3. Color Adjustments
            (string colorBadge, Vector4 colorBadgeColor) = ResolveBadge(pp.ColorAdjustments.Enabled, pp.ColorAdjustments.IsActive, stats.ColorAdjustmentsExecuted, "NEUTRAL", CyberpunkTheme.TextMuted);
            if (DrawSettingsGroup("3_COLOR_ADJUSTMENTS", "color_adj", pp.ColorAdjustments, pp.ColorAdjustments.Enabled, "启用颜色调整", colorBadge, colorBadgeColor, pp.ColorAdjustments.Reset,
                out bool nextColorEnabled))
                pp.ColorAdjustments.Enabled = nextColorEnabled;

            // 4. Split Toning
            (string splitBadge, Vector4 splitBadgeColor) = ResolveBadge(pp.SplitToning.Enabled, pp.SplitToning.IsActive, stats.SplitToningExecuted, "NEUTRAL", CyberpunkTheme.TextMuted);
            if (DrawSettingsGroup("4_SPLIT_TONING", "split_toning", pp.SplitToning, pp.SplitToning.Enabled, "启用分离色调", splitBadge, splitBadgeColor, pp.SplitToning.Reset, out bool nextSplitEnabled))
                pp.SplitToning.Enabled = nextSplitEnabled;
        }

        private static (string Text, Vector4 Color) ResolveBadge(bool enabled, bool isConfiguredActive, bool executedLastFrame, string standbyLabel, Vector4 standbyColor, bool supported = true)
        {
            if (!supported)
                return ("UNSUPPORTED", CyberpunkTheme.NeonMagenta);
            if (!enabled)
                return ("OFF", CyberpunkTheme.TextMuted);
            if (executedLastFrame)
                return ("ACTIVE", CyberpunkTheme.NeonGreen);
            if (isConfiguredActive)
                return ("IDLE", CyberpunkTheme.AcidYellow);
            return (standbyLabel, standbyColor);
        }

        private static bool DrawSettingsGroup(string header, string groupId, object settings, bool enabled, string enableLabel,
            string badgeText, Vector4 badgeColor, Action onReset, out bool nextEnabled, string? warningText = null)
        {
            CyberpunkWidgets.SectionHeader(header, badgeText);
            if (!string.IsNullOrEmpty(warningText))
            {
                ImGui.PushStyleColor(ImGuiCol.Text, CyberpunkTheme.TextMuted);
                ImGui.TextUnformatted(warningText);
                ImGui.PopStyleColor();
            }

            nextEnabled = enabled;
            bool enabledChanged = ImGui.Checkbox($"{enableLabel}##{groupId}_en", ref nextEnabled);
            ImGui.SameLine(0f, 8f);
            CyberpunkWidgets.StatusBadge(badgeText, badgeColor);
            ImGui.SameLine(0f, 8f);
            if (ImGui.SmallButton($"重置##{groupId}_rst"))
            {
                onReset();
                // 重置后避免外层用旧的勾选状态覆盖 Reset 写回的默认 Enabled。
                enabledChanged = false;
            }

            if (ImGuiInspector.BeginPropertyTable($"##{groupId}_tbl"))
            {
                ImGuiInspector.DrawObject(settings, HideEnabledFilter, idPrefix: groupId);
                ImGuiInspector.EndPropertyTable();
            }

            return enabledChanged;
        }
    }
}
#endif
