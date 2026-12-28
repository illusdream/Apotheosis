#nullable enable

namespace Apotheosis.Runtime.Rendering.Players
{
    /// <summary>玩家图层 6 档夹层渲染槽位（数值由底层到顶层递增）。</summary>
    public enum PlayerRenderSlot : byte
    {
        /// <summary>最底层：位于全部原版玩家图层背后（被披风、坐骑背层、翅膀与玩家本体遮挡）。</summary>
        BehindPlayer = 0,

        /// <summary>后臂背后：盖在翅膀、背饰与气球之上，被玩家后手臂、躯干、服装与前手臂遮挡。</summary>
        BehindBackArm = 1,

        /// <summary>后臂之上、躯干衣物背后：盖在复合后手臂（含默认后臂袖、后臂盔甲、复合副手饰品）与裸露皮肤之上，被裤子、上衣/胸甲、头部与前手臂遮挡。</summary>
        OverBackArm = 2,

        /// <summary>身体之上、前臂背后（默认手持武器主夹层）：盖在玩家后手臂、躯干、服装与日耀盾之上，被玩家前手臂、前手饰品与利刃手套遮挡。</summary>
        BehindFrontArm = 3,

        /// <summary>前臂之上、弹幕背后：盖在玩家身体、前手臂与利刃手套之上，被手持弹幕及冰冻/护盾/甲虫/晴天云等顶层特效遮挡。</summary>
        OverFrontArm = 4,

        /// <summary>最顶层：盖在全部原版玩家图层之上（遮挡手持弹幕、甲虫 Buff 与晴天云）。</summary>
        OverPlayer = 5,
    }

    internal static class PlayerRenderSlotConstants
    {
        public const int Count = (int)PlayerRenderSlot.OverPlayer + 1;
    }
}
