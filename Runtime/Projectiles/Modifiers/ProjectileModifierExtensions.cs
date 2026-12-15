#nullable enable

using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Terraria;

namespace Apotheosis.Runtime.Projectiles.Modifiers
{
    /// <summary>提供玩家与物品的弹幕修饰入口。</summary>
    public static class ProjectileModifierExtensions
    {
        /// <summary>为玩家追加一条匿名弹幕修饰。</summary>
        public static void AddProjectileModifier<TData>(this Player player, in TData data, int durationTicks, int shots = -1) where TData : struct
        {
            if (player is { active: true } && durationTicks != 0 && shots != 0)
                player.GetModPlayer<ProjectileModifierModPlayer>().GetOrCreateContainer().Add(in data, durationTicks, shots);
        }

        /// <summary>按句柄设置或刷新玩家的弹幕修饰。</summary>
        public static void SetOrRefreshProjectileModifier<TData>(this Player player, ref ProjectileModifierHandle handle, in TData data, int durationTicks, int shots = -1) where TData : struct
        {
            if (durationTicks == 0 || shots == 0)
            {
                player.RemoveProjectileModifier(ref handle);
                return;
            }

            if (player is not { active: true })
            {
                handle = ProjectileModifierHandle.Invalid;
                return;
            }

            player.GetModPlayer<ProjectileModifierModPlayer>().GetOrCreateContainer().SetOrRefresh(ref handle, in data, durationTicks, shots);
        }

        /// <summary>按句柄读取玩家的活跃弹幕修饰槽位副本。</summary>
        public static bool TryGetProjectileModifier<TData>(this Player player, ProjectileModifierHandle handle, out ProjectileModifierSlot<TData> slot) where TData : struct
        {
            if (player.TryGetProjectileModifierContainer(out ProjectileModifierContainer? container))
                return container.TryGet(handle, Main.GameUpdateCount, out slot);

            slot = default;
            return false;
        }

        /// <summary>移除玩家的指定弹幕修饰并重置句柄。</summary>
        public static bool RemoveProjectileModifier(this Player player, ref ProjectileModifierHandle handle)
        {
            if (player.TryGetProjectileModifierContainer(out ProjectileModifierContainer? container))
                return container.Remove(ref handle);

            handle = ProjectileModifierHandle.Invalid;
            return false;
        }

        /// <summary>尝试获取玩家已创建的弹幕修饰容器。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryGetProjectileModifierContainer(this Player player, [NotNullWhen(true)] out ProjectileModifierContainer? container)
        {
            container = player is { active: true } ? player.GetModPlayer<ProjectileModifierModPlayer>().Container : null;
            return container is not null;
        }

        /// <summary>玩家是否有活跃的弹幕修饰。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool HasActiveProjectileModifiers(this Player player) => player.TryGetProjectileModifierContainer(out ProjectileModifierContainer? container) && container.HasActive;

        /// <summary>为物品追加一条匿名弹幕修饰。</summary>
        public static void AddProjectileModifier<TData>(this Item item, in TData data, int durationTicks, int shots = -1) where TData : struct
        {
            if (item is { IsAir: false } && durationTicks != 0 && shots != 0 && item.TryGetGlobalItem(out ProjectileModifierGlobalItem global))
                global.GetOrCreateContainer().Add(in data, durationTicks, shots);
        }

        /// <summary>按句柄设置或刷新物品的弹幕修饰。</summary>
        public static void SetOrRefreshProjectileModifier<TData>(this Item item, ref ProjectileModifierHandle handle, in TData data, int durationTicks, int shots = -1) where TData : struct
        {
            if (durationTicks == 0 || shots == 0)
            {
                item.RemoveProjectileModifier(ref handle);
                return;
            }

            if (item is not { IsAir: false } || !item.TryGetGlobalItem(out ProjectileModifierGlobalItem global))
            {
                handle = ProjectileModifierHandle.Invalid;
                return;
            }

            global.GetOrCreateContainer().SetOrRefresh(ref handle, in data, durationTicks, shots);
        }

        /// <summary>按句柄读取物品的活跃弹幕修饰槽位副本。</summary>
        public static bool TryGetProjectileModifier<TData>(this Item item, ProjectileModifierHandle handle, out ProjectileModifierSlot<TData> slot) where TData : struct
        {
            if (item.TryGetProjectileModifierContainer(out ProjectileModifierContainer? container))
                return container.TryGet(handle, Main.GameUpdateCount, out slot);

            slot = default;
            return false;
        }

        /// <summary>移除物品的指定弹幕修饰并重置句柄。</summary>
        public static bool RemoveProjectileModifier(this Item item, ref ProjectileModifierHandle handle)
        {
            if (item.TryGetProjectileModifierContainer(out ProjectileModifierContainer? container))
                return container.Remove(ref handle);

            handle = ProjectileModifierHandle.Invalid;
            return false;
        }

        /// <summary>尝试获取物品已创建的弹幕修饰容器。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryGetProjectileModifierContainer(this Item item, [NotNullWhen(true)] out ProjectileModifierContainer? container)
        {
            container = item is { IsAir: false } && item.TryGetGlobalItem(out ProjectileModifierGlobalItem global) ? global.Container : null;
            return container is not null;
        }

        /// <summary>物品是否有活跃的弹幕修饰。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool HasActiveProjectileModifiers(this Item item) => item.TryGetProjectileModifierContainer(out ProjectileModifierContainer? container) && container.HasActive;
    }
}
