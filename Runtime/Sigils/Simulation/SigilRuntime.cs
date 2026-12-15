#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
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
        private readonly record struct ActiveNodeEntry(SlotAddress Address, SigilNodeRuntime Node);
        private readonly record struct BakedEdge(int TargetRingIndex, SlotAddress TargetAddress, float Distance, bool IsLocked);

        private readonly SigilRingRuntime[] _rings;
        private readonly int[] _slotOffsets;
        private readonly (int Start, int Count)[] _outgoing;
        private readonly BakedEdge[] _edges;
        private readonly List<ActiveNodeEntry> _activeNodes = new();
        private SigilHost _host;
        private SigilRuntimeState _state;
        private readonly List<InFlightPacket> _inFlight = new();
        private readonly Queue<InFlightPacket> _arrivals = new();
        private List<EnergyPacket>?[] _pending;
        private List<EnergyPacket>?[] _ready;
        private readonly BoundedObjectPool<List<EnergyPacket>> _batchPool;
        private float _overload;
        private int _delivering;

        int IIndexedSwapItem.SwapListIndex { get; set; } = RuntimeConstants.InvalidIndex;

        internal bool TouchedThisFrame;
        internal int MissedTouchTicks;

        /// <summary>当前运行态是否已被管理器销毁。</summary>
        public bool IsDisposed { get; private set; }

        /// <summary>按层级升序排列的环运行态。</summary>
        public IReadOnlyList<SigilRingRuntime> Rings { get; }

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
        public SigilRuntime(Sigil blueprint, SigilSimulationConfig? config = null, SigilHost host = default) : this(blueprint, config, in host, SigilRuntimeState.Active)
        {
        }

        internal SigilRuntime(Sigil blueprint, SigilSimulationConfig? config, in SigilHost host, SigilRuntimeState initialState)
        {
            ArgumentNullException.ThrowIfNull(blueprint);
            SigilRingLevelId[] levels = new SigilRingLevelId[blueprint.Rings.Count];
            blueprint.RingLevels.CopyTo(levels, 0);
            Array.Sort(levels);
            _rings = new SigilRingRuntime[levels.Length];
            _slotOffsets = new int[levels.Length];
            int slotCount = 0;
            for (int i = 0; i < levels.Length; i++)
            {
                SigilRingDefinition ring = blueprint.Rings[levels[i]];
                SigilNodeRuntime?[] nodes = new SigilNodeRuntime?[ring.Slots.Count];
                for (int j = 0; j < nodes.Length; j++)
                    nodes[j] = ring.GetNode(j)?.CreateRuntime();

                _rings[i] = ring.CreateRuntime(nodes);
                _slotOffsets[i] = slotCount;
                slotCount += nodes.Length;
            }

            Rings = Array.AsReadOnly(_rings);
            _outgoing = new (int Start, int Count)[slotCount];
            _edges = new BakedEdge[blueprint.Connections.Count];
            BakeEdges(blueprint, levels);
            _pending = new List<EnergyPacket>?[slotCount];
            _ready = new List<EnergyPacket>?[slotCount];
            _batchPool = new(initialCapacity: 8, maxSize: slotCount * 2, factory: static () => new List<EnergyPacket>());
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

        private void BakeEdges(Sigil blueprint, SigilRingLevelId[] levels)
        {
            // 先统计每槽出度，以前缀和划分连续区间，再按连接原序填充。
            for (int i = 0; i < _edges.Length; i++)
            {
                SlotAddress source = blueprint.Connections[i].Source;
                int ringIndex = Array.BinarySearch(levels, source.Level);
                _outgoing[_slotOffsets[ringIndex] + source.SlotIndex].Count++;
            }

            int start = 0;
            for (int i = 0; i < _outgoing.Length; i++)
            {
                int count = _outgoing[i].Count;
                _outgoing[i] = (start, 0);
                start += count;
            }

            for (int i = 0; i < _edges.Length; i++)
            {
                SigilConnection edge = blueprint.Connections[i];
                int sourceRingIndex = Array.BinarySearch(levels, edge.Source.Level);
                int targetRingIndex = Array.BinarySearch(levels, edge.Target.Level);
                ref (int Start, int Count) slice = ref _outgoing[_slotOffsets[sourceRingIndex] + edge.Source.SlotIndex];
                _edges[slice.Start + slice.Count++] = new BakedEdge(targetRingIndex, edge.Target, edge.Distance, edge.IsLocked);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private int FindRingIndex(SigilRingLevelId level)
        {
            for (int i = 0; i < _rings.Length; i++)
            {
                if (_rings[i].Level == level)
                    return i;
            }
            return -1;
        }

        /// <summary>按层级查找环运行态。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGetRing(SigilRingLevelId level, [NotNullWhen(true)] out SigilRingRuntime? ring)
        {
            int index = FindRingIndex(level);
            ring = index >= 0 ? _rings[index] : null;
            return ring != null;
        }

        /// <summary>按地址查找节点运行态。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGetNode(SlotAddress address, [NotNullWhen(true)] out SigilNodeRuntime? node)
        {
            node = TryGetRing(address.Level, out SigilRingRuntime? ring) && (uint)address.SlotIndex < (uint)ring.SlotCount ? ring.GetNode(address.SlotIndex) : null;
            return node != null;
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

            for (int ringIndex = 0; ringIndex < _rings.Length; ringIndex++)
            {
                SigilRingRuntime ring = _rings[ringIndex];
                for (int i = 0; i < ring.SlotCount; i++)
                {
                    SigilNodeRuntime? node = ring.GetNode(i);
                    if (node is null)
                        continue;

                    SlotAddress address = new(ring.Level, i);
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
            int ringIndex = FindRingIndex(target.Level);
            if (packet.IsDepleted || ringIndex < 0 || (uint)target.SlotIndex >= (uint)_rings[ringIndex].SlotCount ||
                _rings[ringIndex].GetNode(target.SlotIndex) == null || !HasPacketCapacity())
                return false;

            return Deliver(ringIndex, target, packet);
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

        /// <summary>沿起点的第一条出边发射能量包。</summary>
        public bool TryEmit(SlotAddress source, EnergyPacket packet)
        {
            int ringIndex = FindRingIndex(source.Level);
            return ringIndex >= 0 && (uint)source.SlotIndex < (uint)_rings[ringIndex].SlotCount && TryEmit(ringIndex, source, packet);
        }

        internal bool TryEmit(int ringIndex, SlotAddress source, EnergyPacket packet, SlotAddress? target = null)
        {
            if (IsDisposed)
                return false;

            ArgumentNullException.ThrowIfNull(packet);
            if (packet.IsDepleted)
                return false;

            (int start, int count) = _outgoing[_slotOffsets[ringIndex] + source.SlotIndex];
            for (int i = start; i < start + count; i++)
            {
                ref readonly BakedEdge edge = ref _edges[i];
                if (target.HasValue && edge.TargetAddress != target.Value)
                    continue;
                if (!HasPacketCapacity())
                    return false;

                float heat = Overload;
                float speed = Config.BaseDistancePerTick * Config.GetOverloadSpeedMultiplier(heat);
                int ticks = speed > 0f ? Math.Max(1, (int)MathF.Ceiling(edge.Distance / speed)) : 1;
                float totalLoss = MathF.Max(0f, edge.Distance * Config.BaseEnergyLossPerUnit * Config.GetOverloadLossMultiplier(heat));
                float lossPerTick = totalLoss / ticks;
                _inFlight.Add(new InFlightPacket(source, edge.TargetRingIndex, edge.TargetAddress, packet, ticks, lossPerTick));
                return true;
            }

            return false;
        }

        internal void GetOutgoingConnections(int ringIndex, SlotAddress source, List<SigilConnection> results)
        {
            ArgumentNullException.ThrowIfNull(results);
            results.Clear();
            (int start, int count) = _outgoing[_slotOffsets[ringIndex] + source.SlotIndex];
            for (int i = start; i < start + count; i++)
            {
                ref readonly BakedEdge edge = ref _edges[i];
                results.Add(new SigilConnection(source, edge.TargetAddress, edge.Distance, edge.IsLocked));
            }
        }

        /// <summary>清空所有传输与待处理输入。</summary>
        public void ClearInFlight()
        {
            _inFlight.Clear();
            _arrivals.Clear();
            for (int i = 0; i < _pending.Length; i++)
            {
                if (_pending[i] is List<EnergyPacket> pending)
                    ReturnBatch(pending);
                if (_ready[i] is List<EnergyPacket> ready)
                    ReturnBatch(ready);
                _pending[i] = null;
                _ready[i] = null;
            }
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
                Deliver(arrival.TargetRingIndex, arrival.TargetAddress, arrival.Packet);
        }

        private void TickRingsAndNodes()
        {
            // 在第一个钩子之前切换输入队列，本帧注入一律留到下帧。
            (_ready, _pending) = (_pending, _ready);

            for (int ringIndex = 0; ringIndex < _rings.Length; ringIndex++)
            {
                SigilRingRuntime ring = _rings[ringIndex];
                SigilRingTickContext context = new(this, ring);
                ring.OnTickRing(in context);
                if (IsDisposed)
                    return;
            }

            for (int ringIndex = 0; ringIndex < _rings.Length; ringIndex++)
            {
                SigilRingRuntime ring = _rings[ringIndex];
                for (int i = 0; i < ring.SlotCount; i++)
                {
                    SigilNodeRuntime? node = ring.GetNode(i);
                    if (node == null)
                        continue;

                    int slotIndex = _slotOffsets[ringIndex] + i;
                    List<EnergyPacket>? batch = _ready[slotIndex];
                    IReadOnlyList<EnergyPacket> inputs = Array.Empty<EnergyPacket>();
                    if (batch != null)
                    {
                        _ready[slotIndex] = null;
                        PendingInputCount -= batch.Count;
                        inputs = batch;
                    }

                    SigilTickContext context = new(this, ringIndex, new SlotAddress(ring.Level, i), inputs);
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
                flight.RemainingTicks--;
                float loss = flight.LossPerTick;
                if (dissipate)
                    loss += MathF.Max(0f, flatLoss) + flight.Packet.Energy * MathF.Max(0f, percentLoss);

                bool survived = flight.Packet.ConsumeEnergy(loss);
                if (!survived)
                {
                    DissipatedPacketCount++;
                    continue;
                }

                if (flight.RemainingTicks == 0)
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

        private bool Deliver(int ringIndex, SlotAddress target, EnergyPacket packet)
        {
            SigilRingRuntime ring = _rings[ringIndex];
            SigilNodeRuntime node = ring.GetNode(target.SlotIndex)!;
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
                    List<EnergyPacket> batch = _pending[_slotOffsets[ringIndex] + target.SlotIndex] ??= _batchPool.Rent();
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
