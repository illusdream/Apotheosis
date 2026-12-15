#nullable enable

using System;
using Apotheosis.Runtime.Projectiles.Modifiers;
using Apotheosis.Runtime.Sigils.Simulation;

namespace Apotheosis.Content.Sigils.Capabilities.ProjectileModifier
{
    /// <summary>托管弹幕修饰容器与按 KindId 索引句柄槽的轻量静态组合助手。</summary>
    public struct ProjectileModifierEffectHost
    {
        private ProjectileModifierContainer? _boundContainer;
        private ProjectileModifierHandle[]? _handles;

        /// <summary>将能量包中的弹幕修饰效果写入指定修饰容器。</summary>
        public void ApplyPacket(ProjectileModifierContainer container, EnergyPacket packet, ulong currentTick)
        {
            ArgumentNullException.ThrowIfNull(container);
            ArgumentNullException.ThrowIfNull(packet);

            if (_boundContainer is not null && !ReferenceEquals(_boundContainer, container))
                Release();

            _boundContainer = container;
            ProjectileModifierTarget target = new(container, ref _handles, currentTick);
            for (int i = 0; i < packet.Effects.Count; i++)
            {
                if (packet.Effects[i] is IProjectileModifierSigilEffect modifierEffect)
                    modifierEffect.ApplyModifier(ref target, in packet.Features, packet.Energy);
            }
        }

        /// <summary>释放当前宿主已绑定的所有有效弹幕修饰句柄。</summary>
        public void Release()
        {
            if (_boundContainer is not null && _handles is not null)
            {
                for (int i = 0; i < _handles.Length; i++)
                {
                    if (_handles[i].IsValid)
                        _boundContainer.Remove(ref _handles[i]);
                }
            }

            _boundContainer = null;
        }
    }
}
