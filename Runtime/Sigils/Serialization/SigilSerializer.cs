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
        private const string KeyRingData = "RingData";
        private const string KeyNodes = "Nodes";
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
                    SigilRingDefinition ring = sigil.Rings[levels[i]];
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
        public static Sigil Load(TagCompound tag, SigilRingRegistry ringRegistry, SigilNodeRegistry nodeRegistry)
        {
            ArgumentNullException.ThrowIfNull(tag);
            ArgumentNullException.ThrowIfNull(ringRegistry);
            ArgumentNullException.ThrowIfNull(nodeRegistry);

            Sigil sigil = new();
            if (!tag.TryGet(KeyRings, out List<TagCompound> ringTags))
                return sigil;

            for (int i = 0; i < ringTags.Count; i++)
            {
                TagCompound ringTag = ringTags[i];
                if (!ringTag.TryGet<string>(KeyLevel, out string? levelName) || !SigilRingLevelRegistry.TryParse(levelName, out SigilRingLevelId savedLevel))
                    continue;

                if (!ringRegistry.TryCreateEmpty(ringTag.GetString(KeyRingType), out SigilRingDefinition? ring) || ring.Level != savedLevel)
                    continue;

                if (ringTag.TryGet(KeyRingData, out TagCompound ringData))
                    ring.LoadData(ringData);
                if (sigil.TryAddRing(ring) == SigilEditResult.Success)
                    LoadRingSlots(sigil, ring, ringTag, nodeRegistry);
            }

            // 全部槽位恢复后再连接，距离由当前槽位坐标重新计算。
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

        private static TagCompound SaveRing(SigilRingDefinition ring)
        {
            TagCompound ringTag = new()
            {
                [KeyRingType] = ring.TypeName,
                [KeyLevel] = SigilRingLevelRegistry.GetName(ring.Level)
            };
            TagCompound ringData = new();
            ring.SaveData(ringData);
            if (ringData.Count > 0)
                ringTag[KeyRingData] = ringData;

            List<TagCompound> slotTags = new(ring.Slots.Count);
            for (int i = 0; i < ring.Slots.Count; i++)
            {
                TagCompound slotTag = new();
                if (ring.GetNode(i) is SigilNodeDefinition node)
                {
                    slotTag[KeyNodeType] = node.TypeName;
                    TagCompound nodeData = new();
                    node.SaveData(nodeData);
                    if (nodeData.Count > 0)
                        slotTag[KeyNodeData] = nodeData;
                }
                slotTags.Add(slotTag);
            }

            ringTag[KeyNodes] = slotTags;
            return ringTag;
        }

        private static void LoadRingSlots(Sigil sigil, SigilRingDefinition ring, TagCompound ringTag, SigilNodeRegistry nodeRegistry)
        {
            if (!ringTag.TryGet(KeyNodes, out List<TagCompound> slotTags))
                return;

            // 未保存或无法识别的节点保持空槽，不装配默认节点。
            int slotCount = Math.Min(slotTags.Count, ring.Slots.Count);
            for (int i = 0; i < slotCount; i++)
            {
                TagCompound slotTag = slotTags[i];
                if (!slotTag.TryGet<string>(KeyNodeType, out string? nodeType) || !nodeRegistry.TryCreate(nodeType, out SigilNodeDefinition? node))
                    continue;

                if (slotTag.TryGet(KeyNodeData, out TagCompound nodeData))
                    node.LoadData(nodeData);
                sigil.SetNodeUnchecked(new SlotAddress(ring.Level, i), node);
            }
        }
    }
}
