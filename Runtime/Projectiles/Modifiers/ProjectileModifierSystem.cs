#nullable enable

using Terraria.ModLoader;

namespace Apotheosis.Runtime.Projectiles.Modifiers
{
    /// <summary>管理弹幕修饰规则与内置通道的注册和清理。</summary>
    public sealed class ProjectileModifierSystem : ModSystem
    {
        public override void PostSetupContent()
        {
            ProjectileModifierRules.RegisterVanillaDefaults();
            ProjectileModifierRegistry.Register(new ProjectileStatsModifierKind());
            ProjectileModifierRegistry.Register(new ProjectileBallisticsModifierKind());
            ProjectileModifierRegistry.Register(new ProjectileSplitModifierKind());
        }

        public override void Unload()
        {
            ProjectileModifierRegistry.Clear();
            ProjectileModifierRules.Clear();
        }
    }
}
