#nullable enable

using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Actors;
using Apotheosis.Runtime.Entities;
using Apotheosis.Runtime.Foundation;
using Apotheosis.Runtime.Foundation.Collections;
using Terraria;

namespace Apotheosis.Runtime.Events
{
    /// <summary>提供全局分发器和按实体句柄查找事件分发器的入口。</summary>
    /// <remarks>
    /// 实体分发器空置或实体消亡后会被池化回收，严禁跨帧缓存 TryGet 或 TryGetOrCreate 返回的分发器引用。
    /// 跨帧只应持有实体句柄和 EventSubscription，Global 是唯一常驻的分发器。
    /// </remarks>
    public static class EventSystem
    {
        private static readonly BoundedObjectPool<EventDispatcher> DispatcherPool = new(16, 512, static () => new EventDispatcher());
        private static readonly SlotEventTable ProjectileSlots = new(64, 65536, static (slot, gen) => EntityHandleSystem.Projectiles.GetState(slot, gen), DispatcherPool);
        private static readonly SlotEventTable NpcSlots = new(64, 65536, static (slot, gen) => EntityHandleSystem.Npcs.GetState(slot, gen), DispatcherPool);
        private static readonly SlotEventTable PlayerSlots = new(Main.maxPlayers + 1, Main.maxPlayers + 1, GetPlayerState, DispatcherPool);
        private static readonly ActorEventTable Actors = new(static handle => ActorSystem.IsAlive(handle), DispatcherPool);

        /// <summary>获取唯一常驻且不参与池化的全局事件分发器。</summary>
        public static EventDispatcher Global
        {
            get;
        } = new EventDispatcher();

        /// <summary>查找存活弹幕或其墓碑的分发器，引用仅限当前帧使用。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryGet(ProjectileHandle handle, [NotNullWhen(true)] out EventDispatcher? dispatcher)
        {
            dispatcher = null;
            return handle.HasValue && ProjectileSlots.TryGet(handle.Slot, handle.Generation, out dispatcher);
        }

        /// <summary>查找或创建存活弹幕的分发器，引用仅限当前帧使用。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryGetOrCreate(ProjectileHandle handle, [NotNullWhen(true)] out EventDispatcher? dispatcher)
        {
            dispatcher = null;
            return handle.HasValue && ProjectileSlots.TryGetOrCreate(handle.Slot, handle.Generation, out dispatcher);
        }

        /// <summary>查找存活 NPC 或其墓碑的分发器，引用仅限当前帧使用。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryGet(NpcHandle handle, [NotNullWhen(true)] out EventDispatcher? dispatcher)
        {
            dispatcher = null;
            return handle.HasValue && NpcSlots.TryGet(handle.Slot, handle.Generation, out dispatcher);
        }

        /// <summary>查找或创建存活 NPC 的分发器，引用仅限当前帧使用。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryGetOrCreate(NpcHandle handle, [NotNullWhen(true)] out EventDispatcher? dispatcher)
        {
            dispatcher = null;
            return handle.HasValue && NpcSlots.TryGetOrCreate(handle.Slot, handle.Generation, out dispatcher);
        }

        /// <summary>查找在场玩家的分发器，引用仅限当前帧使用。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryGet(PlayerHandle handle, [NotNullWhen(true)] out EventDispatcher? dispatcher)
        {
            dispatcher = null;
            return handle.HasValue && PlayerSlots.TryGet(handle.Index, handle.Generation, out dispatcher);
        }

        /// <summary>查找或创建在场玩家的分发器，引用仅限当前帧使用。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryGetOrCreate(PlayerHandle handle, [NotNullWhen(true)] out EventDispatcher? dispatcher)
        {
            dispatcher = null;
            return handle.HasValue && PlayerSlots.TryGetOrCreate(handle.Index, handle.Generation, out dispatcher);
        }

        /// <summary>查找存活 Actor 的分发器，引用仅限当前帧使用。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryGet(ActorHandle handle, [NotNullWhen(true)] out EventDispatcher? dispatcher)
        {
            dispatcher = null;
            return handle.HasValue && Actors.TryGet(handle, out dispatcher);
        }

        /// <summary>查找或创建存活 Actor 的分发器，引用仅限当前帧使用。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryGetOrCreate(ActorHandle handle, [NotNullWhen(true)] out EventDispatcher? dispatcher)
        {
            dispatcher = null;
            return handle.HasValue && Actors.TryGetOrCreate(handle, out dispatcher);
        }

        /// <summary>翻转全局与实体事件缓冲并回收失效或空置的分发器。</summary>
        internal static void FlipBuffers()
        {
            Global.Flip();
            ProjectileSlots.FlipBuffers();
            NpcSlots.FlipBuffers();
            PlayerSlots.FlipBuffers();
            Actors.FlipBuffers();
        }

        /// <summary>清空当前世界的事件和订阅，保留分发器池。</summary>
        internal static void ClearWorld()
        {
            Global.Reset();
            ProjectileSlots.Clear();
            NpcSlots.Clear();
            PlayerSlots.Clear();
            Actors.Clear();
        }

        /// <summary>清空世界事件和分发器池。</summary>
        internal static void Unload()
        {
            ClearWorld();
            DispatcherPool.Clear();
        }

        private static EntityHandleState GetPlayerState(ushort slot, ushort generation)
        {
            if (slot > Main.maxPlayers || generation == RuntimeConstants.IndexNone)
            {
                return EntityHandleState.Invalid;
            }

            PlayerHandle handle = new((byte)slot, generation);
            return EntityHandleSystem.Players.TryGet(handle, out _) ? EntityHandleState.Alive : EntityHandleState.Invalid;
        }
    }
}
