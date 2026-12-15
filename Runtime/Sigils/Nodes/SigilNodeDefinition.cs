#nullable enable

using Apotheosis.Runtime.Sigils.Topology;
using Terraria.ModLoader.IO;

namespace Apotheosis.Runtime.Sigils.Nodes
{
    /// <summary>定义法阵节点的配置、端口和挂载规则。</summary>
    public abstract class SigilNodeDefinition
    {
        /// <summary>节点定义的完整类型名。</summary>
        public string TypeName => GetType().FullName ?? GetType().Name;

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

        /// <summary>节点是否已挂载到槽位。</summary>
        public bool IsAttached { get; internal set; }

        /// <summary>校验节点能否放入目标槽位。</summary>
        public virtual SigilEditResult CanAttachTo(Sigil sigil, SlotAddress address) => SigilEditResult.Success;

        /// <summary>写入节点配置。</summary>
        public virtual void SaveData(TagCompound tag)
        {
        }

        /// <summary>读取节点配置。</summary>
        public virtual void LoadData(TagCompound tag)
        {
        }

        /// <summary>复制节点配置并解除副本的挂载状态。</summary>
        public virtual SigilNodeDefinition Clone()
        {
            SigilNodeDefinition clone = (SigilNodeDefinition)MemberwiseClone();
            clone.IsAttached = false;
            return clone;
        }

        /// <summary>创建节点运行态。</summary>
        public abstract SigilNodeRuntime CreateRuntime();
    }
}
