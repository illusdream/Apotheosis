#nullable enable

using System.Runtime.CompilerServices;
using Terraria;
using Terraria.ModLoader;

namespace Apotheosis.Runtime.Projectiles.Modifiers
{
    /// <summary>托管单个物品实例的临时弹幕修饰。</summary>
    public sealed class ProjectileModifierGlobalItem : GlobalItem
    {
        private ProjectileModifierContainer? _container;

        public override bool InstancePerEntity => true;

        /// <summary>物品已创建的修饰容器。</summary>
        public ProjectileModifierContainer? Container => _container;

        /// <summary>获取或创建物品的修饰容器。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ProjectileModifierContainer GetOrCreateContainer() => _container ??= new ProjectileModifierContainer();

        public override void UpdateInventory(Item item, Player player)
        {
            if (_container is { HasActive: true })
                _container.Tick(Main.GameUpdateCount);
        }

        public override void UpdateAccessory(Item item, Player player, bool hideVisual)
        {
            if (_container is { HasActive: true })
                _container.Tick(Main.GameUpdateCount);
        }

        public override bool CanStack(Item destination, Item source) => !destination.HasActiveProjectileModifiers() && !source.HasActiveProjectileModifiers();

        public override GlobalItem Clone(Item? from, Item to)
        {
            var clone = (ProjectileModifierGlobalItem)base.Clone(from, to);
            // 浅拷贝不能把原物品的临时修饰带入预览或拆堆副本。
            clone._container = null;
            return clone;
        }
    }
}
