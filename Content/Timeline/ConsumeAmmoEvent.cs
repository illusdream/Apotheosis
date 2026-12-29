#nullable enable

using Apotheosis.Runtime.Actors.Items;
using Apotheosis.Runtime.Foundation.Serialization;
using Apotheosis.Runtime.Timeline;
using Terraria;
using Terraria.ID;

namespace Apotheosis.Content.Timeline
{
    /// <summary>在指定时间戳独立执行原版选弹消耗（遵循原版与 Mod 省弹钩子）；勿与已自带耗弹的 VanillaShootEvent 重复叠用。</summary>
    [JsonModel, JsonDerived("item.consume_ammo")]
    public sealed partial class ConsumeAmmoEvent(float time) : TimelineEvent<TimelineDrivenActor>(time)
    {
        /// <summary>本次事件尝试消耗弹药的次数（小于等于 0 时跳过）。</summary>
        [JsonField("count")] public int Count { get; set; } = 1;

        /// <inheritdoc/>
        public override void Execute(TimelineDrivenActor target, in TimelineEventContext context)
        {
            Player player = target.Player;
            Item item = target.Item;
            if (item.IsAir || item.useAmmo <= AmmoID.None || player.whoAmI != Main.myPlayer || Count <= 0)
                return;

            for (int i = 0; i < Count; i++)
            {
                // 经由 Player.PickAmmo 完整执行原版与 Mod 省弹/消耗钩子（CanConsumeAmmo、OnConsumeAmmo 及物品归零清理）。
                if (!player.PickAmmo(item, out _, out _, out _, out _, out _, dontConsume: false))
                    break;
            }
        }
    }
}
