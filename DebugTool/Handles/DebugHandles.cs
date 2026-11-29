#if DEBUG
#nullable enable

using System;
using System.Numerics;
using Apotheosis.DebugTool.Theme;
using Hexa.NET.ImGui;
using Terraria.ModLoader;
using XnaVec2 = Microsoft.Xna.Framework.Vector2;

namespace Apotheosis.DebugTool.Handles
{
    /// <summary>无状态 Unity Scene View 风格世界空间 2D 调试手柄绘制与拖拽原语集合。</summary>
    [NoJIT]
    internal static class DebugHandles
    {
        // Unity Scene View 经典轴色与交互高亮色
        private static readonly Vector4 UnityRed = new(0.92f, 0.25f, 0.25f, 1.00f);
        private static readonly Vector4 UnityGreen = new(0.28f, 0.85f, 0.36f, 1.00f);
        private static readonly Vector4 UnityBlue = new(0.24f, 0.56f, 0.96f, 1.00f);
        private static readonly Vector4 UnityHoverYellow = new(1.00f, 0.88f, 0.20f, 1.00f);
        private static readonly Vector4 UnityOutlineDark = new(0.05f, 0.06f, 0.08f, 0.90f);

        private const float CenterHitRadius = 11f;
        private const float KnobHitRadius = 9f;
        private const float AxisHitRadius = 8f;
        private const float AxisLengthPx = 56f;
        private const float PlaneSquareSizePx = 18f;

        /// <summary>派生确定性子控件 ID，避免同一实体的多个控制点冲突。</summary>
        public static int SubId(int baseId, int slot) => unchecked((baseId * 31) ^ (slot * 0x45D9F3B));

        /// <summary>绘制并交互 Unity 风格 2D Move Gizmo（红 X 轴、绿 Y 轴、夹角 XY 自由移动方块与选中高亮）。</summary>
        public static bool Position2D(DebugHandleContext ctx, int baseId, ref XnaVec2 worldPos, Vector4 accentColor,
            string? label, bool selected, out bool clicked, bool showAxesWhenSelected = true)
        {
            clicked = false;
            bool changed = false;

            Vector2 centerScr = ctx.Transform.WorldToScreen(worldPos);
            if (!ctx.Transform.IsPointVisible(centerScr, 96f))
                return false;

            ImDrawListPtr dl = ctx.DrawList;
            int centerId = SubId(baseId, 1);
            int xAxisId = SubId(baseId, 2);
            int yAxisId = SubId(baseId, 3);

            if (selected && showAxesWhenSelected)
            {
                float invPpu = 1f / MathF.Max(0.01f, ctx.Transform.PixelsPerWorldUnit);
                float axisWorldLen = AxisLengthPx * invPpu;

                // X 向右 (+X)，Y 按泰拉世界坐标系向下 (+Y)；兼容重力翻转
                Vector2 xEndScr = ctx.Transform.WorldToScreen(worldPos + new XnaVec2(axisWorldLen, 0f));
                Vector2 yEndScr = ctx.Transform.WorldToScreen(worldPos + new XnaVec2(0f, axisWorldLen));
                Vector2 xDirScr = NormalizeOr(xEndScr - centerScr, new Vector2(1f, 0f));
                Vector2 yDirScr = NormalizeOr(yEndScr - centerScr, new Vector2(0f, 1f));

                // 1. 贴齐原点与 X/Y 轴的 XY 平面自由拖拽方块（Unity 经典夹角方块）
                Vector2 sqMin = centerScr;
                Vector2 sqC1 = centerScr + xDirScr * PlaneSquareSizePx;
                Vector2 sqC2 = sqC1 + yDirScr * PlaneSquareSizePx;
                Vector2 sqC3 = centerScr + yDirScr * PlaneSquareSizePx;
                Vector2 sqCenter = (sqMin + sqC2) * 0.5f;

                Vector2 relMouse = ctx.MouseScreen - centerScr;
                float projX = Vector2.Dot(relMouse, xDirScr);
                float projY = Vector2.Dot(relMouse, yDirScr);
                bool insideSquare = projX >= -4f && projX <= PlaneSquareSizePx + 2f && projY >= -4f && projY <= PlaneSquareSizePx + 2f;
                float planeDistSq = insideSquare ? 0f : ctx.MouseDistSqToScreen(sqCenter);
                float planeHitR = CenterHitRadius;

                bool centerHot = ctx.TestHoverAndActivate(centerId, planeDistSq, planeHitR * planeHitR, out bool centerAct);
                if (centerAct)
                {
                    clicked = true;
                    ctx.DragStartWorld = ctx.MouseWorld;
                    ctx.DragStartValue = worldPos;
                }
                if (ctx.ActiveId == centerId && ctx.LeftDown)
                {
                    XnaVec2 target = ctx.SnapIfShift(ctx.DragStartValue + (ctx.MouseWorld - ctx.DragStartWorld));
                    if ((target - worldPos).LengthSquared() > 1e-5f)
                    {
                        worldPos = target;
                        changed = true;
                    }
                }

                // 2. X 轴红箭头（命中区从方格边缘外侧开始，避免与 XY 方块冲突）
                Vector2 xStartScr = centerScr + xDirScr * (PlaneSquareSizePx + 2f);
                bool xHot = ctx.TestHoverAndActivate(xAxisId, ctx.MouseDistSqToSegment(xStartScr, xEndScr), AxisHitRadius * AxisHitRadius, out bool xAct);
                if (xAct)
                {
                    clicked = true;
                    ctx.DragStartWorld = ctx.MouseWorld;
                    ctx.DragStartValue = worldPos;
                }
                if (ctx.ActiveId == xAxisId && ctx.LeftDown)
                {
                    float nx = ctx.SnapScalarIfShift(ctx.DragStartValue.X + (ctx.MouseWorld.X - ctx.DragStartWorld.X), 16f);
                    if (MathF.Abs(nx - worldPos.X) > 1e-3f)
                    {
                        worldPos.X = nx;
                        changed = true;
                    }
                }

                // 3. Y 轴绿箭头（命中区从方格边缘外侧开始，避免与 XY 方块冲突）
                Vector2 yStartScr = centerScr + yDirScr * (PlaneSquareSizePx + 2f);
                bool yHot = ctx.TestHoverAndActivate(yAxisId, ctx.MouseDistSqToSegment(yStartScr, yEndScr), AxisHitRadius * AxisHitRadius, out bool yAct);
                if (yAct)
                {
                    clicked = true;
                    ctx.DragStartWorld = ctx.MouseWorld;
                    ctx.DragStartValue = worldPos;
                }
                if (ctx.ActiveId == yAxisId && ctx.LeftDown)
                {
                    float ny = ctx.SnapScalarIfShift(ctx.DragStartValue.Y + (ctx.MouseWorld.Y - ctx.DragStartWorld.Y), 16f);
                    if (MathF.Abs(ny - worldPos.Y) > 1e-3f)
                    {
                        worldPos.Y = ny;
                        changed = true;
                    }
                }

                // 若本帧发生位移，重算屏幕坐标消除 1 帧拖拽延迟
                if (changed)
                {
                    centerScr = ctx.Transform.WorldToScreen(worldPos);
                    xEndScr = ctx.Transform.WorldToScreen(worldPos + new XnaVec2(axisWorldLen, 0f));
                    yEndScr = ctx.Transform.WorldToScreen(worldPos + new XnaVec2(0f, axisWorldLen));
                    sqMin = centerScr;
                    sqC1 = centerScr + xDirScr * PlaneSquareSizePx;
                    sqC2 = sqC1 + yDirScr * PlaneSquareSizePx;
                    sqC3 = centerScr + yDirScr * PlaneSquareSizePx;
                }

                bool planeActive = centerHot || ctx.ActiveId == centerId;
                bool xActive = xHot || ctx.ActiveId == xAxisId;
                bool yActive = yHot || ctx.ActiveId == yAxisId;

                // 绘制贴齐 X/Y 轴内角的 XY 平面拖拽方块（仅勾勒两条外边，内侧直接与红/绿轴重合）
                Vector4 planeCol = planeActive ? UnityHoverYellow : UnityBlue;
                DrawQuadFilledCW(dl, sqMin, sqC1, sqC2, sqC3, CyberpunkWidgets.ToU32(planeCol, planeActive ? 0.45f : 0.28f));
                uint sqBorder = CyberpunkWidgets.ToU32(planeCol, planeActive ? 1.0f : 0.90f);
                dl.AddLine(sqC1, sqC2, sqBorder, 1.5f);
                dl.AddLine(sqC3, sqC2, sqBorder, 1.5f);

                // 绘制 Unity 红/绿实心箭头轴（带深色描边）
                DrawUnityAxisArrow(dl, centerScr, xEndScr, xActive ? UnityHoverYellow : UnityRed, xActive ? 2.6f : 2.0f, 11f);
                DrawUnityAxisArrow(dl, centerScr, yEndScr, yActive ? UnityHoverYellow : UnityGreen, yActive ? 2.6f : 2.0f, 11f);

                // 中心原点圆点
                dl.AddCircleFilled(centerScr, 4.5f, CyberpunkWidgets.ToU32(UnityOutlineDark), 12);
                dl.AddCircleFilled(centerScr, 3.2f, CyberpunkWidgets.ToU32(planeActive ? UnityHoverYellow : CyberpunkTheme.TextPrimary), 12);

                if (!string.IsNullOrEmpty(label))
                    DrawTag(dl, centerScr + new Vector2(12f, -26f), label, accentColor, true);

                if (ctx.ActiveId == centerId || ctx.ActiveId == xAxisId || ctx.ActiveId == yAxisId)
                    DrawHudValue(dl, centerScr + new Vector2(12f, 34f), $"({worldPos.X:0}, {worldPos.Y:0})");

                return changed;
            }

            // 未选中态：紧凑 Unity Gizmo 图标点（点击即可选中并展开双轴）
            bool hot = ctx.TestHoverAndActivate(centerId, ctx.MouseDistSqToScreen(centerScr), CenterHitRadius * CenterHitRadius, out bool act);
            if (act)
            {
                clicked = true;
                ctx.DragStartWorld = ctx.MouseWorld;
                ctx.DragStartValue = worldPos;
            }
            if (ctx.ActiveId == centerId && ctx.LeftDown)
            {
                XnaVec2 target = ctx.SnapIfShift(ctx.DragStartValue + (ctx.MouseWorld - ctx.DragStartWorld));
                if ((target - worldPos).LengthSquared() > 1e-5f)
                {
                    worldPos = target;
                    changed = true;
                    centerScr = ctx.Transform.WorldToScreen(worldPos);
                }
            }

            float r = hot ? 7f : 5.5f;
            Vector4 drawCol = hot ? UnityHoverYellow : accentColor;
            dl.AddCircleFilled(centerScr, r + 1.5f, CyberpunkWidgets.ToU32(UnityOutlineDark, 0.75f), 16);
            dl.AddCircleFilled(centerScr, r, CyberpunkWidgets.ToU32(drawCol, hot ? 0.55f : 0.30f), 16);
            dl.AddCircle(centerScr, r, CyberpunkWidgets.ToU32(drawCol, 0.95f), 16, 1.5f);
            dl.AddCircleFilled(centerScr, 2.0f, CyberpunkWidgets.ToU32(CyberpunkTheme.TextPrimary, 0.95f), 8);

            if (!string.IsNullOrEmpty(label))
                DrawTag(dl, centerScr + new Vector2(10f, -18f), label, drawCol, hot);

            return changed;
        }

        /// <summary>绘制 Unity <c>CircleCollider2D</c> 风格圆环与四向小方块半径拖拽控制点。</summary>
        public static bool Radius2D(DebugHandleContext ctx, int baseId, XnaVec2 center, ref float radius, Vector4 accentColor,
            float knobAngleRad = 0f, bool showKnobs = true, float minRadius = 4f, float maxRadius = 2000f, bool fourWayKnobs = true)
        {
            if (radius <= 0f)
                return false;

            Vector2 centerScr = ctx.Transform.WorldToScreen(center);
            if (!ctx.Transform.IsCircleVisible(centerScr, radius, 24f))
                return false;

            ImDrawListPtr dl = ctx.DrawList;
            float screenRadius = radius * ctx.Transform.PixelsPerWorldUnit;
            int segs = Math.Clamp((int)MathF.Ceiling(screenRadius * 0.45f), 24, 96);

            // 选中时绘制极淡填充 + 清晰实线边框
            if (showKnobs)
                dl.AddCircleFilled(centerScr, screenRadius, CyberpunkWidgets.ToU32(accentColor, 0.05f), segs);
            dl.AddCircle(centerScr, screenRadius, CyberpunkWidgets.ToU32(accentColor, showKnobs ? 0.85f : 0.35f), segs, showKnobs ? 1.5f : 1.0f);

            if (!showKnobs)
                return false;

            bool changed = false;
            int count = fourWayKnobs ? 4 : 1;
            int activeKnob = -1;

            for (int k = 0; k < count; k++)
            {
                int knobId = SubId(baseId, 40 + k);
                float ang = knobAngleRad + k * (MathF.PI * 0.5f);
                (float sinA, float cosA) = MathF.SinCos(ang);
                Vector2 knobScr = ctx.Transform.WorldToScreen(center + new XnaVec2(cosA * radius, sinA * radius));

                bool hot = ctx.TestHoverAndActivate(knobId, ctx.MouseDistSqToScreen(knobScr), KnobHitRadius * KnobHitRadius, out _);
                if (ctx.ActiveId == knobId && ctx.LeftDown)
                {
                    activeKnob = k;
                    float dist = Math.Clamp(ctx.SnapScalarIfShift((ctx.MouseWorld - center).Length(), 8f), minRadius, maxRadius);
                    if (MathF.Abs(dist - radius) > 0.1f)
                    {
                        radius = dist;
                        changed = true;
                        knobScr = ctx.Transform.WorldToScreen(center + new XnaVec2(cosA * radius, sinA * radius));
                    }
                }

                DrawUnitySquareKnob(dl, knobScr, accentColor, hot || ctx.ActiveId == knobId);
            }

            if (activeKnob >= 0)
            {
                float ang = knobAngleRad + activeKnob * (MathF.PI * 0.5f);
                Vector2 tipScr = ctx.Transform.WorldToScreen(center + new XnaVec2(MathF.Cos(ang) * radius, MathF.Sin(ang) * radius));
                DrawHudValue(dl, tipScr + new Vector2(10f, -10f), $"R: {radius:0.0}");
            }

            return changed;
        }

        /// <summary>绘制 Unity 风格方向箭头与端点方块拖拽手柄（调节弧度角）。</summary>
        public static bool Direction2D(DebugHandleContext ctx, int id, XnaVec2 center, ref float angleRad, float lengthWorld,
            Vector4 accentColor, bool showKnob = true)
        {
            bool changed = false;
            (float sinA, float cosA) = MathF.SinCos(angleRad);
            Vector2 centerScr = ctx.Transform.WorldToScreen(center);
            Vector2 tipScr = ctx.Transform.WorldToScreen(center + new XnaVec2(cosA * lengthWorld, sinA * lengthWorld));
            if (!ctx.Transform.IsSegmentVisible(centerScr, tipScr, 40f))
                return false;

            ImDrawListPtr dl = ctx.DrawList;
            bool hot = false;
            if (showKnob)
            {
                hot = ctx.TestHoverAndActivate(id, ctx.MouseDistSqToScreen(tipScr), KnobHitRadius * KnobHitRadius, out _);
                if (ctx.ActiveId == id && ctx.LeftDown)
                {
                    XnaVec2 delta = ctx.MouseWorld - center;
                    if (delta.LengthSquared() > 4f)
                    {
                        float nextAngle = MathF.Atan2(delta.Y, delta.X);
                        if (ctx.ShiftDown)
                        {
                            const float step = MathF.PI / 12f;
                            nextAngle = MathF.Round(nextAngle / step) * step;
                        }

                        if (MathF.Abs(nextAngle - angleRad) > 1e-4f)
                        {
                            angleRad = nextAngle;
                            changed = true;
                            (sinA, cosA) = MathF.SinCos(angleRad);
                            tipScr = ctx.Transform.WorldToScreen(center + new XnaVec2(cosA * lengthWorld, sinA * lengthWorld));
                        }
                    }
                }
            }

            bool active = hot || ctx.ActiveId == id;
            Vector4 col = active ? UnityHoverYellow : accentColor;
            DrawUnityAxisArrow(dl, centerScr, tipScr, new Vector4(col.X, col.Y, col.Z, showKnob ? 0.95f : 0.45f), active ? 2.4f : 1.7f, 9f);
            if (showKnob)
                DrawUnitySquareKnob(dl, tipScr, accentColor, active);
            if (ctx.ActiveId == id)
                DrawHudValue(dl, tipScr + new Vector2(10f, -10f), $"{angleRad * (180f / MathF.PI):0.0}°");

            return changed;
        }

        /// <summary>绘制 Unity <c>BoxCollider2D</c> / <c>RectTool</c> 风格旋转矩形框与四边中点方块 + 顶部旋转柄。</summary>
        public static bool Box2D(DebugHandleContext ctx, int baseId, XnaVec2 center, ref XnaVec2 halfExtents, ref float rotationRad,
            Vector4 accentColor, bool showKnobs = true, bool allowRotate = true)
        {
            bool changed = false;
            (float sinR, float cosR) = MathF.SinCos(rotationRad);
            XnaVec2 ux = new(cosR, sinR);
            XnaVec2 uy = new(-sinR, cosR);

            XnaVec2 ex = ux * halfExtents.X;
            XnaVec2 ey = uy * halfExtents.Y;

            Vector2 c0 = ctx.Transform.WorldToScreen(center - ex - ey);
            Vector2 c1 = ctx.Transform.WorldToScreen(center + ex - ey);
            Vector2 c2 = ctx.Transform.WorldToScreen(center + ex + ey);
            Vector2 c3 = ctx.Transform.WorldToScreen(center - ex + ey);

            ImDrawListPtr dl = ctx.DrawList;
            if (showKnobs)
                DrawQuadFilledCW(dl, c0, c1, c2, c3, CyberpunkWidgets.ToU32(accentColor, 0.05f));

            uint borderCol = CyberpunkWidgets.ToU32(accentColor, showKnobs ? 0.85f : 0.38f);
            float thick = showKnobs ? 1.5f : 1.0f;
            dl.AddLine(c0, c1, borderCol, thick);
            dl.AddLine(c1, c2, borderCol, thick);
            dl.AddLine(c2, c3, borderCol, thick);
            dl.AddLine(c3, c0, borderCol, thick);

            if (!showKnobs)
                return false;

            // 四边中点控制方块（左右改半宽，上下改半高）
            bool anySizeActive = false;
            for (int side = 0; side < 4; side++)
            {
                int knobId = SubId(baseId, 11 + side);
                bool isX = side < 2;
                float sign = (side & 1) == 0 ? 1f : -1f;
                Vector2 knobScr = ctx.Transform.WorldToScreen(center + (isX ? ex * sign : ey * sign));

                bool hot = ctx.TestHoverAndActivate(knobId, ctx.MouseDistSqToScreen(knobScr), KnobHitRadius * KnobHitRadius, out _);
                if (ctx.ActiveId == knobId && ctx.LeftDown)
                {
                    anySizeActive = true;
                    float proj = MathF.Abs(XnaVec2.Dot(ctx.MouseWorld - center, isX ? ux : uy));
                    proj = Math.Clamp(ctx.SnapScalarIfShift(proj, 8f), 8f, 1500f);
                    if (isX && MathF.Abs(proj - halfExtents.X) > 0.1f) { halfExtents.X = proj; changed = true; }
                    else if (!isX && MathF.Abs(proj - halfExtents.Y) > 0.1f) { halfExtents.Y = proj; changed = true; }
                }

                DrawUnitySquareKnob(dl, knobScr, accentColor, hot || ctx.ActiveId == knobId);
            }

            if (anySizeActive)
                DrawHudValue(dl, ctx.MouseScreen + new Vector2(14f, -14f), $"{halfExtents.X * 2f:0} x {halfExtents.Y * 2f:0}");

            // 顶部旋转柄
            if (allowRotate)
            {
                int rotId = SubId(baseId, 18);
                float rotArm = halfExtents.Y + 28f / MathF.Max(0.01f, ctx.Transform.PixelsPerWorldUnit);
                Vector2 topEdgeScr = ctx.Transform.WorldToScreen(center - ey);
                Vector2 rotScr = ctx.Transform.WorldToScreen(center - uy * rotArm);

                bool rHot = ctx.TestHoverAndActivate(rotId, ctx.MouseDistSqToScreen(rotScr), KnobHitRadius * KnobHitRadius, out _);
                if (ctx.ActiveId == rotId && ctx.LeftDown)
                {
                    XnaVec2 d = ctx.MouseWorld - center;
                    if (d.LengthSquared() > 4f)
                    {
                        float nextRot = MathF.Atan2(d.Y, d.X) + MathF.PI * 0.5f;
                        if (ctx.ShiftDown)
                        {
                            const float step = MathF.PI / 12f;
                            nextRot = MathF.Round(nextRot / step) * step;
                        }
                        if (MathF.Abs(nextRot - rotationRad) > 1e-4f)
                        {
                            rotationRad = nextRot;
                            changed = true;
                        }
                    }
                }

                bool rActive = rHot || ctx.ActiveId == rotId;
                dl.AddLine(topEdgeScr, rotScr, CyberpunkWidgets.ToU32(rActive ? UnityHoverYellow : accentColor, 0.75f), 1.3f);
                dl.AddCircleFilled(rotScr, rActive ? 6f : 5f, CyberpunkWidgets.ToU32(UnityOutlineDark), 14);
                dl.AddCircleFilled(rotScr, rActive ? 4.6f : 3.6f, CyberpunkWidgets.ToU32(rActive ? UnityHoverYellow : UnityBlue), 14);
                if (ctx.ActiveId == rotId)
                    DrawHudValue(dl, rotScr + new Vector2(10f, -10f), $"{rotationRad * (180f / MathF.PI):0.0}°");
            }

            return changed;
        }

        /// <summary>绘制 2D 发射线段及其 Unity 风格起止小方块端点。</summary>
        public static bool Line2D(DebugHandleContext ctx, int baseId, XnaVec2 origin, ref XnaVec2 localStart, ref XnaVec2 localEnd,
            Vector4 accentColor, bool showKnobs = true)
        {
            bool changed = false;
            Vector2 aScr = ctx.Transform.WorldToScreen(origin + localStart);
            Vector2 bScr = ctx.Transform.WorldToScreen(origin + localEnd);

            ImDrawListPtr dl = ctx.DrawList;
            dl.AddLine(aScr, bScr, CyberpunkWidgets.ToU32(accentColor, showKnobs ? 0.85f : 0.40f), showKnobs ? 1.8f : 1.1f);

            if (!showKnobs)
                return false;

            int startId = SubId(baseId, 21);
            int endId = SubId(baseId, 22);

            bool sHot = ctx.TestHoverAndActivate(startId, ctx.MouseDistSqToScreen(aScr), KnobHitRadius * KnobHitRadius, out _);
            if (ctx.ActiveId == startId && ctx.LeftDown)
            {
                XnaVec2 next = ctx.SnapIfShift(ctx.MouseWorld - origin, 8f);
                if ((next - localStart).LengthSquared() > 1e-3f) { localStart = next; changed = true; }
            }

            bool eHot = ctx.TestHoverAndActivate(endId, ctx.MouseDistSqToScreen(bScr), KnobHitRadius * KnobHitRadius, out _);
            if (ctx.ActiveId == endId && ctx.LeftDown)
            {
                XnaVec2 next = ctx.SnapIfShift(ctx.MouseWorld - origin, 8f);
                if ((next - localEnd).LengthSquared() > 1e-3f) { localEnd = next; changed = true; }
            }

            DrawUnitySquareKnob(dl, aScr, accentColor, sHot || ctx.ActiveId == startId);
            DrawUnitySquareKnob(dl, bScr, accentColor, eHot || ctx.ActiveId == endId);
            return changed;
        }

        /// <summary>绘制 Unity 粒子锥形发射边界与半透明扇区。</summary>
        public static void DrawCone2DOutline(DebugHandleContext ctx, XnaVec2 center, float centerAngleRad, float halfSpreadRad, float lengthWorld, Vector4 accentColor, bool emphasized)
        {
            Vector2 cScr = ctx.Transform.WorldToScreen(center);
            uint col = CyberpunkWidgets.ToU32(accentColor, emphasized ? 0.78f : 0.32f);
            float thick = emphasized ? 1.5f : 1.0f;

            float a0 = centerAngleRad - halfSpreadRad;
            float a1 = centerAngleRad + halfSpreadRad;
            Vector2 p0 = ctx.Transform.WorldToScreen(center + new XnaVec2(MathF.Cos(a0) * lengthWorld, MathF.Sin(a0) * lengthWorld));
            Vector2 p1 = ctx.Transform.WorldToScreen(center + new XnaVec2(MathF.Cos(a1) * lengthWorld, MathF.Sin(a1) * lengthWorld));

            ImDrawListPtr dl = ctx.DrawList;
            dl.AddLine(cScr, p0, col, thick);
            dl.AddLine(cScr, p1, col, thick);

            const int arcSegs = 16;
            float step = (a1 - a0) / arcSegs;
            Vector2 prev = p0;
            for (int i = 1; i <= arcSegs; i++)
            {
                float ang = a0 + step * i;
                Vector2 next = ctx.Transform.WorldToScreen(center + new XnaVec2(MathF.Cos(ang) * lengthWorld, MathF.Sin(ang) * lengthWorld));
                dl.AddLine(prev, next, col, thick);
                prev = next;
            }
        }

        /// <summary>绘制旋涡旋转方向弧线标识。</summary>
        public static void DrawVortexCue(DebugHandleContext ctx, XnaVec2 center, float radiusWorld, bool clockwise, Vector4 accentColor)
        {
            float r = Math.Clamp(radiusWorld > 0f ? radiusWorld * 0.45f : 48f, 22f, 90f);
            ImDrawListPtr dl = ctx.DrawList;
            uint col = CyberpunkWidgets.ToU32(accentColor, 0.78f);
            float dir = clockwise ? 1f : -1f;

            for (int k = 0; k < 2; k++)
            {
                float start = k * MathF.PI + 0.3f;
                float sweep = dir * 1.35f;
                const int segs = 10;
                Vector2 prev = ctx.Transform.WorldToScreen(center + new XnaVec2(MathF.Cos(start) * r, MathF.Sin(start) * r));
                for (int i = 1; i <= segs; i++)
                {
                    float ang = start + sweep * (i / (float)segs);
                    Vector2 next = ctx.Transform.WorldToScreen(center + new XnaVec2(MathF.Cos(ang) * r, MathF.Sin(ang) * r));
                    dl.AddLine(prev, next, col, 1.5f);
                    if (i == segs)
                        DrawArrowHead(dl, prev, next, col, 7f);
                    prev = next;
                }
            }
        }

        /// <summary>绘制点引力/斥力向心或离心四向箭头标识。</summary>
        public static void DrawRadialForceCue(DebugHandleContext ctx, XnaVec2 center, float radiusWorld, bool inward, Vector4 accentColor)
        {
            float outer = Math.Clamp(radiusWorld > 0f ? radiusWorld * 0.55f : 52f, 28f, 84f);
            float inner = outer * 0.42f;
            ImDrawListPtr dl = ctx.DrawList;

            for (int i = 0; i < 4; i++)
            {
                float ang = i * (MathF.PI * 0.5f) + MathF.PI * 0.25f;
                XnaVec2 dir = new(MathF.Cos(ang), MathF.Sin(ang));
                Vector2 a = ctx.Transform.WorldToScreen(center + dir * (inward ? outer : inner));
                Vector2 b = ctx.Transform.WorldToScreen(center + dir * (inward ? inner : outer));
                DrawUnityAxisArrow(dl, a, b, new Vector4(accentColor.X, accentColor.Y, accentColor.Z, 0.80f), 1.5f, 7f);
            }
        }

        private static void DrawUnitySquareKnob(ImDrawListPtr dl, Vector2 center, Vector4 accentColor, bool active)
        {
            float half = active ? 4.8f : 3.8f;
            Vector2 min = new(center.X - half, center.Y - half);
            Vector2 max = new(center.X + half, center.Y + half);
            dl.AddRectFilled(min - Vector2.One, max + Vector2.One, CyberpunkWidgets.ToU32(UnityOutlineDark));
            dl.AddRectFilled(min, max, CyberpunkWidgets.ToU32(active ? UnityHoverYellow : accentColor));
        }

        private static void DrawUnityAxisArrow(ImDrawListPtr dl, Vector2 a, Vector2 b, Vector4 color, float thickness, float headPx)
        {
            Vector2 delta = b - a;
            float len = delta.Length();
            if (len < 1f)
                return;

            Vector2 dir = delta / len;
            float headLen = MathF.Min(headPx, len * 0.45f);
            Vector2 basePt = b - dir * headLen;

            // 先画深色外描边，保证在亮色地形/天空中同样清晰锐利
            uint outline = CyberpunkWidgets.ToU32(UnityOutlineDark, 0.72f * color.W);
            uint mainCol = CyberpunkWidgets.ToU32(color);
            dl.AddLine(a, basePt, outline, thickness + 2.0f);
            dl.AddLine(a, basePt, mainCol, thickness);
            DrawArrowHead(dl, a, b, mainCol, headLen);
        }

        private static void DrawArrowHead(ImDrawListPtr dl, Vector2 from, Vector2 tip, uint col, float headLen)
        {
            Vector2 delta = tip - from;
            float len = delta.Length();
            if (len < 0.5f)
                return;

            Vector2 dir = delta / len;
            Vector2 perp = new(-dir.Y, dir.X);
            float halfW = headLen * 0.44f;
            Vector2 basePt = tip - dir * headLen;
            Vector2 p1 = basePt + perp * halfW;
            Vector2 p2 = basePt - perp * halfW;

            float cross = (p1.X - tip.X) * (p2.Y - tip.Y) - (p1.Y - tip.Y) * (p2.X - tip.X);
            if (cross >= 0f)
                dl.AddTriangleFilled(tip, p1, p2, col);
            else
                dl.AddTriangleFilled(tip, p2, p1, col);
        }

        private static void DrawQuadFilledCW(ImDrawListPtr dl, Vector2 a, Vector2 b, Vector2 c, Vector2 d, uint fillCol)
        {
            float area2 = (a.X * b.Y - b.X * a.Y) + (b.X * c.Y - c.X * b.Y) + (c.X * d.Y - d.X * c.Y) + (d.X * a.Y - a.X * d.Y);
            dl.PathClear();
            if (area2 >= 0f)
            {
                dl.PathLineTo(a); dl.PathLineTo(b); dl.PathLineTo(c); dl.PathLineTo(d);
            }
            else
            {
                dl.PathLineTo(d); dl.PathLineTo(c); dl.PathLineTo(b); dl.PathLineTo(a);
            }
            dl.PathFillConvex(fillCol);
        }

        private static void DrawTag(ImDrawListPtr dl, Vector2 pos, string text, Vector4 color, bool emphasized)
        {
            Vector2 size = ImGui.CalcTextSize(text);
            Vector2 pad = new(5f, 2f);
            Vector2 max = pos + size + pad * 2f;
            dl.AddRectFilled(pos, max, CyberpunkWidgets.ToU32(CyberpunkTheme.BgObsidian, emphasized ? 0.88f : 0.68f), 2f);
            dl.AddRect(pos, max, CyberpunkWidgets.ToU32(color, emphasized ? 0.90f : 0.42f), 2f);
            dl.AddText(pos + pad, CyberpunkWidgets.ToU32(emphasized ? CyberpunkTheme.TextPrimary : color, emphasized ? 1f : 0.90f), text);
        }

        private static void DrawHudValue(ImDrawListPtr dl, Vector2 pos, string text)
        {
            Vector2 size = ImGui.CalcTextSize(text);
            Vector2 pad = new(5f, 2f);
            Vector2 max = pos + size + pad * 2f;
            dl.AddRectFilled(pos, max, CyberpunkWidgets.ToU32(CyberpunkTheme.BgObsidian, 0.92f), 2f);
            dl.AddRect(pos, max, CyberpunkWidgets.ToU32(UnityHoverYellow, 0.90f), 2f);
            dl.AddText(pos + pad, CyberpunkWidgets.ToU32(UnityHoverYellow), text);
        }

        private static Vector2 NormalizeOr(Vector2 v, Vector2 fallback)
        {
            float len = v.Length();
            return len > 1e-4f ? v / len : fallback;
        }
    }
}
#endif
