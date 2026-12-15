#nullable enable

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Apotheosis.Runtime.Foundation;
using Apotheosis.Runtime.Foundation.Collections;
using Apotheosis.Runtime.Sigils.Hosting;
using Apotheosis.Runtime.Sigils.Nodes;
using Apotheosis.Runtime.Sigils.Topology;

namespace Apotheosis.Runtime.Sigils.Simulation
{
    /// <summary>推进一份法阵的节点、能量传输与超载状态。</summary>
    public sealed class SigilRuntime : IIndexedSwapItem
    {
        private readonly record struct ActiveNodeEntry(SlotAddress Address, SigilNode Node);

        private readonly List<ActiveNodeEntry> _activeNodes = new();
        private SigilHost _host;
        private SigilRuntimeState _state;
        private readonly List<InFlightPacket> _inFlight = new();
        private readonly Queue<InFlightPacket> _arrivals = new();
        private readonly List<SigilRingLevelId> _levels = new();
        private Dictionary<SlotAddress, List<EnergyPacket>> _pending = new();
        private Dictionary<SlotAddress, List<EnergyPacket>> _ready = new();
        private readonly BoundedObjectPool<List<EnergyPacket>> _batchPool = new(initialCapacity: 8, maxSize: 64, factory: static () => new List<EnergyPacket>());
        private float _overload;
        private int _delivering;

        int IIndexedSwapItem.SwapListIndex { get; set; } = RuntimeConstants.InvalidIndex;

        internal bool TouchedThisFrame;
        internal int MissedTouchTicks;

        /// <summary>当前运行态是否已被管理器销毁。</summary>
        public bool IsDisposed { get; private set; }

        /// <summary>此实例使用的静态法阵。</summary>
        public Sigil Sigil { get; }

        /// <summary>此实例使用的模拟参数。</summary>
        public SigilSimulationConfig Config { get; }

        /// <summary>当前宿主。</summary>
        public ref readonly SigilHost Host
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => ref _host;
        }

        /// <summary>当前宿主类型。</summary>
        public SigilHostKind HostKind
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _host.Kind;
        }

        /// <summary>当前运行态。</summary>
        public SigilRuntimeState State
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _state;
            set
            {
                if (IsDisposed || _state == value)
                    return;

                SigilRuntimeState previous = _state;
                _state = value;
                if (previous == SigilRuntimeState.OrphanDissipating || value == SigilRuntimeState.OrphanDissipating)
                    OrphanTicks = 0;

                if (value == SigilRuntimeState.Active)
                    ActivateAllNodes();
                else if (previous == SigilRuntimeState.Active)
                    DeactivateAllNodes();
            }
        }

        /// <summary>当前超载热量。</summary>
        public float Overload
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => MathF.Min(_overload, MathF.Max(0f, Config.MaxOverload));
        }

        /// <summary>进入载体消亡状态后已经过的帧数。</summary>
        public int OrphanTicks { get; private set; }

        /// <summary>按发射顺序排列的在途包。</summary>
        public IReadOnlyList<InFlightPacket> ActivePackets { get; }

        /// <summary>尚未交给节点处理的输入包数。</summary>
        public int PendingInputCount { get; private set; }

        /// <summary>当前是否已无在途包与待处理输入。</summary>
        public bool IsIdle
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _inFlight.Count == 0 && PendingInputCount == 0 && _arrivals.Count == 0 && _delivering == 0;
        }

        /// <summary>因活跃包达到上限而被拦截的次数。</summary>
        public int BlockedEmitCount { get; private set; }

        /// <summary>传输或接收期间消散的包数。</summary>
        public int DissipatedPacketCount { get; private set; }

        /// <summary>为指定法阵创建独立的运行实例。</summary>
        public SigilRuntime(Sigil sigil, SigilSimulationConfig? config = null, in SigilHost host = default, SigilRuntimeState initialState = SigilRuntimeState.Active)
        {
            ArgumentNullException.ThrowIfNull(sigil);
            Sigil = sigil;
            Config = config ?? new SigilSimulationConfig();
            ActivePackets = _inFlight.AsReadOnly();
            _host = host;
            _state = initialState;
            if (_state == SigilRuntimeState.Active)
            {
                try
                {
                    ActivateAllNodes();
                }
                catch
                {
                    // 构造失败后调用方拿不到实例，须在此释放已绑定的资源。
                    MarkDisposed();
                    throw;
                }
            }
        }

        /// <summary>更换宿主并重新绑定活跃节点。</summary>
        public void SetHost(in SigilHost newHost)
        {
            if (IsDisposed || _host == newHost)
                return;

            if (_state != SigilRuntimeState.Active || _activeNodes.Count == 0)
            {
                _host = newHost;
                return;
            }

            DeactivateAllNodes();
            if (IsDisposed)
                return;

            _host = newHost;
            if (_state == SigilRuntimeState.Active)
                ActivateAllNodes();
        }

        /// <summary>解除载体变换绑定。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void ClearCarrierTransform() => _host = _host.WithoutCarrierTransform();

        private void ActivateAllNodes()
        {
            if (IsDisposed || _state != SigilRuntimeState.Active || _activeNodes.Count > 0)
                return;

            CollectSortedLevels();
            for (int levelIndex = 0; levelIndex < _levels.Count; levelIndex++)
            {
                SigilRingLevelId level = _levels[levelIndex];
                if (!Sigil.TryGetRing(level, out SigilRing? ring))
                    continue;

                for (int i = 0; i < ring.Slots.Count; i++)
                {
                    SigilNode? node = ring.GetNode(i);
                    if (node is null)
                        continue;

                    SlotAddress address = new(level, i);
                    _activeNodes.Add(new ActiveNodeEntry(address, node));
                    SigilNodeLifecycleContext context = new(this, address);
                    node.OnActivate(in context);
                    if (IsDisposed || _state != SigilRuntimeState.Active)
                        return;
                }
            }
        }

        private void DeactivateNodeAt(int index)
        {
            ActiveNodeEntry entry = _activeNodes[index];
            _activeNodes.RemoveAt(index);
            SigilNodeLifecycleContext context = new(this, entry.Address);
            entry.Node.OnDeactivate(in context);
        }

        private void DeactivateAllNodes()
        {
            bool leavingActive = _state != SigilRuntimeState.Active;
            Exception? failure = null;
            while (_activeNodes.Count > 0)
            {
                try
                {
                    DeactivateNodeAt(_activeNodes.Count - 1);
                }
                catch (Exception ex)
                {
                    // 单个节点退订失败不应阻止其他节点释放资源。
                    failure ??= ex;
                }

                // 失活回调可能重新启用运行态，此时剩余记录已归新一轮激活所有。
                if (leavingActive && _state == SigilRuntimeState.Active)
                    break;
            }

            if (failure is not null)
                ExceptionDispatchInfo.Throw(failure);
        }

        /// <summary>调整法阵的超载热量。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AddOverload(float delta)
        {
            if (IsDisposed || !float.IsFinite(delta))
                return;
            _overload = Math.Clamp(Overload + delta, 0f, MathF.Max(0f, Config.MaxOverload));
        }

        /// <summary>将外部能量包送入指定节点。</summary>
        public bool TryInjectEnergy(SlotAddress target, EnergyPacket packet)
        {
            if (IsDisposed)
                return false;

            ArgumentNullException.ThrowIfNull(packet);
            SigilNode? node = Sigil.GetNode(target);
            if (packet.IsDepleted || node == null || !HasPacketCapacity())
                return false;

            return Deliver(target, Sigil.Rings[target.Level], node, packet);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool HasPacketCapacity()
        {
            // 接收钩子可再次注能，尚在交付中的旧包仍须保留名额。
            if (_inFlight.Count + PendingInputCount + _arrivals.Count + _delivering < Config.MaxActivePackets)
                return true;

            BlockedEmitCount++;
            return false;
        }

        internal bool TryEmit(SlotAddress source, SlotAddress target, EnergyPacket packet)
        {
            if (IsDisposed)
                return false;

            ArgumentNullException.ThrowIfNull(packet);
            if (packet.IsDepleted)
                return false;

            for (int i = 0; i < Sigil.Connections.Count; i++)
            {
                SigilConnection edge = Sigil.Connections[i];
                if (edge.Source != source || edge.Target != target)
                    continue;
                if (!HasPacketCapacity())
                    return false;

                float heat = Overload;
                float speed = Config.BaseDistancePerTick * Config.GetOverloadSpeedMultiplier(heat);
                int ticks = speed > 0f ? Math.Max(1, (int)MathF.Ceiling(edge.Distance / speed)) : 1;
                float totalLoss = MathF.Max(0f, edge.Distance * Config.BaseEnergyLossPerUnit * Config.GetOverloadLossMultiplier(heat));
                float lossPerTick = totalLoss / ticks;
                _inFlight.Add(new InFlightPacket(edge, packet, ticks, lossPerTick));
                return true;
            }

            return false;
        }

        /// <summary>清空所有传输与待处理输入。</summary>
        public void ClearInFlight()
        {
            _inFlight.Clear();
            _arrivals.Clear();
            foreach (List<EnergyPacket> batch in _pending.Values)
                ReturnBatch(batch);
            foreach (List<EnergyPacket> batch in _ready.Values)
                ReturnBatch(batch);
            _pending.Clear();
            _ready.Clear();
            PendingInputCount = 0;
        }

        internal void MarkDisposed()
        {
            if (IsDisposed)
                return;

            IsDisposed = true;
            try
            {
                DeactivateAllNodes();
            }
            finally
            {
                _host = default;
                TouchedThisFrame = false;
                MissedTouchTicks = 0;
                ClearInFlight();
                _batchPool.Clear();
                _levels.Clear();
            }
        }

        /// <summary>依次更新环和节点、推进传输并交付抵达包。</summary>
        public void Tick()
        {
            if (IsDisposed)
                return;

            TickRingsAndNodes();
            if (IsDisposed)
                return;

            AdvancePackets();
            while (!IsDisposed && _arrivals.TryDequeue(out InFlightPacket arrival))
            {
                SigilNode? node = Sigil.GetNode(arrival.Target);
                if (node == null)
                    DissipatedPacketCount++;
                else
                    Deliver(arrival.Target, Sigil.Rings[arrival.Target.Level], node, arrival.Packet);
            }
        }

        private void CollectSortedLevels()
        {
            _levels.Clear();
            foreach (SigilRingLevelId level in Sigil.RingLevels)
                _levels.Add(level);
            _levels.Sort();
        }

        private void TickRingsAndNodes()
        {
            // 在第一个钩子之前切换输入队列，本帧注入一律留到下帧。
            (_ready, _pending) = (_pending, _ready);
            CollectSortedLevels();

            for (int levelIndex = 0; levelIndex < _levels.Count; levelIndex++)
            {
                SigilRingLevelId level = _levels[levelIndex];
                if (Sigil.TryGetRing(level, out SigilRing? ring))
                {
                    SigilRingTickContext context = new(this, level);
                    ring.OnTickRing(in context);
                    if (IsDisposed)
                        return;
                }
            }

            for (int levelIndex = 0; levelIndex < _levels.Count; levelIndex++)
            {
                SigilRingLevelId level = _levels[levelIndex];
                if (!Sigil.TryGetRing(level, out SigilRing? ring))
                    continue;

                for (int i = 0; i < ring.Slots.Count; i++)
                {
                    SigilNode? node = ring.GetNode(i);
                    if (node == null)
                        continue;

                    SlotAddress address = new(level, i);
                    IReadOnlyList<EnergyPacket> inputs = Array.Empty<EnergyPacket>();
                    if (_ready.Remove(address, out List<EnergyPacket>? batch))
                    {
                        PendingInputCount -= batch.Count;
                        inputs = batch;
                    }

                    SigilTickContext context = new(this, address, inputs);
                    try
                    {
                        node.OnTick(in context);
                    }
                    finally
                    {
                        if (batch != null)
                            ReturnBatch(batch);
                    }

                    if (IsDisposed)
                        return;
                }
            }

            // 拓扑编辑可能已经移除原定接收输入的槽位。
            foreach (List<EnergyPacket> missing in _ready.Values)
            {
                DissipatedPacketCount += missing.Count;
                PendingInputCount -= missing.Count;
                ReturnBatch(missing);
            }
            _ready.Clear();
        }

        private void AdvancePackets()
        {
            float flatLoss = 0f;
            float percentLoss = 0f;
            bool dissipate = State == SigilRuntimeState.OrphanDissipating && Config.EvaluateDissipation(OrphanTicks, out flatLoss, out percentLoss);

            // 原地紧凑保留在途包，让同帧抵达的包保持发射顺序。
            int remaining = 0;
            for (int i = 0; i < _inFlight.Count; i++)
            {
                InFlightPacket flight = _inFlight[i];
                flight.ElapsedTicks++;
                float loss = flight.LossPerTick;
                if (dissipate)
                    loss += MathF.Max(0f, flatLoss) + flight.Packet.Energy * MathF.Max(0f, percentLoss);

                bool survived = flight.Packet.ConsumeEnergy(loss);
                if (!survived)
                {
                    DissipatedPacketCount++;
                    continue;
                }

                if (flight.ElapsedTicks >= flight.TotalTicks)
                {
                    _arrivals.Enqueue(flight);
                    continue;
                }

                _inFlight[remaining++] = flight;
            }
            _inFlight.RemoveRange(remaining, _inFlight.Count - remaining);

            if (State == SigilRuntimeState.OrphanDissipating)
                OrphanTicks++;
            _overload = MathF.Max(0f, Overload - MathF.Max(0f, Config.OverloadCoolPerTick));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void ReturnBatch(List<EnergyPacket> batch)
        {
            batch.Clear();
            if (!IsDisposed)
                _batchPool.Return(batch);
        }

        private bool Deliver(SlotAddress target, SigilRing ring, SigilNode node, EnergyPacket packet)
        {
            _delivering++;
            try
            {
                SigilInputContext context = new(this, target);
                ring.OnPacketEnterRing(in context, packet);
                if (IsDisposed)
                    return false;

                bool retain = !packet.IsDepleted && node.OnInputEnergy(in context, packet);
                if (IsDisposed)
                    return false;

                if (packet.IsDepleted)
                {
                    DissipatedPacketCount++;
                    return false;
                }

                if (retain)
                {
                    if (!_pending.TryGetValue(target, out List<EnergyPacket>? batch))
                    {
                        batch = _batchPool.Rent();
                        _pending.Add(target, batch);
                    }
                    batch.Add(packet);
                    PendingInputCount++;
                }
                return true;
            }
            finally
            {
                _delivering--;
            }
        }
    }
}
