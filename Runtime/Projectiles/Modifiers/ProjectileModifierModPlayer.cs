#nullable enable

using System.Runtime.CompilerServices;
using Terraria;
using Terraria.ModLoader;

namespace Apotheosis.Runtime.Projectiles.Modifiers
{
    /// <summary>托管玩家的临时弹幕修饰。</summary>
    public sealed class ProjectileModifierModPlayer : ModPlayer
    {
        private ProjectileModifierContainer? _container;

        /// <summary>玩家已创建的修饰容器。</summary>
        public ProjectileModifierContainer? Container => _container;

        /// <summary>获取或创建玩家的修饰容器。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ProjectileModifierContainer GetOrCreateContainer() => _container ??= new ProjectileModifierContainer();

        public override void PreUpdate()
        {
            // 在 ItemCheck 开火前清理上一帧已耗尽的批次。
            if (_container is { HasActive: true })
                _container.Tick(Main.GameUpdateCount);
        }

        public override void OnRespawn() => _container?.Clear();

        public override void OnEnterWorld() => _container?.Clear();
    }
}
