#nullable enable

using Apotheosis.Runtime.Sigils.Nodes;
using Apotheosis.Runtime.Sigils.Simulation;
using Terraria;

namespace Apotheosis.Content.Sigils.Nodes
{
    /// <summary>将抵达能量包所携带的效果施加于宿主武器的目标节点定义。</summary>
    public sealed class WeaponEnhanceNodeDefinition : SigilNodeDefinition
    {
        public override NodeSemantic Semantic => NodeSemantic.Target;

        public override SigilNodeRuntime CreateRuntime() => new WeaponEnhanceNodeRuntime();
    }

    /// <summary>武器强化目标节点的运行态，无状态遍历能量包效果并派发至宿主物品。</summary>
    public sealed class WeaponEnhanceNodeRuntime : SigilNodeRuntime
    {
        public override bool OnInputEnergy(in SigilInputContext context, EnergyPacket packet)
        {
            if (context.Host.Item is not { IsAir: false } item)
                return false;

            SigilEffectContext effectContext = new(in context.Host, item, in packet.Features, packet.Energy);
            for (int i = 0; i < packet.Effects.Count; i++)
                packet.Effects[i].Apply(in effectContext);

            return false;
        }
    }
}
