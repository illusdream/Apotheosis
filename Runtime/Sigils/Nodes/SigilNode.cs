#nullable enable

using Apotheosis.Runtime.Sigils.Topology;
using Terraria.ModLoader.IO;

namespace Apotheosis.Runtime.Sigils.Nodes
{
    /// <summary>描述节点在法阵中的职责。</summary>
    public enum NodeSemantic
    {
        Trigger,
        Flow,
        Function,
        Target
    }

    /// <summary>定义法阵节点的端口、挂载规则和持久化行为。</summary>
    public abstract class SigilNode
    {
        /// <summary>节点类型标识。</summary>
        public virtual string NodeType => GetType().Name;

        /// <summary>节点在法阵中的职责。</summary>
        public abstract NodeSemantic Semantic { get; }

        /// <summary>节点的输入与输出连接上限。</summary>
        public virtual PortRule PortRule => Semantic switch
        {
            NodeSemantic.Trigger => new PortRule(0, -1),
            NodeSemantic.Target => new PortRule(-1, 0),
            _ => PortRule.Unlimited
        };

        /// <summary>能否接收连接。</summary>
        public bool HasInput => PortRule.MaxInputs != 0;

        /// <summary>能否引出连接。</summary>
        public bool HasOutput => PortRule.MaxOutputs != 0;

        internal bool IsAttached { get; set; }

        /// <summary>校验节点能否放入目标槽位。</summary>
        public virtual SigilEditResult CanAttachTo(Sigil sigil, SlotAddress address) => SigilEditResult.Success;

        /// <summary>写入节点数据。</summary>
        public virtual void SaveData(TagCompound tag)
        {
        }

        /// <summary>读取节点数据。</summary>
        public virtual void LoadData(TagCompound tag)
        {
        }
    }
}
