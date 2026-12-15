#nullable enable

using System;
using Apotheosis.Content.Sigils.Nodes;
using Apotheosis.Runtime.Sigils.Simulation;
using Terraria;

namespace Apotheosis.Content.Sigils.Effects
{
    /// <summary>附着在能量包上的相位折跃效果，命中目标武器时刷新权威修饰层数。</summary>
    public sealed class PhaseWarpSigilEffect : ISigilEffect
    {
        private readonly PhaseWarpNodeRuntime _owner;

        /// <summary>创建绑定指定相位折跃节点运行态的效果实例。</summary>
        public PhaseWarpSigilEffect(PhaseWarpNodeRuntime owner)
        {
            ArgumentNullException.ThrowIfNull(owner);
            _owner = owner;
        }

        /// <summary>返回共享同一节点运行态的效果副本。</summary>
        public ISigilEffect Clone() => new PhaseWarpSigilEffect(_owner);

        /// <summary>在目标物品有效时委托节点刷新权威相位折跃修饰。</summary>
        public void Apply(in SigilEffectContext context)
        {
            if (context.TargetItem is { IsAir: false } item)
                _owner.ApplyToWeapon(item);
        }
    }
}
