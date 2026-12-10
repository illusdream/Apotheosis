#nullable enable

using System;
using System.Collections.Generic;
using Apotheosis.Runtime.Sigils.Nodes;
using Apotheosis.Runtime.Sigils.Topology;
using Terraria.ModLoader.IO;

namespace Apotheosis.Runtime.Sigils.Serialization
{
    /// <summary>提供法阵静态构筑的 <see cref="TagCompound"/> 序列化与反序列化。</summary>
    public static class SigilSerializer
    {
        private const string KeyRings = "Rings";
        private const string KeyRingType = "RingType";
        private const string KeyLevel = "Level";
        private const string KeySlots = "Slots";
        private const string KeyNodeType = "NodeType";
        private const string KeyNodeData = "NodeData";
        private const string KeyConnections = "Connections";
        private const string KeySourceLevel = "SourceLevel";
        private const string KeySourceSlot = "SourceSlot";
        private const string KeyTargetLevel = "TargetLevel";
        private const string KeyTargetSlot = "TargetSlot";
        private const string KeyIsLocked = "IsLocked";

        /// <summary>将法阵的静态环、全槽位节点与连接写入 <see cref="TagCompound"/>。</summary>
        public static TagCompound Save(Sigil sigil)
        {
            ArgumentNullException.ThrowIfNull(sigil);

            TagCompound tag = new();

            // 按层级枚举整数值升序输出环，确保序列化结果具有确定性。
            List<SigilRingLevelId> levels = new(sigil.Rings.Count);
            foreach (SigilRingLevelId level in sigil.RingLevels)
                levels.Add(level);
            levels.Sort();

            if (levels.Count > 0)
            {
                List<TagCompound> ringTags = new(levels.Count);
                for (int i = 0; i < levels.Count; i++)
                {
                    SigilRing ring = sigil.Rings[levels[i]];
                    ringTags.Add(SaveRing(ring));
                }
                tag[KeyRings] = ringTags;
            }

            if (sigil.Connections.Count > 0)
            {
                List<TagCompound> connectionTags = new(sigil.Connections.Count);
                for (int i = 0; i < sigil.Connections.Count; i++)
                {
                    SigilConnection edge = sigil.Connections[i];
                    connectionTags.Add(new TagCompound
                    {
                        [KeySourceLevel] = SigilRingLevelRegistry.GetName(edge.Source.Level),
                        [KeySourceSlot] = edge.Source.SlotIndex,
                        [KeyTargetLevel] = SigilRingLevelRegistry.GetName(edge.Target.Level),
                        [KeyTargetSlot] = edge.Target.SlotIndex,
                        // NBT 原生无 bool 载荷类型；以 byte 存储与 tML BoolTagSerializer 线格式一致，且无需初始化 ModLoader 即可往返。
                        [KeyIsLocked] = (byte)(edge.IsLocked ? 1 : 0)
                    });
                }
                tag[KeyConnections] = connectionTags;
            }

            return tag;
        }

        /// <summary>从 <see cref="TagCompound"/> 还原法阵静态构筑。</summary>
        public static Sigil Load(TagCompound tag, SigilRingRegistry ringRegistry, SigilNodeActivator nodeActivator)
        {
            ArgumentNullException.ThrowIfNull(tag);
            ArgumentNullException.ThrowIfNull(ringRegistry);
            ArgumentNullException.ThrowIfNull(nodeActivator);

            Sigil sigil = new();
            if (!tag.TryGet(KeyRings, out List<TagCompound> ringTags))
                return sigil;

            // 阶段 1 与阶段 2：先由工厂创建环，再全槽位统一注入（空槽显式置空，覆盖工厂默认节点）。
            for (int i = 0; i < ringTags.Count; i++)
            {
                TagCompound ringTag = ringTags[i];
                string ringType = ringTag.GetString(KeyRingType);
                if (!ringRegistry.TryGet(ringType, out _) ||
                    !ringTag.TryGet<string>(KeyLevel, out string? levelName) ||
                    !SigilRingLevelRegistry.TryParse(levelName, out SigilRingLevelId savedLevel))
                    continue;

                SigilRing ring = ringRegistry.Create(ringType);
                if (ring.Level != savedLevel || sigil.TryAddRing(ring) != SigilEditResult.Success)
                    continue;

                LoadRingSlots(sigil, ring, ringTag, nodeActivator);
            }

            // 阶段 3：还原全部合法连接，距离由当前静态槽位坐标重新计算。
            if (tag.TryGet(KeyConnections, out List<TagCompound> connectionTags))
            {
                for (int i = 0; i < connectionTags.Count; i++)
                {
                    TagCompound connTag = connectionTags[i];
                    if (!SigilRingLevelRegistry.TryParse(connTag.GetString(KeySourceLevel), out SigilRingLevelId sourceLevel) ||
                        !SigilRingLevelRegistry.TryParse(connTag.GetString(KeyTargetLevel), out SigilRingLevelId targetLevel) ||
                        !connTag.TryGet<int>(KeySourceSlot, out int sourceSlot) ||
                        !connTag.TryGet<int>(KeyTargetSlot, out int targetSlot))
                        continue;

                    SlotAddress source = new(sourceLevel, sourceSlot);
                    SlotAddress target = new(targetLevel, targetSlot);
                    bool isLocked = connTag.GetByte(KeyIsLocked) != 0;
                    sigil.TryConnect(source, target, isLocked);
                }
            }

            return sigil;
        }

        private static TagCompound SaveRing(SigilRing ring)
        {
            List<TagCompound> slotTags = new(ring.Slots.Count);
            for (int i = 0; i < ring.Slots.Count; i++)
            {
                SigilNode? node = ring.GetNode(i);
                TagCompound slotTag = new();
                if (node == null)
                {
                    slotTag[KeyNodeType] = string.Empty;
                }
                else
                {
                    slotTag[KeyNodeType] = SigilNodeActivator.GetTypeKey(node.GetType());
                    TagCompound nodeData = new();
                    node.SaveData(nodeData);
                    if (nodeData.Count > 0)
                        slotTag[KeyNodeData] = nodeData;
                }
                slotTags.Add(slotTag);
            }

            return new TagCompound
            {
                [KeyRingType] = ring.RingType,
                [KeyLevel] = SigilRingLevelRegistry.GetName(ring.Level),
                [KeySlots] = slotTags
            };
        }

        private static void LoadRingSlots(Sigil sigil, SigilRing ring, TagCompound ringTag, SigilNodeActivator nodeActivator)
        {
            if (!ringTag.TryGet(KeySlots, out List<TagCompound> slotTags))
                return;

            // 超出当前环槽数的存档条目截断；若存档槽数少于当前环，剩余槽位保留工厂默认装配。
            int slotCount = Math.Min(slotTags.Count, ring.Slots.Count);
            for (int i = 0; i < slotCount; i++)
            {
                TagCompound slotTag = slotTags[i];
                SlotAddress address = new(ring.Level, i);
                string nodeType = slotTag.GetString(KeyNodeType);
                if (string.IsNullOrWhiteSpace(nodeType))
                {
                    sigil.SetNodeUnchecked(address, null);
                    continue;
                }

                if (nodeActivator.TryCreate(nodeType, out SigilNode? node))
                {
                    if (slotTag.TryGet(KeyNodeData, out TagCompound nodeData))
                        node.LoadData(nodeData);

                    sigil.SetNodeUnchecked(address, node);
                }
                else
                {
                    sigil.SetNodeUnchecked(address, null);
                }
            }
        }
    }
}
