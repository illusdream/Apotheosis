#nullable enable

using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Foundation;
using Terraria;

namespace Apotheosis.Runtime.Entities
{
    /// <summary>本机单世界玩家进退场代际槽位表（无墓碑快照）。</summary>
    internal sealed class PlayerHandleTable
    {
        private struct PlayerSlot
        {
            public Player? BoundPlayer;
            public ushort Generation;
            public bool Active;
        }

        private readonly PlayerSlot[] _slots = new PlayerSlot[Main.maxPlayers + 1];
        private readonly Func<Player?[]> _getPlayers;

        public PlayerHandleTable(Func<Player?[]> getPlayers)
        {
            _getPlayers = getPlayers;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public PlayerHandle GetOrCreate(Player? player)
        {
            if (player is null || !player.active)
            {
                return PlayerHandle.Invalid;
            }

            int idx = player.whoAmI;
            Player?[] players = _getPlayers();
            if ((uint)idx >= (uint)_slots.Length
                || (uint)idx >= (uint)players.Length
                || !ReferenceEquals(players[idx], player))
            {
                return PlayerHandle.Invalid;
            }

            ref PlayerSlot slot = ref _slots[idx];
            if (slot.Active && ReferenceEquals(slot.BoundPlayer, player))
            {
                return new PlayerHandle((byte)idx, slot.Generation);
            }

            if (slot.Active)
            {
                slot.Generation = NextGeneration(slot.Generation);
            }
            else if (slot.Generation == RuntimeConstants.IndexNone)
            {
                slot.Generation = RuntimeConstants.InitialGeneration;
            }

            slot.BoundPlayer = player;
            slot.Active = true;
            return new PlayerHandle((byte)idx, slot.Generation);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGetExisting(Player? player, out PlayerHandle handle)
        {
            if (player is not null && player.active)
            {
                int idx = player.whoAmI;
                Player?[] players = _getPlayers();
                if ((uint)idx < (uint)_slots.Length
                    && (uint)idx < (uint)players.Length
                    && ReferenceEquals(players[idx], player))
                {
                    ref readonly PlayerSlot slot = ref _slots[idx];
                    if (slot.Active && ReferenceEquals(slot.BoundPlayer, player))
                    {
                        handle = new PlayerHandle((byte)idx, slot.Generation);
                        return true;
                    }
                }
            }

            handle = PlayerHandle.Invalid;
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGet(PlayerHandle handle, [NotNullWhen(true)] out Player? player)
        {
            if (handle.Generation != RuntimeConstants.IndexNone)
            {
                int idx = handle.Index;
                ref PlayerSlot slot = ref _slots[idx];
                if (slot.Active && slot.Generation == handle.Generation)
                {
                    Player?[] players = _getPlayers();
                    Player? current = (uint)idx < (uint)players.Length
                        ? players[idx]
                        : null;
                    if (current is not null
                        && current.active
                        && ReferenceEquals(current, slot.BoundPlayer))
                    {
                        player = current;
                        return true;
                    }

                    InvalidateSlot(ref slot);
                }
            }

            player = null;
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void OnDisconnect(int whoAmI)
        {
            if ((uint)whoAmI < (uint)_slots.Length && _slots[whoAmI].Active)
            {
                InvalidateSlot(ref _slots[whoAmI]);
            }
        }

        public void StepFrameEnd()
        {
            Player?[] players = _getPlayers();
            for (int i = 0; i < _slots.Length; i++)
            {
                ref PlayerSlot slot = ref _slots[i];
                if (!slot.Active)
                {
                    continue;
                }

                Player? current = (uint)i < (uint)players.Length
                    ? players[i]
                    : null;
                if (current is null
                    || !current.active
                    || !ReferenceEquals(current, slot.BoundPlayer))
                {
                    InvalidateSlot(ref slot);
                }
            }
        }

        public void Clear()
        {
            for (int i = 0; i < _slots.Length; i++)
            {
                ref PlayerSlot slot = ref _slots[i];
                if (slot.Active)
                {
                    InvalidateSlot(ref slot);
                }
                else
                {
                    slot.BoundPlayer = null;
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void InvalidateSlot(ref PlayerSlot slot)
        {
            slot.Active = false;
            slot.BoundPlayer = null;
            slot.Generation = NextGeneration(slot.Generation);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static ushort NextGeneration(ushort current)
        {
            ushort next = unchecked((ushort)(current + 1));
            return next == RuntimeConstants.IndexNone
                ? RuntimeConstants.InitialGeneration
                : next;
        }
    }
}
