#nullable enable

using System;
using Terraria;
using Terraria.GameInput;
using Terraria.ModLoader;

namespace Apotheosis.Runtime.Actors.Items
{
    /// <summary>绑定玩家手持物品实例的临时 Actor 基类。</summary>
    public abstract class HeldItemActor : Actor
    {
        protected HeldItemActor(Player player, Item item)
        {
            ArgumentNullException.ThrowIfNull(player);
            ArgumentNullException.ThrowIfNull(item);
            PlayerIndex = player.whoAmI;
            Item = item;
        }

        /// <summary>所属玩家在 <see cref="Main.player"/> 中的索引。</summary>
        public int PlayerIndex { get; }

        /// <summary>所属玩家实例。</summary>
        public Player Player => Main.player[PlayerIndex];

        /// <summary>绑定的手持物品实例。</summary>
        public Item Item { get; }

        /// <summary>禁止外部直接销毁，统一由 <see cref="HeldItemActorModPlayer"/> 托管生命周期。</summary>
        public override bool AllowExternalDestroy => false;

        /// <summary>在玩家物品检查完成后、玩家动画推进前同步调用。</summary>
        protected internal virtual void OnHeldPostItemCheck(float deltaTime) { }

        /// <summary>在所有玩家动画推进完成后同步调用。</summary>
        protected internal virtual void OnHeldPostPlayerAnimation(float deltaTime) { }

        /// <summary>在本地玩家 <see cref="ModPlayer.ProcessTriggers"/> 阶段触发，便于监听 <see cref="ModKeybind"/> 与按键状态。</summary>
        protected internal virtual void OnHeldProcessTriggers(TriggersSet triggersSet) { }
    }
}
