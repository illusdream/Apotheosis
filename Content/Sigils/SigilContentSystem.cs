#nullable enable

using Apotheosis.Content.Sigils.Effects;
using Apotheosis.Runtime.Projectiles.Modifiers;
using Terraria.ModLoader;

namespace Apotheosis.Content.Sigils
{
    /// <summary>注册法阵内容层提供的弹幕修饰通道。</summary>
    public sealed class SigilContentSystem : ModSystem
    {
        public override void PostSetupContent()
        {
            ProjectileModifierRegistry.Register(new PhaseWarpProjectileModifierKind());
        }
    }
}
