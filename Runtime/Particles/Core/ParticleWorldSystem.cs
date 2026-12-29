#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using Apotheosis.Runtime.Particles.Systems;
using Apotheosis.Runtime.Rendering;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ModLoader;

namespace Apotheosis.Runtime.Particles.Core
{
    /// <summary>粒子系统全局生命周期托管 <see cref="ModSystem"/>，桥接主线程更新、渲染前提交与工作线程停机栅栏。</summary>
    public sealed class ParticleWorldSystem : ModSystem
    {
        private const float FixedLogicDeltaSeconds = 1f / 60f;
        private const int LightViewportPaddingTiles = 24;

        private static readonly object _lifecycleLock = new();
        private static volatile bool _unloading;
        private static volatile ParticleRuntime? _runtime;
        private static volatile ParticlePipeline? _pipeline;
        private static List<IParticleSimSystem>? _pendingSimSystems;
        private static List<IParticleRenderSystem>? _pendingRenderSystems;
        private static bool _renderSystemsInitialized;
        private static int _mainThreadId;
        private static int _activeTickCount;

        /// <summary>当前活跃粒子运行时（服务端或已卸载时为 <c>null</c>）。</summary>
        internal static ParticleRuntime? Runtime => _unloading ? null : _runtime;

        /// <summary>获取粒子运行时的最新统计快照。</summary>
        public static ParticleRuntimeStats GetStats()
        {
            ParticleRuntime? rt = Runtime;
            return rt is not null ? rt.GetStats() : default;
        }

        /// <summary>向粒子模拟管线注册自定义模拟系统（支持装载前暂存并在装载时刷入，按类型去重）。</summary>
        public static void RegisterSimSystem(IParticleSimSystem system)
        {
            ArgumentNullException.ThrowIfNull(system);
            if (Main.dedServ || _unloading)
                return;

            lock (_lifecycleLock)
            {
                if (_unloading)
                    return;

                ParticlePipeline? pipeline = _pipeline;
                if (pipeline is null)
                {
                    _pendingSimSystems ??= new List<IParticleSimSystem>();
                    Type systemType = system.GetType();
                    for (int i = 0; i < _pendingSimSystems.Count; i++)
                    {
                        if (_pendingSimSystems[i].GetType() == systemType)
                            return;
                    }

                    _pendingSimSystems.Add(system);
                    return;
                }

                pipeline.RegisterSimSystem(system);
            }
        }

        /// <summary>向粒子渲染管线注册自定义 Shader 粒度渲染系统（支持装载前暂存与后置注册主线程初始化后再入队，按类型去重）。</summary>
        public static void RegisterRenderSystem(IParticleRenderSystem system)
        {
            ArgumentNullException.ThrowIfNull(system);
            if (Main.dedServ || _unloading)
                return;

            Type systemType = system.GetType();
            ParticlePipeline? targetPipeline;

            lock (_lifecycleLock)
            {
                if (_unloading)
                    return;

                ParticlePipeline? pipeline = _pipeline;
                if (pipeline is null)
                {
                    _pendingRenderSystems ??= new List<IParticleRenderSystem>();
                    for (int i = 0; i < _pendingRenderSystems.Count; i++)
                    {
                        if (_pendingRenderSystems[i].GetType() == systemType)
                            return;
                    }

                    _pendingRenderSystems.Add(system);
                    return;
                }

                if (!_renderSystemsInitialized)
                {
                    pipeline.RegisterRenderSystem(system);
                    return;
                }

                if (pipeline.ContainsRenderSystem(systemType))
                    return;

                targetPipeline = pipeline;
            }

            // 迟到注册：释放 _lifecycleLock 后派发至主线程先完成初始化，成功后再写入管线，避免未初始化即被打包或提交
            Main.RunOnMainThread(() =>
            {
                if (_unloading || RenderManager.IsUnloading)
                    return;

                lock (_lifecycleLock)
                {
                    if (_unloading || RenderManager.IsUnloading || !ReferenceEquals(_pipeline, targetPipeline) || targetPipeline.ContainsRenderSystem(systemType))
                        return;

                    system.InitializeOnMainThread();
                    targetPipeline.RegisterRenderSystem(system);
                }
            });
        }

#if DEBUG
        /// <summary>仅在开发模式下断言当前调用位于游戏主线程。</summary>
        internal static void AssertMainThread(string operationName)
        {
            int mainId = Volatile.Read(ref _mainThreadId);
            if (mainId != 0 && Environment.CurrentManagedThreadId != mainId)
                throw new InvalidOperationException($"{operationName} 必须在主线程调用（当前线程 {Environment.CurrentManagedThreadId}，主线程 {mainId}）。");
        }
#endif

        public override void Load()
        {
            lock (_lifecycleLock)
            {
                _unloading = false;
                _renderSystemsInitialized = false;
                if (Main.dedServ)
                    return;

                var pipeline = new ParticlePipeline();
                if (_pendingSimSystems is not null)
                {
                    for (int i = 0; i < _pendingSimSystems.Count; i++)
                        pipeline.RegisterSimSystem(_pendingSimSystems[i]);
                    _pendingSimSystems = null;
                }

                if (_pendingRenderSystems is not null)
                {
                    for (int i = 0; i < _pendingRenderSystems.Count; i++)
                        pipeline.RegisterRenderSystem(_pendingRenderSystems[i]);
                    _pendingRenderSystems = null;
                }

                var rt = new ParticleRuntime();
                rt.SetLogger(Mod.Logger);
                rt.SetPipeline(pipeline);
                rt.Start();
                _pipeline = pipeline;
                _runtime = rt;
            }

            if (!Main.dedServ)
            {
                Main.RunOnMainThread(() => Volatile.Write(ref _mainThreadId, Environment.CurrentManagedThreadId));
                RenderManager.OnPreDrawSubmit += OnPreDrawSubmit;
            }
        }

        public override void PostSetupContent()
        {
            if (_unloading || Main.dedServ)
                return;

            // 主线程预热各粒子渲染系统的贴图与受保护材质，持 _lifecycleLock 与后台 Unload 及后置注册严格串行化
            Main.RunOnMainThread(static () =>
            {
                if (_unloading || RenderManager.IsUnloading)
                    return;

                lock (_lifecycleLock)
                {
                    ParticlePipeline? pipeline = _pipeline;
                    if (_unloading || RenderManager.IsUnloading || pipeline is null)
                        return;

                    pipeline.InitializeRenderSystemsOnMainThread();
                    _renderSystemsInitialized = true;
                }
            });
        }

        public override void PostUpdateEverything()
        {
            // 注意：ModSystem.PostUpdateEverything 仅在游戏世界内触发（主菜单不触发）；未来支持主菜单 UI 粒子时需补充 DoUpdate/UpdateUI 挂钩
            if (_unloading || Main.dedServ)
                return;

            ParticleRuntime? rt;
            lock (_lifecycleLock)
            {
                if (_unloading || _runtime is null)
                    return;
                rt = _runtime;
                Interlocked.Increment(ref _activeTickCount);
            }

            try
            {
                if (!Main.gamePaused && !Main.gameMenu)
                    rt.SubmitLightsOnMainThread();

                LightTileBounds lightBounds = CaptureLightTileBoundsOnMainThread(Main.gameMenu);
                rt.TickFromMainThread(FixedLogicDeltaSeconds, Main.gamePaused, Main.gameMenu, in lightBounds);
            }
            finally
            {
                Interlocked.Decrement(ref _activeTickCount);
            }
        }

        public override void OnWorldUnload()
        {
            if (_unloading || Main.dedServ)
                return;

            // OnWorldUnload 由 tML 在 ThreadPool 后台线程触发：锁内抓取引用、锁外等待重置栅栏，与 Unload 并发时由 Monitor 停机信号安全唤醒
            ParticleRuntime? rt;
            lock (_lifecycleLock)
            {
                if (_unloading)
                    return;
                rt = _runtime;
            }

            rt?.ResetWorldAndWait();
        }

        public override void Unload()
        {
            // 先置位卸载标记并安全退订渲染前提交事件，再持锁与可能运行中的 OnPreDrawSubmit / PostUpdateEverything 严格串行化
            _unloading = true;
            if (!Main.dedServ)
                RenderManager.UnsubscribePreDrawSubmit(OnPreDrawSubmit);

            ParticleRuntime? toShutdown;
            lock (_lifecycleLock)
            {
                toShutdown = _runtime;
                _runtime = null;
                _pipeline = null;
                _pendingSimSystems = null;
                _pendingRenderSystems = null;
                _renderSystemsInitialized = false;
                Volatile.Write(ref _mainThreadId, 0);
            }

            // 等待在途主线程 Tick 完整返回后再停机，杜绝与 TickFromMainThread 并发访问主线程暂存缓冲
            var spin = new SpinWait();
            while (Volatile.Read(ref _activeTickCount) > 0)
                spin.SpinOnce();

            // 锁外等待工作线程退出并释放资源，避免持锁 Join 引发潜在死锁
            toShutdown?.ShutdownAndWait();
        }

        private static LightTileBounds CaptureLightTileBoundsOnMainThread(bool isGameMenu)
        {
            if (isGameMenu || Main.dedServ)
                return default;

            int maxTilesX = Main.maxTilesX;
            int maxTilesY = Main.maxTilesY;
            if (maxTilesX <= 0 || maxTilesY <= 0)
                return default;

            Vector2 viewPos = Main.Camera.ScaledPosition;
            Vector2 viewSize = Main.Camera.ScaledSize;
            if (!float.IsFinite(viewPos.X) || !float.IsFinite(viewPos.Y)
                || !float.IsFinite(viewSize.X) || !float.IsFinite(viewSize.Y)
                || !(viewSize.X > 0f) || !(viewSize.Y > 0f))
            {
                return default;
            }

            const float invTileSize = 1f / 16f;
            int minX = Math.Clamp((int)MathF.Floor(viewPos.X * invTileSize) - LightViewportPaddingTiles, 0, maxTilesX);
            int minY = Math.Clamp((int)MathF.Floor(viewPos.Y * invTileSize) - LightViewportPaddingTiles, 0, maxTilesY);
            int maxX = Math.Clamp((int)MathF.Ceiling((viewPos.X + viewSize.X) * invTileSize) + LightViewportPaddingTiles, 0, maxTilesX);
            int maxY = Math.Clamp((int)MathF.Ceiling((viewPos.Y + viewSize.Y) * invTileSize) + LightViewportPaddingTiles, 0, maxTilesY);
            int width = maxX - minX;
            int height = maxY - minY;
            return width > 0 && height > 0 ? new LightTileBounds(minX, minY, width, height) : default;
        }

        private static void OnPreDrawSubmit()
        {
            if (_unloading || RenderManager.IsUnloading || Main.dedServ)
                return;

            lock (_lifecycleLock)
            {
                if (_unloading || RenderManager.IsUnloading)
                    return;

                _runtime?.SubmitRenderOnMainThread();
            }
        }
    }
}
