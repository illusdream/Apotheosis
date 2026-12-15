#nullable enable

using Apotheosis.Runtime.Sigils.Simulation;
using Apotheosis.Runtime.Sigils.Topology;
using Terraria.ModLoader.IO;

namespace Apotheosis.Runtime.Sigils.Nodes
{
    /// <summary>描述节点在法阵中的职责。</summary>
    public enum NodeSemantic
    {
        /// <summary>触发节点。</summary>
        Trigger,
        /// <summary>流转节点。</summary>
        Flow,
        /// <summary>功能节点。</summary>
        Function,
        /// <summary>目标节点。</summary>
        Target
    }

    /// <summary>定义法阵节点的端口、挂载规则和持久化行为。</summary>
    public abstract class SigilNode
    {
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

        /// <summary>节点进入活跃状态时绑定运行期资源。</summary>
        public virtual void OnActivate(in SigilNodeLifecycleContext context)
        {
        }

        /// <summary>节点离开活跃状态时释放运行期资源。</summary>
        public virtual void OnDeactivate(in SigilNodeLifecycleContext context)
        {
        }

        /// <summary>接收抵达的能量包，返回是否交给下一帧处理。</summary>
        public virtual bool OnInputEnergy(in SigilInputContext context, EnergyPacket packet) => true;

        /// <summary>处理本帧输入并更新节点。</summary>
        public virtual void OnTick(in SigilTickContext context)
        {
        }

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
