#nullable enable

using Apotheosis.Runtime.Entities;
using Terraria;
using Terraria.ModLoader;

namespace Apotheosis.Runtime.Sigils.Hosting
{
    /// <summary>负责在玩家更新阶段为当前手持的法阵物品续活运行态。</summary>
    public sealed class SigilModPlayer : ModPlayer
    {
        public override void PostUpdate()
        {
            if (Main.gameMenu || !Player.active || Player.dead || Player.ghost)
                return;

            if (Player.whoAmI == Main.myPlayer && !Main.mouseItem.IsAir)
                return;

            int selected = Player.selectedItem;
            if (selected < 0 || selected >= 50)
                return;

            Item held = Player.inventory[selected];
            if (held is null || held.IsAir)
                return;

            if (held.TryGetGlobalItem(out SigilGlobalItem? sigilItem) && sigilItem is not null && sigilItem.IsSigilModified)
            {
                SigilHost host = SigilHost.ForInventoryItem(Player.GetHandle(), held);
                sigilItem.TouchHeldRuntime(in host);
            }
        }
    }
}
