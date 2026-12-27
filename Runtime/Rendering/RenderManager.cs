#nullable enable

using System;
using System.Runtime.CompilerServices;
using System.Threading;
using Apotheosis.Runtime.Rendering.Commands;
using Apotheosis.Runtime.Rendering.Geometry;
using Apotheosis.Runtime.Rendering.Instances;
using Apotheosis.Runtime.Rendering.Lighting;
using Apotheosis.Runtime.Rendering.Materials;
using Apotheosis.Runtime.Rendering.Players;
using Apotheosis.Runtime.Rendering.PostProcess;
using Apotheosis.Runtime.Rendering.Shaders;
using Apotheosis.Runtime.Rendering.Targets;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.Graphics.Effects;
using Terraria.ModLoader;

namespace Apotheosis.Runtime.Rendering
{
    /// <summary>全局渲染管线入口系统，统一管理帧上下文、各渲染子模块及挂钩生命周期。</summary>
    public sealed class RenderManager : ModSystem
    {
        private static readonly object _lifecycleLock = new();
        private static volatile bool _unloading;
        private static int _worldUnloadingCount;
        private static int _activePreDrawSubmitCount;
        private static int _preDrawSubmitThreadId;
        private static int _activePreDrawOffscreenCount;

        private static RenderFrameContext _frameContext;
        private static ulong _frameCounter;
        private static ulong _contextRevision;
        private static float _lastDeltaTime;
        private static bool _contextCaptured;
#if DEBUG
        private static ShaderHotReloader? _shaderHotReloader;
#endif

        /// <summary>着色器管理模块。</summary>
        public static ShaderModule Shaders { get; } = new();

        /// <summary>渲染目标管理模块。</summary>
        public static RenderTargetModule Targets { get; } = new();

        /// <summary>材质管理模块。</summary>
        public static MaterialModule Materials { get; } = new();

        /// <summary>网格管理模块。</summary>
        public static MeshModule Meshes { get; } = new();

        /// <summary>持久化渲染实例管理模块。</summary>
        public static RenderInstanceModule Instances { get; } = new();

        /// <summary>渲染命令与合批调度模块。</summary>
        public static RenderCommandModule Commands { get; } = new();

        /// <summary>后处理管线模块（选择性金字塔 Bloom、全屏 FP16 扭曲、Color Adjustments 与 Split Toning）。</summary>
        public static PostProcessModule PostProcess { get; } = new();

        /// <summary>玩家 5 夹层虚拟目标与哨兵分段重放模块。</summary>
        public static PlayerLayerRenderModule PlayerLayers { get; } = new();

        /// <summary>世界光照纹理采集与绑定模块。</summary>
        public static WorldLightMapModule LightMap { get; } = new();

        /// <summary>法阵共享 HDR 复合渲染通道模块。</summary>
        public static SigilChannelModule Sigil { get; } = new();

        /// <summary>当前帧渲染上下文快照。</summary>
        public static RenderFrameContext FrameContext => FrameContextRef;

        /// <summary>当前帧渲染上下文只读引用。</summary>
        internal static ref readonly RenderFrameContext FrameContextRef
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                // 首读单点惰性采集，确保拿到全部 Mod 修改完毕后的最终视图矩阵
                if (!_contextCaptured && _frameCounter != 0 && !Main.dedServ)
                {
                    Shaders.AssertMainThread("RenderManager.FrameContext");
                    CaptureCurrentContext();
                }

                return ref _frameContext;
            }
        }

        /// <summary>每渲染帧开始前在主线程触发的通用提交事件。</summary>
        public static event Action? OnPreDrawSubmit;

        /// <summary>每渲染帧世界绘制前、SpriteBatch 未开启的离屏安全写入事件。</summary>
        public static event Action<GraphicsDevice>? OnPreDrawOffscreen;

        /// <summary>安全退订 <see cref="OnPreDrawSubmit"/>，并在跨线程卸载时等待当前帧提交返回。</summary>
        public static void UnsubscribePreDrawSubmit(Action handler)
        {
            lock (_lifecycleLock)
                OnPreDrawSubmit -= handler;

            // 仅在非提交回调线程（如 tML 后台卸载线程）等待在途提交返回，避免回调内自退订死锁
            WaitForActivePreDrawSubmit();
        }

        /// <summary>当前渲染帧号。</summary>
        public static ulong FrameId => Volatile.Read(ref _frameCounter);

        /// <summary>当前视图上下文修订号。</summary>
        public static ulong ContextRevision => FrameContextRef.ContextRevision;

        internal static bool IsUnloading => _unloading;

        public override void Load()
        {
            lock (_lifecycleLock)
            {
                _unloading = false;
                _frameCounter = 0;
                _contextRevision = 0;
                _lastDeltaTime = 0f;
                _contextCaptured = false;
                _frameContext = default;
#if DEBUG
                Shaders.SetLogger(Mod.Logger);
                Targets.SetLogger(Mod.Logger);
#endif
                Targets.ResetForLoad();
                PostProcess.ResetForLoad();
            }

            if (!Main.dedServ)
            {
                Sigil.Initialize();
                Main.RunOnMainThread(() =>
                {
                    Shaders.EnsureMainThreadBound(Environment.CurrentManagedThreadId);
                    PostProcess.InitializeOnMainThread();
                });
                Main.OnPreDraw += OnPreDraw;
                On_Main.DoDraw += Hook_DoDraw;
                On_Main.DoDraw_UpdateCameraPosition += Hook_DoDraw_UpdateCameraPosition;
                On_Lighting.LightTiles += Hook_Lighting_LightTiles;
                On_Main.DrawProjectiles += Hook_DrawProjectiles;
                On_Main.DrawDust += Hook_DrawDust;
                On_FilterManager.EndCapture_RenderTarget2D_RenderTarget2D_RenderTarget2D += Hook_FilterManager_EndCapture;
                On_Main.DrawInterface += Hook_DrawInterface;
                PlayerLayers.Load();
#if DEBUG
                _shaderHotReloader = ShaderHotReloader.TryStart(Shaders, Mod.Logger, Mod.Name);
#endif
            }
        }

        public override bool RequiresScreenTarget()
        {
            if (Main.dedServ || _unloading)
                return false;

            return Main.gameMenu ? PostProcess.ShouldCaptureInMenu() : PostProcess.ShouldCaptureScreenTarget();
        }

        public override void PostUpdateEverything()
        {
            if (Main.dedServ || IsUnloading)
                return;

            lock (_lifecycleLock)
            {
                if (IsUnloading)
                    return;

                PostProcess.StepAnimations(1f / 60f);
            }
        }

        public override void PostDrawTiles()
        {
            FlushTimingSafe(RenderTiming.AfterTiles);
        }

        public override void OnWorldUnload()
        {
            if (_unloading)
                return;

            Interlocked.Increment(ref _worldUnloadingCount);
            try
            {
                // 先以生命周期锁为屏障阻断后续 SubmitAll，再在锁外等待在途 SubmitAll 返回，避免与回调内持锁形成死锁
                lock (_lifecycleLock) { }
                WaitForActivePreDrawSubmit();

                lock (_lifecycleLock)
                {
                    if (!_unloading)
                    {
                        PostProcess.ResetAnimations();
                        PostProcess.ResetAllSettings();
                        PostProcess.CaptureAnimationBaseValues();
                        Instances.Clear();
                        PlayerLayers.Clear();
                        LightMap.ResetWorldState();
                    }
                }
            }
            finally
            {
                Interlocked.Decrement(ref _worldUnloadingCount);
            }
        }

        public override void Unload()
        {
            // 先置位卸载标记并摘除事件，再通过 _lifecycleLock 与可能正在运行的 OnPreDraw / Flush / EndFrame 严格串行化
            _unloading = true;

            if (!Main.dedServ)
            {
                Main.OnPreDraw -= OnPreDraw;
                On_Main.DoDraw -= Hook_DoDraw;
                On_Main.DoDraw_UpdateCameraPosition -= Hook_DoDraw_UpdateCameraPosition;
                On_Lighting.LightTiles -= Hook_Lighting_LightTiles;
                On_Main.DrawProjectiles -= Hook_DrawProjectiles;
                On_Main.DrawDust -= Hook_DrawDust;
                On_FilterManager.EndCapture_RenderTarget2D_RenderTarget2D_RenderTarget2D -= Hook_FilterManager_EndCapture;
                On_Main.DrawInterface -= Hook_DrawInterface;
                PlayerLayers.Unhook();
            }

            lock (_lifecycleLock)
            {
                OnPreDrawSubmit = null;
                OnPreDrawOffscreen = null;
            }

            // 等待锁外可能正在运行的 OnPreDrawSubmit / OnPreDrawOffscreen 回调完整返回后再卸载各渲染子模块，避免并发访问已卸载模块
            WaitForActivePreDrawSubmit();
            var spin = new SpinWait();
            while (Volatile.Read(ref _activePreDrawOffscreenCount) > 0)
                spin.SpinOnce();

            lock (_lifecycleLock)
            {
#if DEBUG
                _shaderHotReloader?.Dispose();
                _shaderHotReloader = null;
                Shaders.SetLogger(null);
                Targets.SetLogger(null);
#endif

                // 按依赖严格逆序卸载各渲染子模块（所有 GPU Buffer/RT 均安全派发到主线程释放）
                PostProcess.ResetAnimations();
                PostProcess.ResetAllSettings();
                PostProcess.Unload();
                Sigil.Unload();
                Instances.Unload();
                PlayerLayers.Unload();
                Commands.Unload();
                Meshes.Unload();
                Materials.Unload();
                LightMap.Unload();
                Targets.Unload();
                Shaders.Unload();

                _frameCounter = 0;
                _contextRevision = 0;
                _lastDeltaTime = 0f;
                _contextCaptured = false;
                _frameContext = default;
            }
        }

        /// <summary>使本帧已缓存的视图上下文失效，下次读取时按当前视口与相机重新采集。</summary>
        public static void InvalidateViewContext()
        {
            if (!Main.dedServ)
                Shaders.AssertMainThread("RenderManager.InvalidateViewContext");

            _contextCaptured = false;
        }

        private static void OnPreDraw(GameTime gameTime)
        {
            if (_unloading)
                return;

            Action? submitHandlers;
            bool hasInstances;
            lock (_lifecycleLock)
            {
                if (_unloading)
                    return;

                Shaders.EnsureMainThreadBound(Environment.CurrentManagedThreadId);
#if DEBUG
                _shaderHotReloader?.ProcessPendingOnMainThread();
#endif
                _frameCounter++;
                _lastDeltaTime = (float)gameTime.ElapsedGameTime.TotalSeconds;
                _contextCaptured = false;
                // 避免保存退出已进主菜单、后台 OnWorldUnload 尚未触发期间继续绑定旧世界光照图
                if (Main.gameMenu && LightMap.HasCapturedLightMap)
                    LightMap.ResetWorldState();
                submitHandlers = OnPreDrawSubmit;
                hasInstances = !Main.gameMenu && Volatile.Read(ref _worldUnloadingCount) == 0 && Instances.ActiveCount > 0;
                if (hasInstances || submitHandlers is not null)
                    Interlocked.Increment(ref _activePreDrawSubmitCount);
            }

            // 锁外提交持久化渲染实例并触发帧前提交事件，避免订阅方内部持锁或提交命令引发锁序死锁
            if (hasInstances || submitHandlers is not null)
            {
                try
                {
                    Volatile.Write(ref _preDrawSubmitThreadId, Environment.CurrentManagedThreadId);
                    if (!_unloading)
                    {
                        if (hasInstances && !Main.gameMenu)
                            Instances.SubmitAll(Commands);

                        submitHandlers?.Invoke();
                    }
                }
                finally
                {
                    Volatile.Write(ref _preDrawSubmitThreadId, 0);
                    Interlocked.Decrement(ref _activePreDrawSubmitCount);
                }
            }
        }

        private static void Hook_DoDraw(On_Main.orig_DoDraw orig, Main self, GameTime gameTime)
        {
            try
            {
                orig(self, gameTime);
            }
            finally
            {
                if (!_unloading && !Main.dedServ)
                {
                    lock (_lifecycleLock)
                    {
                        if (!_unloading)
                        {
                            Commands.EndFrame();
                            Meshes.EndFrame();
                            Materials.EndFrame();
                            Targets.EndFrame();
                        }
                    }
                }
            }
        }

        private static void Hook_DoDraw_UpdateCameraPosition(On_Main.orig_DoDraw_UpdateCameraPosition orig)
        {
            orig();
            if (!_unloading && !Main.dedServ)
            {
                PostProcess.NotifyPreDrawViewEffects(Main.GameViewMatrix.Effects);
                InvokePreDrawOffscreenSafe();
                ExecuteSigilOffscreenSafe();
            }
            // PreDrawOffscreen 早于本帧 LightTiles，受光着色器此时使用上一帧光照图或纯白回退图
            FlushTimingSafe(RenderTiming.PreDrawOffscreen, invalidateAfter: true);
        }

        private static void ExecuteSigilOffscreenSafe()
        {
            GraphicsDevice? gd = Main.graphics?.GraphicsDevice;
            if (gd is null || gd.IsDisposed)
                return;

            lock (_lifecycleLock)
            {
                if (_unloading)
                    return;

                Interlocked.Increment(ref _activePreDrawOffscreenCount);
            }

            try
            {
                if (!_unloading && !gd.IsDisposed)
                    Sigil.ExecuteOffscreen(gd);
            }
            finally
            {
                Interlocked.Decrement(ref _activePreDrawOffscreenCount);
            }
        }

        private static void InvokePreDrawOffscreenSafe()
        {
            GraphicsDevice? gd = Main.graphics?.GraphicsDevice;
            if (gd is null || gd.IsDisposed)
                return;

            Action<GraphicsDevice>? offscreenHandlers;
            lock (_lifecycleLock)
            {
                if (_unloading)
                    return;

                offscreenHandlers = OnPreDrawOffscreen;
                if (offscreenHandlers is null)
                    return;

                Interlocked.Increment(ref _activePreDrawOffscreenCount);
            }

            try
            {
                if (!_unloading && !gd.IsDisposed)
                    offscreenHandlers.Invoke(gd);
            }
            finally
            {
                Interlocked.Decrement(ref _activePreDrawOffscreenCount);
            }
        }

        private static void Hook_Lighting_LightTiles(On_Lighting.orig_LightTiles orig, Rectangle area)
        {
            orig(area);

            if (!_unloading && !Main.dedServ && !Main.gameMenu)
            {
                GraphicsDevice? gd = Main.graphics?.GraphicsDevice;
                if (gd is { IsDisposed: false })
                {
                    lock (_lifecycleLock)
                    {
                        if (!_unloading)
                            LightMap.CaptureFromCurrentCamera(gd);
                    }
                }
            }
        }

        private static void Hook_DrawProjectiles(On_Main.orig_DrawProjectiles orig, Main self)
        {
            FlushTimingSafe(RenderTiming.BeforeProjectiles);
            orig(self);
            FlushTimingSafe(RenderTiming.AfterProjectiles);
        }

        private static void Hook_DrawDust(On_Main.orig_DrawDust orig, Main self)
        {
            orig(self);
            FlushTimingSafe(RenderTiming.AfterDust);
        }

        private static void Hook_FilterManager_EndCapture(On_FilterManager.orig_EndCapture_RenderTarget2D_RenderTarget2D_RenderTarget2D orig,
            FilterManager self, RenderTarget2D finalTexture, RenderTarget2D screenTarget1, RenderTarget2D screenTarget2)
        {
            // 先让原版 EndCapture 完成 skyTarget + screenTarget 合成、原版滤镜、重力翻转并写入 Main.finalScreenTarget
            orig(self, finalTexture, screenTarget1, screenTarget2);

            if (!_unloading && !Main.dedServ)
            {
                GraphicsDevice? gd = Main.graphics?.GraphicsDevice;
                if (gd is { IsDisposed: false })
                {
                    lock (_lifecycleLock)
                    {
                        if (!_unloading)
                            PostProcess.ExecuteAfterEndCapture(gd, finalTexture);
                    }
                }
            }
        }

        private static void Hook_DrawInterface(On_Main.orig_DrawInterface orig, Main self, GameTime gameTime)
        {
            orig(self, gameTime);
            // DrawInterface 位于 EndCapture 之后（后备缓冲），刷新视口上下文避免沿用离屏 screenTarget 尺寸
            FlushTimingSafe(RenderTiming.AfterInterface, invalidateBefore: true);
        }

        /// <summary>在生命周期锁保护下按目标粒度刷出 <see cref="RenderTiming.Manual"/> 目标的待渲染批次。</summary>
        internal static void FlushTargetSafe(RenderTargetHandle target)
        {
            if (_unloading || Main.dedServ || !Commands.HasPendingManualCommands(target))
                return;

            lock (_lifecycleLock)
            {
                if (_unloading || Main.dedServ)
                    return;

                Commands.FlushTarget(target);
            }
        }

        private static void FlushTimingSafe(RenderTiming timing, bool invalidateBefore = false, bool invalidateAfter = false)
        {
            if (_unloading || Main.dedServ)
                return;

            lock (_lifecycleLock)
            {
                if (_unloading)
                    return;

                if (invalidateBefore)
                    _contextCaptured = false;

                Commands.Flush(timing);

                if (invalidateAfter)
                    _contextCaptured = false;
            }
        }

        private static void WaitForActivePreDrawSubmit()
        {
            if (Environment.CurrentManagedThreadId == Volatile.Read(ref _preDrawSubmitThreadId))
                return;

            var spin = new SpinWait();
            while (Volatile.Read(ref _activePreDrawSubmitCount) > 0)
                spin.SpinOnce();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void CaptureCurrentContext()
        {
            ulong nextRevision = _contextRevision + 1;
            _frameContext = RenderFrameContext.Capture(_frameCounter, nextRevision, _lastDeltaTime);
            Volatile.Write(ref _contextRevision, nextRevision);
            _contextCaptured = true;
        }
    }
}
