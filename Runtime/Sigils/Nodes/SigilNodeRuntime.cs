#nullable enable

using Apotheosis.Runtime.Sigils.Simulation;

namespace Apotheosis.Runtime.Sigils.Nodes
{
    /// <summary>管理法阵节点的运行状态与生命周期。</summary>
    public abstract class SigilNodeRuntime
    {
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
    }
}
