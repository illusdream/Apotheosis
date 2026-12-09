#nullable enable

using System;
using System.Collections.Generic;
using Apotheosis.Runtime.Sigils.Nodes;
using Apotheosis.Runtime.Sigils.Simulation;

namespace Apotheosis.Runtime.Sigils.Topology
{
    /// <summary>定义法阵环的槽位、节点与构筑规则。</summary>
    public abstract class SigilRing
    {
        private readonly SigilNode?[] _nodes;

        /// <summary>环类型标识。</summary>
        public abstract string RingType { get; }

        /// <summary>环占用的层级。</summary>
        public abstract SigilRingLevelId Level { get; }

        /// <summary>按固定序号排列的槽位。</summary>
        public IReadOnlyList<RingSlot> Slots { get; }

        internal bool IsAttached { get; set; }

        protected SigilRing(IEnumerable<RingSlot> slots)
        {
            ArgumentNullException.ThrowIfNull(slots);
            Slots = new List<RingSlot>(slots).AsReadOnly();
            _nodes = new SigilNode?[Slots.Count];
        }

        /// <summary>在节点更新前更新环。</summary>
        public virtual void OnTickRing(in SigilRingTickContext context)
        {
        }

        /// <summary>处理即将进入环内节点的能量包。</summary>
        public virtual void OnPacketEnterRing(in SigilInputContext context, EnergyPacket packet)
        {
        }

        /// <summary>获取指定槽位的节点。</summary>
        public SigilNode? GetNode(int slotIndex) => _nodes[slotIndex];

        internal void SetNodeInternal(int slotIndex, SigilNode? node)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(slotIndex);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(slotIndex, _nodes.Length);
            SigilNode? previous = _nodes[slotIndex];
            if (ReferenceEquals(previous, node))
                return;
            if (node?.IsAttached == true)
                throw new InvalidOperationException("Node already occupies a slot.");

            if (previous != null)
                previous.IsAttached = false;
            _nodes[slotIndex] = node;
            if (node != null)
                node.IsAttached = true;
        }

        internal void ClearAllNodes()
        {
            for (int i = 0; i < _nodes.Length; i++)
                SetNodeInternal(i, null);
        }

        /// <summary>校验指定槽位的节点变更。</summary>
        public virtual SigilEditResult CanPlaceNode(int slotIndex, SigilNode? node)
        {
            if ((uint)slotIndex >= (uint)Slots.Count)
                return SigilEditResult.SlotNotFound;
            return Slots[slotIndex].IsEditable ? SigilEditResult.Success : SigilEditResult.SlotNotEditable;
        }

        /// <summary>校验能否从法阵中移除此环。</summary>
        public virtual SigilEditResult CanRemove(Sigil sigil) => SigilEditResult.Success;
    }
}
