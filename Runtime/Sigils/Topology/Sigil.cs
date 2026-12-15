#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Apotheosis.Runtime.Sigils.Nodes;
using Microsoft.Xna.Framework;

namespace Apotheosis.Runtime.Sigils.Topology
{
    /// <summary>管理法阵的环、节点与有向连接。</summary>
    public sealed class Sigil
    {
        private readonly Dictionary<SigilRingLevelId, SigilRingDefinition> _rings = new();
        private readonly List<SigilConnection> _connections = new();

        /// <summary>按层级索引的已挂载环。</summary>
        public IReadOnlyDictionary<SigilRingLevelId, SigilRingDefinition> Rings { get; }

        /// <summary>法阵当前的有向连接。</summary>
        public IReadOnlyList<SigilConnection> Connections { get; }

        internal Dictionary<SigilRingLevelId, SigilRingDefinition>.KeyCollection RingLevels => _rings.Keys;

        public Sigil()
        {
            Rings = _rings.AsReadOnly();
            Connections = _connections.AsReadOnly();
        }

        /// <summary>复制法阵的全部环、节点定义和连接。</summary>
        public Sigil Clone()
        {
            Sigil clone = new();
            foreach (SigilRingDefinition ring in _rings.Values)
            {
                // 复制已验证的拓扑，不在尚未完整的副本上重跑挂载规则。
                SigilRingDefinition copy = ring.Clone();
                clone._rings.Add(copy.Level, copy);
                copy.IsAttached = true;
            }
            clone._connections.AddRange(_connections);
            return clone;
        }

        /// <summary>将环挂载至其声明的层级。</summary>
        public SigilEditResult TryAddRing(SigilRingDefinition ring)
        {
            ArgumentNullException.ThrowIfNull(ring);
            if (ring.Level == SigilRingLevelId.None)
                return SigilEditResult.InvalidLevel;
            if (ring.IsAttached)
                return SigilEditResult.RingAlreadyAttached;
            if (_rings.ContainsKey(ring.Level))
                return SigilEditResult.LevelOccupied;

            SigilEditResult result = ring.CanAttachTo(this);
            if (result != SigilEditResult.Success)
                return result;

            _rings.Add(ring.Level, ring);
            ring.IsAttached = true;
            return SigilEditResult.Success;
        }

        /// <summary>移除指定层级的环、环内节点及关联连接。</summary>
        public SigilEditResult TryRemoveRing(SigilRingLevelId level)
        {
            if (!_rings.TryGetValue(level, out SigilRingDefinition? ring))
                return SigilEditResult.RingNotFound;

            SigilEditResult result = ring.CanRemove(this);
            if (result != SigilEditResult.Success)
                return result;

            for (int i = 0; i < _connections.Count; i++)
            {
                SigilConnection edge = _connections[i];
                if (edge.IsLocked && edge.Source.Level != edge.Target.Level && (edge.Source.Level == level || edge.Target.Level == level))
                    return SigilEditResult.LockedConnectionConflict;
            }

            for (int i = _connections.Count - 1; i >= 0; i--)
            {
                SigilConnection edge = _connections[i];
                if (edge.Source.Level == level || edge.Target.Level == level)
                    _connections.RemoveAt(i);
            }

            ring.ClearAllNodes();
            ring.IsAttached = false;
            _rings.Remove(level);
            return SigilEditResult.Success;
        }

        /// <summary>变更槽位节点并清除失效的连接。</summary>
        public SigilEditResult TrySetNode(SlotAddress address, SigilNodeDefinition? node)
        {
            if (!TryResolve(address, out SigilRingDefinition? ring))
                return SigilEditResult.SlotNotFound;
            if (node?.IsAttached == true && !ReferenceEquals(ring.GetNode(address.SlotIndex), node))
                return SigilEditResult.NodeAlreadyAttached;

            if (!ring.Slots[address.SlotIndex].IsEditable)
                return SigilEditResult.SlotNotEditable;

            if (node != null)
            {
                SigilEditResult result = ring.CanAttachNode(this, address.SlotIndex, node);
                if (result != SigilEditResult.Success)
                    return result;
                result = node.CanAttachTo(this, address);
                if (result != SigilEditResult.Success)
                    return result;
            }

            PortRule rule = node?.PortRule ?? default;
            int inputs = 0;
            int outputs = 0;

            // 先为锁定边预留容量，拒绝替换时不修改拓扑。
            foreach (SigilConnection edge in _connections)
            {
                if (!edge.IsLocked)
                    continue;
                if (edge.Target == address && !rule.CanAddInput(inputs++))
                    return SigilEditResult.LockedConnectionConflict;
                if (edge.Source == address && !rule.CanAddOutput(outputs++))
                    return SigilEditResult.LockedConnectionConflict;
            }

            // 按添加顺序分配剩余容量，优先保留较早的非锁定边。
            _connections.RemoveAll(edge =>
            {
                if (edge.IsLocked)
                    return false;
                if (edge.Target == address)
                    return !rule.CanAddInput(inputs++);
                if (edge.Source == address)
                    return !rule.CanAddOutput(outputs++);
                return false;
            });

            ring.SetNodeInternal(address.SlotIndex, node);
            return SigilEditResult.Success;
        }

        internal void SetNodeUnchecked(SlotAddress address, SigilNodeDefinition? node)
        {
            if (!TryResolve(address, out SigilRingDefinition? ring))
                throw new ArgumentOutOfRangeException(nameof(address));
            ring.SetNodeInternal(address.SlotIndex, node);
        }

        /// <summary>连接具有可用输出和输入端口的两个槽位。</summary>
        public SigilEditResult TryConnect(SlotAddress source, SlotAddress target, bool isLocked = false)
        {
            if (!TryResolve(source, out SigilRingDefinition? fromRing) || !TryResolve(target, out SigilRingDefinition? toRing))
                return SigilEditResult.SlotNotFound;
            if (source == target)
                return SigilEditResult.SelfConnection;
            SigilNodeDefinition? sourceNode = fromRing.GetNode(source.SlotIndex);
            SigilNodeDefinition? targetNode = toRing.GetNode(target.SlotIndex);
            if (sourceNode?.HasOutput != true || targetNode?.HasInput != true)
                return SigilEditResult.MissingRequiredPort;

            int outputs = 0;
            int inputs = 0;
            for (int i = 0; i < _connections.Count; i++)
            {
                SigilConnection edge = _connections[i];
                if (edge.Source == source && edge.Target == target)
                    return SigilEditResult.DuplicateConnection;
                if (edge.Source == source)
                    outputs++;
                if (edge.Target == target)
                    inputs++;
            }

            RingSlot from = fromRing.Slots[source.SlotIndex];
            RingSlot to = toRing.Slots[target.SlotIndex];
            if (!sourceNode.PortRule.CanAddOutput(outputs) || !targetNode.PortRule.CanAddInput(inputs))
                return SigilEditResult.PortLimitReached;

            _connections.Add(new SigilConnection(source, target, Vector2.Distance(from.LocalPosition, to.LocalPosition), isLocked));
            return SigilEditResult.Success;
        }

        /// <summary>断开指定方向的非锁定连接。</summary>
        public SigilEditResult TryDisconnect(SlotAddress source, SlotAddress target)
        {
            for (int i = 0; i < _connections.Count; i++)
            {
                SigilConnection edge = _connections[i];
                if (edge.Source != source || edge.Target != target)
                    continue;
                if (edge.IsLocked)
                    return SigilEditResult.LockedConnectionConflict;

                _connections.RemoveAt(i);
                return SigilEditResult.Success;
            }

            return SigilEditResult.ConnectionNotFound;
        }

        /// <summary>按层级查找环。</summary>
        public bool TryGetRing(SigilRingLevelId level, [NotNullWhen(true)] out SigilRingDefinition? ring) => _rings.TryGetValue(level, out ring);

        private bool TryResolve(SlotAddress address, [NotNullWhen(true)] out SigilRingDefinition? ring)
        {
            return TryGetRing(address.Level, out ring) && (uint)address.SlotIndex < (uint)ring.Slots.Count;
        }

        /// <summary>按地址查找槽位。</summary>
        public bool TryGetSlot(SlotAddress address, out RingSlot slot)
        {
            if (TryResolve(address, out SigilRingDefinition? ring))
            {
                slot = ring.Slots[address.SlotIndex];
                return true;
            }

            slot = default;
            return false;
        }

        /// <summary>获取地址上的节点，空槽或无效地址返回 null。</summary>
        public SigilNodeDefinition? GetNode(SlotAddress address) => TryResolve(address, out SigilRingDefinition? ring) ? ring.GetNode(address.SlotIndex) : null;

        /// <summary>按地址查找节点定义。</summary>
        public bool TryGetNode(SlotAddress address, [NotNullWhen(true)] out SigilNodeDefinition? node)
        {
            node = GetNode(address);
            return node != null;
        }

        /// <summary>用指定槽位的出边填充结果列表。</summary>
        public void GetOutgoingConnections(SlotAddress address, List<SigilConnection> results)
        {
            ArgumentNullException.ThrowIfNull(results);
            results.Clear();
            for (int i = 0; i < _connections.Count; i++)
            {
                SigilConnection edge = _connections[i];
                if (edge.Source == address)
                    results.Add(edge);
            }
        }

        /// <summary>用指定槽位的入边填充结果列表。</summary>
        public void GetIncomingConnections(SlotAddress address, List<SigilConnection> results)
        {
            ArgumentNullException.ThrowIfNull(results);
            results.Clear();
            for (int i = 0; i < _connections.Count; i++)
            {
                SigilConnection edge = _connections[i];
                if (edge.Target == address)
                    results.Add(edge);
            }
        }
    }
}
