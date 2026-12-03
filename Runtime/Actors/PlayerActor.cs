#nullable enable

using System;
using System.Diagnostics.CodeAnalysis;
using Terraria;

namespace Apotheosis.Runtime.Actors
{
    /// <summary>绑定单个玩家的定制 Actor 宿主。</summary>
    public sealed class PlayerActor : Actor
    {
        private Player? _player;

        public PlayerActor(Player player)
        {
            ArgumentNullException.ThrowIfNull(player);
            _player = player;
        }

        public override bool AllowExternalDestroy => false;
        public Player? Player => TryGetPlayer(out Player? player) ? player : null;

        public bool TryGetPlayer([NotNullWhen(true)] out Player? player)
        {
            if (_player is { active: true } activePlayer)
            {
                player = activePlayer;
                return true;
            }

            player = null;
            return false;
        }

        protected internal override void OnDestroy() => _player = null;
    }
}
