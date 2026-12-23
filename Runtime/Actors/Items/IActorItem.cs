#nullable enable

using Terraria;

namespace Apotheosis.Runtime.Actors.Items
{
    /// <summary>声明物品在手持期间由系统托管对应的 <see cref="HeldItemActor"/>。</summary>
    public interface IActorItem
    {
        /// <summary>为指定玩家与手持物品实例创建对应的 <see cref="HeldItemActor"/>。</summary>
        HeldItemActor CreateHeldActor(Player player, Item item);
    }
}
