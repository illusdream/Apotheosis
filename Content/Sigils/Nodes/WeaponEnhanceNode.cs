#nullable enable

using Apotheosis.Content.Sigils.Capabilities.ProjectileModifier;
using Apotheosis.Runtime.Projectiles.Modifiers;
using Apotheosis.Runtime.Sigils.Nodes;
using Apotheosis.Runtime.Sigils.Simulation;
using Terraria;

namespace Apotheosis.Content.Sigils.Nodes
{
    /// <summary>将抵达能量包所携带的弹幕修饰效果施加于宿主武器的目标节点定义。</summary>
    public sealed class WeaponEnhanceNodeDefinition : SigilNodeDefinition
    {
        public override NodeSemantic Semantic => NodeSemantic.Target;

        public override SigilNodeRuntime CreateRuntime() => new WeaponEnhanceNodeRuntime();
    }

    /// <summary>武器强化目标节点的运行态，按通道 KindId 托管宿主物品的弹幕修饰句柄。</summary>
    public sealed class WeaponEnhanceNodeRuntime : SigilNodeRuntime
    {
        private ProjectileModifierEffectHost _modifierHost;

        public override bool OnInputEnergy(in SigilInputContext context, EnergyPacket packet)
        {
            if (context.Host.Item is not { IsAir: false } item || !item.TryGetGlobalItem(out ProjectileModifierGlobalItem global))
                return false;

            _modifierHost.ApplyPacket(global.GetOrCreateContainer(), packet, Main.GameUpdateCount);
            return false;
        }

        public override void OnDeactivate(in SigilNodeLifecycleContext context)
        {
            _modifierHost.Release();
        }
    }
}
