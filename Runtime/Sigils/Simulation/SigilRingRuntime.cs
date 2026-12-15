#nullable enable

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Sigils.Nodes;
using Apotheosis.Runtime.Sigils.Topology;

namespace Apotheosis.Runtime.Sigils.Simulation
{
    /// <summary>管理法阵环及其槽位中的节点运行态。</summary>
    public class SigilRingRuntime
    {
        private readonly SigilNodeRuntime?[] _nodes;

        /// <summary>环占用的层级。</summary>
        public SigilRingLevelId Level { get; }

        /// <summary>环内槽位数量。</summary>
        public int SlotCount => _nodes.Length;

        /// <summary>按槽位序号排列的节点运行态。</summary>
        public IReadOnlyList<SigilNodeRuntime?> Nodes { get; }

        public SigilRingRuntime(SigilRingLevelId level, SigilNodeRuntime?[] nodes)
        {
            ArgumentNullException.ThrowIfNull(nodes);

            Level = level;
            _nodes = nodes;
            Nodes = Array.AsReadOnly(_nodes);
        }

        /// <summary>获取指定槽位的节点运行态。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public SigilNodeRuntime? GetNode(int slotIndex) => _nodes[slotIndex];

        /// <summary>在节点更新前更新环。</summary>
        public virtual void OnTickRing(in SigilRingTickContext context)
        {
        }

        /// <summary>处理即将进入环内节点的能量包。</summary>
        public virtual void OnPacketEnterRing(in SigilInputContext context, EnergyPacket packet)
        {
        }
    }
}
