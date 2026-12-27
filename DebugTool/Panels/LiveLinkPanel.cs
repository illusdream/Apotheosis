#if DEBUG
#nullable enable

using System;
using System.Collections.Generic;
using System.Numerics;
using Apotheosis.DebugTool.Core;
using Apotheosis.DebugTool.LiveLink;
using Apotheosis.DebugTool.Theme;
using Hexa.NET.ImGui;
using Terraria.ModLoader;

namespace Apotheosis.DebugTool.Panels
{
    /// <summary>Live Link 命名管道服务端状态监控、预览控制与活体目标浏览器面板。</summary>
    [NoJIT]
    internal sealed class LiveLinkPanel : IDebugPanel
    {
        private readonly List<LiveLinkTargetEntry> _targetScratch = new();

        public string Id => "live_link";
        public string DisplayName => "实时联动";
        public int Order => 20;

        public void OnDraw()
        {
            LiveLinkServer server = DebugToolRuntime.LiveLink;
            LiveLinkPreviewController preview = server.Preview;
            BindableBaselineSnapshot snapshot = server.Snapshot;

            string serverStateHint;
            if (!server.IsRunning)
                serverStateHint = "STOPPED";
            else if (server.IsConnected)
                serverStateHint = "CONNECTED";
            else
                serverStateHint = "LISTENING";

            CyberpunkWidgets.SectionHeader("LIVE_LINK_SERVER", serverStateHint);

            float availW = ImGui.GetContentRegionAvail().X;
            float cardW = Math.Max(105f, (availW - 8f) * 0.5f);

            Vector4 listenColor = server.IsRunning ? CyberpunkTheme.NeonGreen : CyberpunkTheme.TextMuted;
            string listenText = server.IsRunning ? "LISTENING" : "STOPPED";
            CyberpunkWidgets.MetricCard("LISTENER", listenText, listenColor, cardW);
            ImGui.SameLine(0f, 8f);

            Vector4 clientColor = server.IsConnected ? CyberpunkTheme.NeonCyan : CyberpunkTheme.AcidYellow;
            string clientText = server.IsConnected ? "CONNECTED" : "WAITING";
            CyberpunkWidgets.MetricCard("CLIENT", clientText, clientColor, cardW);

            CyberpunkWidgets.MetricCard("REQUESTS", $"{server.HandledRequestCount}", CyberpunkTheme.NeonCyan, cardW);
            ImGui.SameLine(0f, 8f);
            CyberpunkWidgets.MetricCard("OVERRIDES", $"{snapshot.CapturedCount} ({snapshot.CapturedTargetCount} targets)", CyberpunkTheme.NeonMagenta, cardW);

            ImGui.PushStyleColor(ImGuiCol.Text, CyberpunkTheme.TextMuted);
            ImGui.TextUnformatted($"命名管道: \\\\.\\pipe\\{server.PipeName}");
            ImGui.PopStyleColor();

            if (!string.IsNullOrEmpty(server.LastError))
            {
                ImGui.PushStyleColor(ImGuiCol.Text, CyberpunkTheme.NeonMagenta);
                ImGui.TextWrapped($"最近错误: {server.LastError}");
                ImGui.PopStyleColor();
            }

            ImGui.Spacing();
            if (ImGui.Button("还原全部属性##ll_restore_all"))
                server.RestoreAllPropertiesOnMainThread();

            ImGui.SameLine(0f, 8f);
            if (ImGui.Button("停止实时预览##ll_stop_preview"))
                preview.StopPreview();

            ImGui.SameLine(0f, 8f);
            if (ImGui.Button("重启监听##ll_restart"))
            {
                server.CleanupSessionOnMainThread();
                server.Restart();
            }

            // 预览会话状态区
            string previewBadge;
            Vector4 previewColor;
            if (preview.ActiveMode == LiveLinkPreviewController.ModeAnim)
            {
                previewBadge = "ANIM";
                previewColor = CyberpunkTheme.NeonCyan;
            }
            else if (preview.ActiveMode == LiveLinkPreviewController.ModeTimeline)
            {
                previewBadge = "TIMELINE";
                previewColor = CyberpunkTheme.NeonMagenta;
            }
            else
            {
                previewBadge = "IDLE";
                previewColor = CyberpunkTheme.TextMuted;
            }

            CyberpunkWidgets.SectionHeader("PREVIEW_SESSION", previewBadge);

            CyberpunkWidgets.StatusBadge(previewBadge, previewColor);
            ImGui.SameLine(0f, 10f);
            string playText = preview.IsPlaying ? "播放中" : "暂停/静止";
            string targetText = string.IsNullOrEmpty(preview.ActiveTargetId) ? "-" : preview.ActiveTargetId;
            ImGui.TextUnformatted($"目标: {targetText}  |  时间: {preview.CurrentTime:0.000}s  |  状态: {playText}");

            // 活体目标列表区
            LiveLinkTargets.FillSnapshot(_targetScratch);
            CyberpunkWidgets.SectionHeader("LIVE_TARGETS", $"{_targetScratch.Count}");

            if (ImGui.BeginTable("##LiveLinkTargets", 4, ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
            {
                ImGui.TableSetupColumn("目标 ID", ImGuiTableColumnFlags.WidthStretch, 1.4f);
                ImGui.TableSetupColumn("名称", ImGuiTableColumnFlags.WidthStretch, 1.3f);
                ImGui.TableSetupColumn("类型", ImGuiTableColumnFlags.WidthStretch, 1.4f);
                ImGui.TableSetupColumn("分类", ImGuiTableColumnFlags.WidthFixed, 115f);
                ImGui.TableHeadersRow();

                for (int i = 0; i < _targetScratch.Count; i++)
                {
                    LiveLinkTargetEntry entry = _targetScratch[i];
                    ImGui.TableNextRow();

                    ImGui.TableSetColumnIndex(0);
                    ImGui.TextUnformatted(entry.Id);

                    ImGui.TableSetColumnIndex(1);
                    ImGui.TextUnformatted(entry.DisplayName);

                    ImGui.TableSetColumnIndex(2);
                    ImGui.PushStyleColor(ImGuiCol.Text, CyberpunkTheme.TextMuted);
                    ImGui.TextUnformatted(ExtractShortTypeName(entry.TypeName));
                    ImGui.PopStyleColor();

                    ImGui.TableSetColumnIndex(3);
                    Vector4 kindColor = ResolveKindColor(entry.Kind);
                    ImGui.PushStyleColor(ImGuiCol.Text, kindColor);
                    ImGui.TextUnformatted(entry.Kind);
                    ImGui.PopStyleColor();
                }

                ImGui.EndTable();
            }
        }

        private static string ExtractShortTypeName(string fullTypeName)
        {
            int lastDot = fullTypeName.LastIndexOf('.');
            return lastDot >= 0 && lastDot + 1 < fullTypeName.Length ? fullTypeName.Substring(lastDot + 1) : fullTypeName;
        }

        private static Vector4 ResolveKindColor(string kind)
        {
            if (kind == LiveLinkTargets.KindAnimationRuntime)
                return CyberpunkTheme.NeonCyan;
            if (kind == LiveLinkTargets.KindCustom)
                return CyberpunkTheme.AcidYellow;
            return CyberpunkTheme.NeonGreen;
        }
    }
}
#endif
