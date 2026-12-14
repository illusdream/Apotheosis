#nullable enable

namespace Apotheosis.Runtime.Projectiles.Modifiers
{
    /// <summary>弹幕修饰槽位共享常量。</summary>
    public static class ProjectileModifierSlot
    {
        /// <summary>表示槽位尚未被消耗的帧哨兵值（兼容第 0 帧）。</summary>
        public const ulong UnconsumedTick = ulong.MaxValue;
    }

    /// <summary>修饰通道内的单条泛型生命周期槽位。</summary>
    public struct ProjectileModifierSlot<TData> where TData : struct
    {
        /// <summary>槽位关联的句柄（无效句柄表示匿名槽位）。</summary>
        public ProjectileModifierHandle Handle;
        /// <summary>槽位承载的修饰数据。</summary>
        public TData Data;
        /// <summary>剩余有效帧数（大于 0 逐帧递减，小于 0 不限时，0 表示已过期）。</summary>
        public int RemainingTicks;
        /// <summary>剩余有效发射批次数（大于 0 按批次递减，小于 0 不限次，0 表示已耗尽）。</summary>
        public int RemainingShots;
        /// <summary>最近一次扣减发射次数的游戏帧号，用于同帧齐射共享且仅扣一次。</summary>
        public ulong LastConsumedTick;
    }
}
