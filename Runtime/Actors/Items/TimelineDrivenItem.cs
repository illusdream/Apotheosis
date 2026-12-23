#nullable enable

using Apotheosis.Runtime.Animation.Timeline;
using Apotheosis.Runtime.Utils;
using Terraria;
using Terraria.ModLoader;

namespace Apotheosis.Runtime.Actors.Items
{
    /// <summary>由 <see cref="TimelineDrivenActor"/> 驱动使用流程与手动发射门控的物品基类。</summary>
    public abstract class TimelineDrivenItem : ModItem, IActorItem
    {
        /// <summary>规避原版挥舞与持枪旋转覆写的自定义 <see cref="Item.useStyle"/> 常量。</summary>
        public const int CustomUseStyle = 100;

        public sealed override bool CanShoot(Player player) => ItemUtils.IsManualShootActive && CanTimelineItemShoot(player);

        /// <summary>手动发射触发期间的子类额外发射门控。</summary>
        public virtual bool CanTimelineItemShoot(Player player) => true;

        public override bool MeleePrefix() => Item.DamageType.GetsPrefixesFor(DamageClass.Melee);
        public override bool WeaponPrefix() => Item.DamageType.GetsPrefixesFor(DamageClass.Generic);

        public override bool? UseItem(Player player) => player.TryGetHeldActor(out TimelineDrivenActor? actor) && actor.OnItemUse();

        /// <summary>返回默认使用触发的时间轴资产（为 <c>null</c> 时由子类自行调度）。</summary>
        protected virtual TimelineAsset? GetDefaultUseTimeline() => null;

        public virtual HeldItemActor CreateHeldActor(Player player, Item item) => new TimelineDrivenActor(player, item, GetDefaultUseTimeline());
    }
}
