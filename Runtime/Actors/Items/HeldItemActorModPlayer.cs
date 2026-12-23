#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Terraria;
using Terraria.GameInput;
using Terraria.ModLoader;

namespace Apotheosis.Runtime.Actors.Items
{
    /// <summary>托管玩家当前手持 <see cref="IActorItem"/> 对应 <see cref="HeldItemActor"/> 的生命周期与延迟回收。</summary>
    public sealed class HeldItemActorModPlayer : ModPlayer
    {
        /// <summary>默认切离手持后的延迟销毁宽限帧数（2 秒 @ 60 TPS）。</summary>
        public const int DefaultGraceTicks = 120;

        private struct HeldEntry
        {
            public Item Item;
            public IActorItem ActorItem;
            public ActorHandle Handle;
            public int MissedTicks;
        }

        private static int _graceTicks = DefaultGraceTicks;

        private List<HeldEntry> _entries = new(4);
        private ActorHandle _activeHandle = ActorHandle.Invalid;
        private ActorHandle _postItemCheckHandle = ActorHandle.Invalid;
        private bool _isSyncing;

        /// <summary>物品切离手持后的延迟销毁宽限帧数（负值钳制为 0；0 表示宽限结束后立即销毁）。</summary>
        public static int GraceTicks
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _graceTicks;
            set => _graceTicks = value < 0 ? 0 : value;
        }

        /// <summary>当前处于活跃手持状态的 Actor 句柄。</summary>
        public ActorHandle ActiveActorHandle => _activeHandle;

        internal bool HasEntries => _entries.Count > 0 || _activeHandle.HasValue;

        /// <summary>尝试解析玩家当前有效手持的 <see cref="IActorItem"/> 实例。</summary>
        public bool TryGetActiveHeldItem([NotNullWhen(true)] out Item? held, [NotNullWhen(true)] out IActorItem? actorItem)
        {
            if (Main.gameMenu || !Player.active || Player.dead || Player.ghost)
            {
                held = null;
                actorItem = null;
                return false;
            }

            // 鼠标抓起物品期间休眠当前手持 Actor，避免切格拖拽时误维持激活态。
            if (Player.whoAmI == Main.myPlayer && !Main.mouseItem.IsAir)
            {
                held = null;
                actorItem = null;
                return false;
            }

            int selected = Player.selectedItem;
            if (selected < 0 || selected >= 50)
            {
                held = null;
                actorItem = null;
                return false;
            }

            Item item = Player.inventory[selected];
            if (item is null || item.IsAir || item.ModItem is not IActorItem ai)
            {
                held = null;
                actorItem = null;
                return false;
            }

            held = item;
            actorItem = ai;
            return true;
        }

        /// <summary>幂等同步当前手持物品对应的活跃 <see cref="HeldItemActor"/>。</summary>
        public void EnsureCurrentHeldActor()
        {
            if (_isSyncing)
                return;

            _isSyncing = true;
            try
            {
                if (TryGetActiveHeldItem(out Item? held, out IActorItem? actorItem))
                {
                    for (int i = 0; i < _entries.Count; i++)
                    {
                        HeldEntry entry = _entries[i];
                        if (!ReferenceEquals(entry.Item, held))
                            continue;

                        if (ReferenceEquals(entry.ActorItem, actorItem) && ActorSystem.IsAlive(entry.Handle))
                        {
                            entry.MissedTicks = 0;
                            _entries[i] = entry;
                            SwitchActiveHandle(entry.Handle);
                            return;
                        }

                        // 异常失活或同 Item 原地换壳（ChangeItemType/SetDefaults）时立即淘汰旧条目并重建。
                        RemoveEntryAtSwap(i);
                        if (_activeHandle == entry.Handle)
                            _activeHandle = ActorHandle.Invalid;
                        if (_postItemCheckHandle == entry.Handle)
                            _postItemCheckHandle = ActorHandle.Invalid;
                        if (entry.Handle.HasValue)
                            ActorSystem.DestroyActor(entry.Handle, force: true);
                        break;
                    }

                    DeactivateActiveHandle();

                    HeldItemActor actor = actorItem.CreateHeldActor(Player, held);
                    ActorHandle handle = ActorSystem.CreateActor(actor, ActorPersistence.Transient);
                    if (handle.HasValue)
                    {
                        _entries.Add(new HeldEntry { Item = held, ActorItem = actorItem, Handle = handle, MissedTicks = 0 });
                        _activeHandle = handle;
                    }

                    return;
                }

                DeactivateActiveHandle();
            }
            finally
            {
                _isSyncing = false;
            }
        }

        public override void PostItemCheck()
        {
            EnsureCurrentHeldActor();
            if (_activeHandle.HasValue && ActorSystem.TryGetActor(_activeHandle, out HeldItemActor? active) && active.IsEnabled)
            {
                ActorHandle dispatchedHandle = _activeHandle;
                active.OnHeldPostItemCheck(1f / 60f);
                // 仅当首段回调完成后仍为同一活跃句柄时，才允许本帧二段钩子配对执行。
                _postItemCheckHandle = _activeHandle == dispatchedHandle ? dispatchedHandle : ActorHandle.Invalid;
            }
            else
            {
                _postItemCheckHandle = ActorHandle.Invalid;
            }
        }

        public override void ProcessTriggers(TriggersSet triggersSet)
        {
            EnsureCurrentHeldActor();
            if (_activeHandle.IsValid && ActorSystem.TryGetActor(_activeHandle, out HeldItemActor? active) && active.IsEnabled)
                active.OnHeldProcessTriggers(triggersSet);
        }

        internal void StepPostPlayerAnimation(float deltaTime)
        {
            EnsureCurrentHeldActor();

            // 消费本帧首段分发标记，确保两段同步钩子严格成对执行且不跨帧残留。
            ActorHandle expectedHandle = _postItemCheckHandle;
            _postItemCheckHandle = ActorHandle.Invalid;
            if (_activeHandle.IsValid && _activeHandle == expectedHandle
                && ActorSystem.TryGetActor(_activeHandle, out HeldItemActor? active) && active.IsEnabled)
            {
                active.OnHeldPostPlayerAnimation(deltaTime);
            }

            if (_isSyncing)
                return;

            _isSyncing = true;
            try
            {
                // 倒序清扫非活跃条目，配合 swap-remove 在宽限期满后释放 Item 引用并销毁 Actor。
                int graceTicks = _graceTicks;
                for (int i = _entries.Count - 1; i >= 0; i--)
                {
                    HeldEntry entry = _entries[i];
                    if (entry.Handle == _activeHandle)
                        continue;

                    if (!ActorSystem.IsAlive(entry.Handle))
                    {
                        RemoveEntryAtSwap(i);
                        continue;
                    }

                    if (entry.MissedTicks >= graceTicks)
                    {
                        RemoveEntryAtSwap(i);
                        ActorSystem.DestroyActor(entry.Handle, force: true);
                        continue;
                    }

                    entry.MissedTicks++;
                    ActorSystem.SetActorEnabled(entry.Handle, false);
                    _entries[i] = entry;
                }
            }
            finally
            {
                _isSyncing = false;
            }
        }

        internal void ClearAllEntries()
        {
            if (_isSyncing)
                return;

            _isSyncing = true;
            try
            {
                _activeHandle = ActorHandle.Invalid;
                _postItemCheckHandle = ActorHandle.Invalid;
                if (_entries.Count == 0)
                    return;

                // 先摘除条目再销毁，防止 OnDestroy 回调重入时读取到半清理状态。
                while (_entries.Count > 0)
                {
                    int last = _entries.Count - 1;
                    ActorHandle handle = _entries[last].Handle;
                    _entries.RemoveAt(last);
                    if (handle.HasValue)
                        ActorSystem.DestroyActor(handle, force: true);
                }
            }
            finally
            {
                _isSyncing = false;
            }
        }

        public override void Initialize() => ClearAllEntries();
        public override void OnEnterWorld() => ClearAllEntries();
        public override void UpdateDead() => ClearAllEntries();
        public override void PlayerDisconnect() => ClearAllEntries();
        public override void Unload() => ClearAllEntries();

        public override ModPlayer Clone(Player newEntity)
        {
            // 联机快照克隆时隔离条目表与活跃句柄，避免跨快照共享引用。
            var clone = (HeldItemActorModPlayer)base.Clone(newEntity);
            clone._entries = new List<HeldEntry>(4);
            clone._activeHandle = ActorHandle.Invalid;
            clone._postItemCheckHandle = ActorHandle.Invalid;
            clone._isSyncing = false;
            return clone;
        }

        private void SwitchActiveHandle(ActorHandle next)
        {
            if (_activeHandle == next)
            {
                ActorSystem.SetActorEnabled(next, true);
                return;
            }

            ActorHandle previous = _activeHandle;
            _activeHandle = ActorHandle.Invalid;
            if (previous.HasValue)
                ActorSystem.SetActorEnabled(previous, false);

            _activeHandle = next;
            ActorSystem.SetActorEnabled(next, true);
        }

        private void DeactivateActiveHandle()
        {
            if (!_activeHandle.HasValue)
                return;

            ActorHandle previous = _activeHandle;
            _activeHandle = ActorHandle.Invalid;
            ActorSystem.SetActorEnabled(previous, false);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void RemoveEntryAtSwap(int index)
        {
            int last = _entries.Count - 1;
            if (index != last)
                _entries[index] = _entries[last];
            _entries.RemoveAt(last);
        }
    }

    /// <summary>玩家手持 Actor 宿主的便捷访问扩展。</summary>
    public static class HeldItemActorExtensions
    {
        /// <summary>获取玩家对应的手持 Actor 宿主组件。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static HeldItemActorModPlayer GetHeldItemActorPlayer(this Player player)
        {
            ArgumentNullException.ThrowIfNull(player);
            return player.GetModPlayer<HeldItemActorModPlayer>();
        }

        /// <summary>同步并尝试获取玩家当前活跃的手持 Actor。</summary>
        public static bool TryGetHeldActor(this Player player, [NotNullWhen(true)] out HeldItemActor? actor)
        {
            ArgumentNullException.ThrowIfNull(player);
            HeldItemActorModPlayer modPlayer = player.GetModPlayer<HeldItemActorModPlayer>();
            modPlayer.EnsureCurrentHeldActor();
            return ActorSystem.TryGetActor(modPlayer.ActiveActorHandle, out actor);
        }

        /// <summary>同步并尝试获取玩家当前活跃的指定类型手持 Actor。</summary>
        public static bool TryGetHeldActor<TActor>(this Player player, [NotNullWhen(true)] out TActor? actor) where TActor : HeldItemActor
        {
            ArgumentNullException.ThrowIfNull(player);
            HeldItemActorModPlayer modPlayer = player.GetModPlayer<HeldItemActorModPlayer>();
            modPlayer.EnsureCurrentHeldActor();
            return ActorSystem.TryGetActor(modPlayer.ActiveActorHandle, out actor);
        }
    }
}
