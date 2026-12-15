#nullable enable

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Sigils.Nodes;
using Apotheosis.Runtime.Sigils.Simulation;
using Terraria.ModLoader.IO;

namespace Apotheosis.Runtime.Sigils.Topology
{
    /// <summary>定义法阵环的槽位、节点与挂载规则。</summary>
    public abstract class SigilRingDefinition
    {
        private SigilNodeDefinition?[] _nodes;

        /// <summary>环定义的完整类型名。</summary>
        public string TypeName => GetType().FullName ?? GetType().Name;

        /// <summary>环占用的层级。</summary>
        public abstract SigilRingLevelId Level { get; }

        /// <summary>按固定序号排列的槽位。</summary>
        public IReadOnlyList<RingSlot> Slots { get; }

        /// <summary>环是否已挂载到法阵。</summary>
        public bool IsAttached { get; internal set; }

        protected SigilRingDefinition(IEnumerable<RingSlot> slots)
        {
            ArgumentNullException.ThrowIfNull(slots);
            Slots = new List<RingSlot>(slots).AsReadOnly();
            _nodes = new SigilNodeDefinition?[Slots.Count];
        }

        /// <summary>获取指定槽位的节点定义。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public SigilNodeDefinition? GetNode(int slotIndex) => _nodes[slotIndex];

        /// <summary>创建指定槽位的默认节点。</summary>
        public virtual SigilNodeDefinition? CreateDefaultNode(int slotIndex) => null;

        /// <summary>为环内空槽填充默认节点。</summary>
        public void PopulateDefaultNodes()
        {
            for (int i = 0; i < _nodes.Length; i++)
            {
                if (_nodes[i] == null && CreateDefaultNode(i) is SigilNodeDefinition node)
                    SetNodeInternal(i, node);
            }
        }

        internal void SetNodeInternal(int slotIndex, SigilNodeDefinition? node)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(slotIndex);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(slotIndex, _nodes.Length);
            SigilNodeDefinition? previous = _nodes[slotIndex];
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

        /// <summary>校验环能否挂载到法阵。</summary>
        public virtual SigilEditResult CanAttachTo(Sigil sigil) => SigilEditResult.Success;

        /// <summary>校验能否从法阵中移除此环。</summary>
        public virtual SigilEditResult CanRemove(Sigil sigil) => SigilEditResult.Success;

        /// <summary>校验节点能否挂载到指定槽位。</summary>
        public virtual SigilEditResult CanAttachNode(Sigil sigil, int slotIndex, SigilNodeDefinition node) => SigilEditResult.Success;

        /// <summary>写入环配置。</summary>
        public virtual void SaveData(TagCompound tag)
        {
        }

        /// <summary>读取环配置。</summary>
        public virtual void LoadData(TagCompound tag)
        {
        }

        /// <summary>复制环配置及槽位中的节点定义。</summary>
        public virtual SigilRingDefinition Clone()
        {
            SigilRingDefinition clone = (SigilRingDefinition)MemberwiseClone();
            clone.IsAttached = false;
            SigilNodeDefinition?[] clonedNodes = new SigilNodeDefinition?[_nodes.Length];
            for (int i = 0; i < _nodes.Length; i++)
            {
                if (_nodes[i] is not SigilNodeDefinition node)
                    continue;

                SigilNodeDefinition nodeCopy = node.Clone();
                nodeCopy.IsAttached = true;
                clonedNodes[i] = nodeCopy;
            }

            clone._nodes = clonedNodes;
            return clone;
        }

        /// <summary>创建包含指定节点运行态的环运行态。</summary>
        public virtual SigilRingRuntime CreateRuntime(SigilNodeRuntime?[] nodes) => new(Level, nodes);
    }
}
