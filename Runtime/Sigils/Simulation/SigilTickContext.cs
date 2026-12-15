#nullable enable

using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Sigils.Hosting;
using Apotheosis.Runtime.Sigils.Topology;

namespace Apotheosis.Runtime.Sigils.Simulation
{
    /// <summary>提供节点每帧处理输入与输出的上下文。</summary>
    public readonly struct SigilTickContext
    {
        private readonly SigilRuntime _runtime;
        private readonly int _ringIndex;

        /// <summary>当前宿主。</summary>
        public ref readonly SigilHost Host
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => ref _runtime.Host;
        }

        /// <summary>当前槽位。</summary>
        public SlotAddress Address { get; }

        /// <summary>当前运行态。</summary>
        public SigilRuntimeState State
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _runtime.State;
        }

        /// <summary>当前超载热量。</summary>
        public float Overload
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _runtime.Overload;
        }

        /// <summary>载体消亡后的帧数。</summary>
        public int OrphanTicks
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _runtime.OrphanTicks;
        }

        /// <summary>本帧供节点处理的输入。</summary>
        public IReadOnlyList<EnergyPacket> PendingInputs { get; }

        internal SigilTickContext(SigilRuntime runtime, int ringIndex, SlotAddress address, IReadOnlyList<EnergyPacket> pendingInputs)
        {
            _runtime = runtime;
            _ringIndex = ringIndex;
            Address = address;
            PendingInputs = pendingInputs;
        }

        /// <summary>调整法阵超载热量。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AddOverload(float delta) => _runtime.AddOverload(delta);

        /// <summary>沿当前槽位的第一条出边发射能量包。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryEmit(EnergyPacket packet) => _runtime.TryEmit(_ringIndex, Address, packet);

        /// <summary>沿指定出边发射能量包。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryEmit(SlotAddress target, EnergyPacket packet) => _runtime.TryEmit(_ringIndex, Address, packet, target);

        /// <summary>将当前槽位的出边写入结果列表。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void GetOutgoingConnections(List<SigilConnection> results) => _runtime.GetOutgoingConnections(_ringIndex, Address, results);
    }
}
