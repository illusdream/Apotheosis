#nullable enable

using Apotheosis.Runtime.Sigils.Simulation;

namespace Apotheosis.Runtime.Sigils.Hosting
{
    /// <summary>描述法阵运行态的托管宿主类型。</summary>
    public enum SigilHostKind : byte
    {
        /// <summary>玩家物品栏/装备栏托管的法阵；需每帧续活，离包超过容差时长后自动销毁运行态（物品上的静态构筑保持完好）。</summary>
        InventoryItem,

        /// <summary>载体（Actor、弹幕、NPC 或其他实体）托管的法阵；载体消亡或解绑后切入 <see cref="SigilRuntimeState.OrphanDissipating"/> 逸散至 <see cref="SigilRuntime.IsIdle"/> 自动回收。</summary>
        Carrier,

        /// <summary>世界常驻独立托管的法阵；仅显式销毁或退出世界时清理。</summary>
        World
    }
}
