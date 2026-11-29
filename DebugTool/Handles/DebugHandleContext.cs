#if DEBUG
#nullable enable

using System;
using System.Numerics;
using Apotheosis.DebugTool.Gizmos;
using Hexa.NET.ImGui;
using Microsoft.Xna.Framework.Input;
using Terraria;
using Terraria.ModLoader;
using XnaVec2 = Microsoft.Xna.Framework.Vector2;

namespace Apotheosis.DebugTool.Handles
{
    /// <summary>支持世界空间交互式调试手柄与世界卸载清理的内部调试面板扩展接口。</summary>
    internal interface IDebugHandlePanel
    {
        void OnDrawHandles(DebugHandleContext ctx);
        void OnWorldUnload() { }
    }

    /// <summary>世界空间交互式调试手柄的帧级上下文，管理视口映射、悬停仲裁、拖拽状态与鼠标捕获标记。</summary>
    [NoJIT]
    internal sealed class DebugHandleContext
    {
        // 不直接存储 ImDrawListPtr 字段，避免 tML 加载期布局类型时提前解析 Hexa.NET.ImGui
        private nint _drawListHandle;
        private bool _prevLeftDown;
        private int _nextHoverId;
        private float _nextHoverDistSq = float.MaxValue;

        public WorldScreenTransform Transform { get; private set; }
        public Vector2 MouseScreen { get; private set; }
        public XnaVec2 MouseWorld { get; private set; }
        public bool LeftDown { get; private set; }
        public bool LeftPressed { get; private set; }
        public bool LeftReleased { get; private set; }
        public bool ShiftDown { get; private set; }
        public bool CanInteract { get; private set; }

        public int HoveredId { get; private set; }
        public int ActiveId { get; private set; }
        public bool IsCapturingMouse { get; private set; }

        // 活跃拖拽共享锚点数据（同一时刻仅允许激活单个手柄）
        internal XnaVec2 DragStartWorld;
        internal XnaVec2 DragStartValue;

        internal unsafe ImDrawListPtr DrawList => new((ImDrawList*)_drawListHandle);

        /// <summary>在每帧绘制世界空间手柄前调用，同步鼠标状态并更新悬停/拖拽仲裁。</summary>
        public unsafe void BeginFrame(int backBufferWidth, int backBufferHeight, ImDrawListPtr drawList, bool uiBlockingInput)
        {
            _drawListHandle = (nint)drawList.Handle;
            Transform = WorldScreenTransform.Capture(backBufferWidth, backBufferHeight);

            bool windowActive = Main.instance is { IsActive: true };
            MouseState mouse = Mouse.GetState();
            KeyboardState kb = Keyboard.GetState();

            float mx = mouse.X;
            float my = mouse.Y;
            if (Main.instance is not null)
            {
                var bounds = Main.instance.Window.ClientBounds;
                if (bounds.Width > 0 && bounds.Height > 0 && (bounds.Width != backBufferWidth || bounds.Height != backBufferHeight))
                {
                    mx = mouse.X * ((float)backBufferWidth / bounds.Width);
                    my = mouse.Y * ((float)backBufferHeight / bounds.Height);
                }
            }

            MouseScreen = new Vector2(mx, my);
            MouseWorld = Transform.ScreenToWorld(MouseScreen);

            bool leftNow = windowActive && mouse.LeftButton == ButtonState.Pressed;
            LeftPressed = leftNow && !_prevLeftDown;
            LeftReleased = !leftNow && _prevLeftDown;
            LeftDown = leftNow;
            _prevLeftDown = leftNow;
            ShiftDown = windowActive && (kb.IsKeyDown(Keys.LeftShift) || kb.IsKeyDown(Keys.RightShift));

            if (ActiveId != 0 && (!LeftDown || !windowActive))
                ActiveId = 0;

            HoveredId = _nextHoverId;
            _nextHoverId = 0;
            _nextHoverDistSq = float.MaxValue;

            // ImGui 窗口优先：未处于拖拽中且鼠标停留在面板窗口上时禁止世界手柄抢占输入
            CanInteract = windowActive && (!uiBlockingInput || ActiveId != 0);
        }

        /// <summary>结束本帧手柄绘制并汇总鼠标捕获状态供输入隔离使用。</summary>
        public void EndFrame()
        {
            IsCapturingMouse = ActiveId != 0 || _nextHoverId != 0;
            _drawListHandle = 0;
        }

        /// <summary>Gizmos 叠层关闭或卸载时重置所有手柄交互状态。</summary>
        public void Reset()
        {
            _drawListHandle = 0;
            _prevLeftDown = false;
            _nextHoverId = 0;
            _nextHoverDistSq = float.MaxValue;
            HoveredId = 0;
            ActiveId = 0;
            IsCapturingMouse = false;
            CanInteract = false;
            LeftDown = false;
            LeftPressed = false;
            LeftReleased = false;
        }

        /// <summary>向本帧悬停仲裁器上报候选命中；若在点击上升沿命中且当前无活跃拖拽则直接激活。</summary>
        public bool TestHoverAndActivate(int id, float distSq, float hitRadiusSq, out bool justActivated)
        {
            justActivated = false;
            if (!CanInteract || distSq > hitRadiusSq)
                return false;

            if (ActiveId == 0)
            {
                if (distSq < _nextHoverDistSq)
                {
                    _nextHoverDistSq = distSq;
                    _nextHoverId = id;
                }

                if (LeftPressed && (HoveredId == id || HoveredId == 0))
                {
                    ActiveId = id;
                    HoveredId = id;
                    _nextHoverId = id;
                    _nextHoverDistSq = distSq;
                    justActivated = true;
                }
            }

            return ActiveId == id || HoveredId == id;
        }

        /// <summary>将屏幕空间坐标与当前鼠标计算平方距离。</summary>
        public float MouseDistSqToScreen(Vector2 screenPoint)
        {
            float dx = MouseScreen.X - screenPoint.X;
            float dy = MouseScreen.Y - screenPoint.Y;
            return dx * dx + dy * dy;
        }

        /// <summary>计算当前鼠标到屏幕线段的最近平方距离。</summary>
        public float MouseDistSqToSegment(Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float lenSq = ab.LengthSquared();
            if (lenSq < 1e-4f)
                return MouseDistSqToScreen(a);

            float t = Math.Clamp(Vector2.Dot(MouseScreen - a, ab) / lenSq, 0f, 1f);
            Vector2 closest = a + ab * t;
            return MouseDistSqToScreen(closest);
        }

        /// <summary>按需对世界坐标执行 16px 泰拉图格吸附（按住 Shift 时生效）。</summary>
        public XnaVec2 SnapIfShift(XnaVec2 worldPos, float gridSize = 16f)
            => ShiftDown ? new XnaVec2(MathF.Round(worldPos.X / gridSize) * gridSize, MathF.Round(worldPos.Y / gridSize) * gridSize) : worldPos;

        /// <summary>按需对标量值执行步长吸附（按住 Shift 时生效）。</summary>
        public float SnapScalarIfShift(float value, float step)
            => ShiftDown ? MathF.Round(value / step) * step : value;
    }
}
#endif
