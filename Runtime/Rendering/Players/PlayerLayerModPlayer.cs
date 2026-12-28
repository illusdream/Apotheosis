#nullable enable

using Terraria.ModLoader;

namespace Apotheosis.Runtime.Rendering.Players
{
    /// <summary>监听玩家离线事件，及时释放其名下的玩家夹层虚拟渲染目标。</summary>
    internal sealed class PlayerLayerModPlayer : ModPlayer
    {
        public override void PlayerDisconnect()
        {
            RenderManager.PlayerLayers.ReleasePlayer(Player.whoAmI);
        }
    }
}
