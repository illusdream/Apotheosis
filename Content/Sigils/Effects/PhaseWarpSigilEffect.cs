#nullable enable

using System;
using Apotheosis.Content.Sigils.Capabilities.ProjectileModifier;
using Apotheosis.Runtime.Projectiles.Modifiers;
using Apotheosis.Runtime.Sigils.Simulation;

namespace Apotheosis.Content.Sigils.Effects
{
    /// <summary>附着在能量包上的无状态相位折跃效果，命中弹幕修饰目标时递增并刷新折跃层数。</summary>
    public sealed class PhaseWarpSigilEffect : IProjectileModifierSigilEffect
    {
        private readonly int _maxCharges;
        private readonly int _durationTicks;

        /// <summary>按最大层数上限与持续帧数创建相位折跃效果。</summary>
        public PhaseWarpSigilEffect(int maxCharges, int durationTicks)
        {
            _maxCharges = Math.Max(0, maxCharges);
            _durationTicks = Math.Max(0, durationTicks);
        }

        /// <summary>创建配置相同的独立效果副本。</summary>
        public ISigilEffect Clone() => new PhaseWarpSigilEffect(_maxCharges, _durationTicks);

        /// <summary>读取当前折跃层数并按上限递增后刷新目标修饰。</summary>
        public void ApplyModifier(ref ProjectileModifierTarget target, in FeatureSet features, float energy)
        {
            if (_maxCharges <= 0 || _durationTicks <= 0)
                return;

            int current = target.TryGet(out ProjectileModifierSlot<PhaseWarpModifierData> slot) ? slot.RemainingShots : 0;
            int next = Math.Min(_maxCharges, current + 1);
            target.SetOrRefresh(new PhaseWarpModifierData(), _durationTicks, next);
        }
    }
}
