#nullable enable

namespace Apotheosis.Runtime.Rendering.Players
{
    /// <summary>玩家图层 5 档夹层渲染槽位。</summary>
    public enum PlayerRenderSlot : byte
    {
        /// <summary>位于全部玩家图层之后（斗篷、翅膀、坐骑背层之后）。</summary>
        BehindPlayer = 0,

        /// <summary>位于后臂之前、背饰气球之后。</summary>
        BehindBackArm = 1,

        /// <summary>位于身体与日耀盾之后、前臂之前（默认手持武器主夹层）。</summary>
        BehindFrontArm = 2,

        /// <summary>位于前臂与爪套之后、手持弹幕之前。</summary>
        OverFrontArm = 3,

        /// <summary>位于全部玩家图层之上（晴天云等最顶层之后）。</summary>
        OverPlayer = 4,
    }

    internal static class PlayerRenderSlotConstants
    {
        public const int Count = (int)PlayerRenderSlot.OverPlayer + 1;
    }
}
