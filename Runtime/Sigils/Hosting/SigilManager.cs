#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Foundation.Collections;
using Apotheosis.Runtime.Sigils.Nodes;
using Apotheosis.Runtime.Sigils.Serialization;
using Apotheosis.Runtime.Sigils.Simulation;
using Apotheosis.Runtime.Sigils.Topology;
using Terraria.ModLoader;

namespace Apotheosis.Runtime.Sigils.Hosting
{
    /// <summary>全局法阵运行态托管、背包容差续活与载体绑定管理系统。</summary>
    public sealed class SigilManager : ModSystem
    {
        /// <summary>默认的背包法阵离包容差帧数（2 秒 @ 60 TPS）。</summary>
        public const int DefaultInventoryGraceTicks = 120;

        private static readonly IndexedSwapList<SigilRuntime> _activeRuntimes = new(64);
        private static readonly List<SigilRuntime> _tickSnapshot = new(64);
        private static int _inventoryGraceTicks = DefaultInventoryGraceTicks;
        private static bool _isTicking;
        private static bool _unloading;

        /// <summary>全局环定义注册表。</summary>
        public static SigilRingRegistry RingRegistry { get; } = new();

        /// <summary>全局节点定义注册表。</summary>
        public static SigilNodeRegistry NodeRegistry { get; } = new();

        /// <summary>背包托管法阵离包后的容差续活帧数（设负值时钳制为 0；0 表示单帧严格清扫）。</summary>
        public static int InventoryGraceTicks
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _inventoryGraceTicks;
            set => _inventoryGraceTicks = value < 0 ? 0 : value;
        }

        /// <summary>当前仍存活的法阵运行态数量。</summary>
        public static int ActiveRuntimeCount
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _activeRuntimes.Count;
        }

        /// <summary>注册程序集中的法阵环定义与节点定义。</summary>
        public static void RegisterAssemblyDefinitions(Assembly assembly)
        {
            ArgumentNullException.ThrowIfNull(assembly);
            foreach (Type type in assembly.GetTypes())
            {
                if (type.IsAbstract || type.ContainsGenericParameters || type.GetConstructor(Type.EmptyTypes) is null)
                    continue;

                if (type.IsSubclassOf(typeof(SigilRingDefinition)))
                    RingRegistry.Register(type);
                else if (type.IsSubclassOf(typeof(SigilNodeDefinition)))
                    NodeRegistry.Register(type);
            }
        }

        /// <summary>注册一份静态法阵并为其创建受托管的运行态实例。</summary>
        public static SigilRuntime? Register(Sigil sigil, in SigilHost host, SigilSimulationConfig? config = null, SigilRuntimeState initialState = SigilRuntimeState.Active)
        {
            ArgumentNullException.ThrowIfNull(sigil);
            if (_unloading)
                return null;

            SigilRuntime runtime = new(sigil, config, in host, initialState)
            {
                TouchedThisFrame = host.Kind == SigilHostKind.InventoryItem
            };

            _activeRuntimes.Add(runtime);
            return runtime;
        }

        /// <summary>判断指定运行态当前是否仍存活且受托管。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsAlive([NotNullWhen(true)] SigilRuntime? runtime)
            => runtime is not null && !runtime.IsDisposed && _activeRuntimes.Contains(runtime);

        /// <summary>对背包托管的法阵执行本帧续活，并同步其活跃/后台衰减状态。</summary>
        public static bool TouchInventoryHost(SigilRuntime? runtime, bool isActive)
        {
            if (!IsAlive(runtime) || runtime.HostKind != SigilHostKind.InventoryItem)
                return false;

            runtime.TouchedThisFrame = true;
            runtime.MissedTouchTicks = 0;

            if (runtime.State != SigilRuntimeState.OrphanDissipating)
                runtime.State = isActive ? SigilRuntimeState.Active : SigilRuntimeState.BackgroundDecay;

            return true;
        }

        /// <summary>主动解除载体绑定并切入逸散状态，直至能量耗尽闲置后自动回收。</summary>
        public static bool DetachCarrier(SigilRuntime? runtime)
        {
            if (!IsAlive(runtime) || runtime.HostKind != SigilHostKind.Carrier)
                return false;

            runtime.ClearCarrierTransform();
            runtime.State = SigilRuntimeState.OrphanDissipating;
            return true;
        }

        /// <summary>立即销毁指定运行态并从托管列表移除。</summary>
        public static bool Destroy(SigilRuntime? runtime)
        {
            if (!IsAlive(runtime))
                return false;

            DestroyRuntime(runtime);
            return true;
        }

        /// <summary>推进所有活跃法阵的宿主检查、容差清扫、模拟步进与逸散回收。</summary>
        public static void TickAll()
        {
            if (_isTicking || _activeRuntimes.Count == 0)
                return;

            _isTicking = true;
            try
            {
                _activeRuntimes.CopyTo(_tickSnapshot);

                // 阶段 1：宿主状态检查、背包容差清扫与失活载体自动脱钩
                int graceTicks = _inventoryGraceTicks;
                for (int i = 0; i < _tickSnapshot.Count; i++)
                {
                    SigilRuntime runtime = _tickSnapshot[i];
                    if (runtime.IsDisposed)
                        continue;

                    if (runtime.HostKind == SigilHostKind.InventoryItem && runtime.State != SigilRuntimeState.OrphanDissipating)
                    {
                        if (runtime.TouchedThisFrame)
                        {
                            runtime.TouchedThisFrame = false;
                            runtime.MissedTouchTicks = 0;
                        }
                        else
                        {
                            if (runtime.MissedTouchTicks >= graceTicks)
                            {
                                DestroyRuntime(runtime);
                                continue;
                            }

                            runtime.MissedTouchTicks++;
                            runtime.State = SigilRuntimeState.BackgroundDecay;
                        }
                    }

                    if (runtime.Host.HasCarrierTransform && runtime.State != SigilRuntimeState.OrphanDissipating && !runtime.Host.Transform.IsValid)
                    {
                        runtime.ClearCarrierTransform();
                        runtime.State = SigilRuntimeState.OrphanDissipating;
                    }
                }

                // 阶段 2：安全步进与逸散闲置自动回收
                for (int i = 0; i < _tickSnapshot.Count; i++)
                {
                    SigilRuntime runtime = _tickSnapshot[i];
                    if (runtime.IsDisposed)
                        continue;

                    runtime.Tick();

                    if (!runtime.IsDisposed && runtime.State == SigilRuntimeState.OrphanDissipating && runtime.IsIdle)
                        DestroyRuntime(runtime);
                }
            }
            finally
            {
                _tickSnapshot.Clear();
                _isTicking = false;
            }
        }

        /// <summary>清空当前世界全部动态法阵运行态（保留加载期注册表）。</summary>
        public static void ClearAll()
        {
            // 失活回调可能销毁其他运行态，每次从当前列表尾部移除。
            while (_activeRuntimes.Count > 0)
                DestroyRuntime(_activeRuntimes[_activeRuntimes.Count - 1]);
        }

        public override void Load()
        {
            _unloading = false;
            if (Mod?.Code is Assembly code)
                RegisterAssemblyDefinitions(code);
        }

        /// <summary>由帧总控调用，推进所有活跃法阵的帧尾更新。</summary>
        internal static void StepFrame()
        {
            if (!_unloading)
            {
                TickAll();
            }
        }

        public override void OnWorldUnload()
        {
            ClearAll();
        }

        public override void Unload()
        {
            _unloading = true;
            ClearAll();
            RingRegistry.Clear();
            NodeRegistry.Clear();
            SigilItemHostRules.Clear();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void DestroyRuntime(SigilRuntime runtime)
        {
            _activeRuntimes.Remove(runtime);
            runtime.MarkDisposed();
        }
    }
}
