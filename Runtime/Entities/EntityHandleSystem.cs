#nullable enable

using System.Runtime.CompilerServices;
using Terraria;
using Terraria.DataStructures;
using Terraria.ModLoader;

namespace Apotheosis.Runtime.Entities
{
    /// <summary>原版实体强类型句柄与墓碑生命周期托管系统。</summary>
    public sealed class EntityHandleSystem : ModSystem
    {
        // Projectile 原地复用实例，使用 Projectile.key (uint) 区分同槽换新；NPC 每次生成新建实例并递增 generation
        internal static readonly EntityTable<Projectile, ProjectileSnapshot> Projectiles = new(
            Main.maxProjectiles,
            static () => Main.projectile,
            static p => p.whoAmI,
            static p => p.active,
            static p => (uint)p.key,
            ProjectileSnapshot.From);

        internal static readonly EntityTable<NPC, NpcSnapshot> Npcs = new(
            Main.maxNPCs,
            static () => Main.npc,
            static n => n.whoAmI,
            static n => n.active,
            static n => n.generation,
            NpcSnapshot.From);

        internal static readonly PlayerHandleTable Players = new(static () => Main.player);

        /// <summary>由帧总控调用，执行所有原版实体表的帧尾快照刷新与墓碑回收。</summary>
        internal static void StepFrameEnd()
        {
            Projectiles.StepFrameEnd();
            Npcs.StepFrameEnd();
            Players.StepFrameEnd();
        }

        public override void OnWorldUnload()
        {
            ClearAll();
        }

        public override void Unload()
        {
            ClearAll();
        }

        internal static void ClearAll()
        {
            Projectiles.Clear();
            Npcs.Clear();
            Players.Clear();
        }
    }

    /// <summary>监听弹幕生成顶替与消亡以维护墓碑快照。</summary>
    internal sealed class EntityHandleGlobalProjectile : GlobalProjectile
    {
        public override void OnSpawn(Projectile projectile, IEntitySource source)
        {
            EntityHandleSystem.Projectiles.OnEntitySpawn(projectile);
        }

        public override void OnKill(Projectile projectile, int timeLeft)
        {
            EntityHandleSystem.Projectiles.OnEntityKill(projectile);
        }
    }

    /// <summary>监听 NPC 生成顶替与消亡以维护墓碑快照。</summary>
    internal sealed class EntityHandleGlobalNPC : GlobalNPC
    {
        public override void OnSpawn(NPC npc, IEntitySource source)
        {
            EntityHandleSystem.Npcs.OnEntitySpawn(npc);
        }

        public override void OnKill(NPC npc)
        {
            EntityHandleSystem.Npcs.OnEntityKill(npc);
        }
    }

    /// <summary>监听玩家离线以立即失效本机玩家句柄。</summary>
    internal sealed class EntityHandleModPlayer : ModPlayer
    {
        public override void PlayerDisconnect()
        {
            EntityHandleSystem.Players.OnDisconnect(Player.whoAmI);
        }
    }

    /// <summary>原版实体强类型句柄便捷获取扩展。</summary>
    public static class EntityHandleExtensions
    {
        /// <summary>获取或按需懒分配弹幕强类型句柄。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ProjectileHandle GetHandle(this Projectile? projectile)
        {
            return EntityHandleSystem.Projectiles.TryGetOrAllocate(projectile, out ushort slot, out ushort gen)
                ? new ProjectileHandle(slot, gen)
                : ProjectileHandle.Invalid;
        }

        /// <summary>零分配查询弹幕是否已分配存活句柄。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryGetExistingHandle(this Projectile? projectile, out ProjectileHandle handle)
        {
            bool found = EntityHandleSystem.Projectiles.TryGetExisting(projectile, out ushort slot, out ushort gen);
            handle = found
                ? new ProjectileHandle(slot, gen)
                : ProjectileHandle.Invalid;
            return found;
        }

        /// <summary>获取或按需懒分配 NPC 强类型句柄。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static NpcHandle GetHandle(this NPC? npc)
        {
            return EntityHandleSystem.Npcs.TryGetOrAllocate(npc, out ushort slot, out ushort gen)
                ? new NpcHandle(slot, gen)
                : NpcHandle.Invalid;
        }

        /// <summary>零分配查询 NPC 是否已分配存活句柄。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryGetExistingHandle(this NPC? npc, out NpcHandle handle)
        {
            bool found = EntityHandleSystem.Npcs.TryGetExisting(npc, out ushort slot, out ushort gen);
            handle = found
                ? new NpcHandle(slot, gen)
                : NpcHandle.Invalid;
            return found;
        }

        /// <summary>获取或按需激活玩家本机代际句柄。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static PlayerHandle GetHandle(this Player? player)
        {
            return EntityHandleSystem.Players.GetOrCreate(player);
        }

        /// <summary>零分配查询玩家是否已激活本机代际句柄。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryGetExistingHandle(this Player? player, out PlayerHandle handle)
        {
            return EntityHandleSystem.Players.TryGetExisting(player, out handle);
        }
    }
}
