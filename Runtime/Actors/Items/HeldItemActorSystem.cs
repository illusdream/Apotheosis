#nullable enable

using System;
using Terraria;
using Terraria.ModLoader;

namespace Apotheosis.Runtime.Actors.Items
{
    /// <summary>在玩家动画更新后统一驱动手持 Actor 二段同步与离线/卸载清理的系统。</summary>
    public sealed class HeldItemActorSystem : ModSystem
    {
        public override void PostUpdatePlayers()
        {
            if (Main.gameMenu || Main.player is null)
                return;

            int count = Math.Min(Main.maxPlayers, Main.player.Length);
            for (int i = 0; i < count; i++)
            {
                Player? player = Main.player[i];
                if (player is null || !player.TryGetModPlayer(out HeldItemActorModPlayer modPlayer))
                    continue;

                if (player.active)
                    modPlayer.StepPostPlayerAnimation(1f / 60f);
                else if (modPlayer.HasEntries)
                    modPlayer.ClearAllEntries();
            }
        }

        public override void OnWorldUnload() => ClearAllPlayers();

        public override void Unload()
        {
            ClearAllPlayers();
            HeldItemActorModPlayer.GraceTicks = HeldItemActorModPlayer.DefaultGraceTicks;
        }

        private static void ClearAllPlayers()
        {
            if (Main.player is null)
                return;

            for (int i = 0; i < Main.player.Length; i++)
            {
                Player? player = Main.player[i];
                if (player is not null && player.TryGetModPlayer(out HeldItemActorModPlayer modPlayer) && modPlayer.HasEntries)
                    modPlayer.ClearAllEntries();
            }
        }
    }
}
