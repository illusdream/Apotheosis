#nullable enable

using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.DataStructures;
using Terraria.GameContent;
using Terraria.ModLoader;

namespace Apotheosis.Runtime.Rendering.Players
{
    /// <summary>玩家夹层哨兵绘制层基类，仅在当前槽位存在待刷命令时写入零面积定位哨兵。</summary>
    public abstract class PlayerRenderSlotLayerBase : PlayerDrawLayer
    {
        /// <summary>当前绘制层锚定的玩家渲染槽位。</summary>
        public abstract PlayerRenderSlot Slot { get; }

        public override bool GetDefaultVisibility(PlayerDrawSet drawInfo)
        {
            // 未提交命令的槽位直接跳过哨兵写入，彻底避免无意义切片
            return !Main.dedServ
                && !Main.gameMenu
                && drawInfo.shadow == 0f
                && !drawInfo.headOnlyRender
                && PlayerLayerRenderModule.IsRealWorldPlayer(drawInfo.drawPlayer)
                && RenderManager.PlayerLayers.HasPendingSlotCommands(drawInfo.drawPlayer.whoAmI, Slot);
        }

        protected override void Draw(ref PlayerDrawSet drawInfo)
        {
            Texture2D? pixel = TextureAssets.MagicPixel?.Value;
            if (pixel is null || drawInfo.DrawDataCache is null)
                return;

            drawInfo.DrawDataCache.Add(PlayerLayerRenderModule.CreateSentinel(pixel, Slot));
        }
    }

    /// <summary>锚定于全部玩家图层之后的哨兵层。</summary>
    public sealed class BehindPlayerSlotLayer : PlayerRenderSlotLayerBase
    {
        public override PlayerRenderSlot Slot => PlayerRenderSlot.BehindPlayer;

        public override Position GetDefaultPosition() => PlayerDrawLayers.BeforeFirstVanillaLayer;
    }

    /// <summary>锚定于后臂之前、背饰气球之后的哨兵层。</summary>
    public sealed class BehindBackArmSlotLayer : PlayerRenderSlotLayerBase
    {
        public override PlayerRenderSlot Slot => PlayerRenderSlot.BehindBackArm;

        public override Position GetDefaultPosition() => new Between(PlayerDrawLayers.BalloonAcc, PlayerDrawLayers.Skin);
    }

    /// <summary>锚定于身体与日耀盾之后、前臂之前的哨兵层。</summary>
    public sealed class BehindFrontArmSlotLayer : PlayerRenderSlotLayerBase
    {
        public override PlayerRenderSlot Slot => PlayerRenderSlot.BehindFrontArm;

        public override Position GetDefaultPosition() => new Between(PlayerDrawLayers.SolarShield, PlayerDrawLayers.ArmOverItem);
    }

    /// <summary>锚定于前臂与爪套之后、手持弹幕之前的哨兵层。</summary>
    public sealed class OverFrontArmSlotLayer : PlayerRenderSlotLayerBase
    {
        public override PlayerRenderSlot Slot => PlayerRenderSlot.OverFrontArm;

        public override Position GetDefaultPosition() => new Between(PlayerDrawLayers.BladedGlove, PlayerDrawLayers.ProjectileOverArm);
    }

    /// <summary>锚定于全部玩家图层之上的哨兵层。</summary>
    public sealed class OverPlayerSlotLayer : PlayerRenderSlotLayerBase
    {
        public override PlayerRenderSlot Slot => PlayerRenderSlot.OverPlayer;

        public override Position GetDefaultPosition() => PlayerDrawLayers.AfterLastVanillaLayer;
    }
}
