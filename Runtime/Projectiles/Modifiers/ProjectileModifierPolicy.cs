#nullable enable

namespace Apotheosis.Runtime.Projectiles.Modifiers
{
    /// <summary>弹幕修饰系统的分级接入策略，枚举值递增即对应确定性优先级。</summary>
    public enum ProjectileModifierPolicy : byte
    {
        /// <summary>内部未配置标记。</summary>
        Unset = 0,
        /// <summary>完整修饰：允许基础数值、速度、穿透/穿墙与分裂。</summary>
        Full = 1,
        /// <summary>仅安全基础数值：允许伤害、击退与缩放，禁止修改速度、穿透/穿墙与分裂。</summary>
        NumericOnly = 2,
        /// <summary>血缘中继发射器：本体不修饰不扣次数，仅透传发射血缘给派生子弹幕。</summary>
        SourceRelay = 3,
        /// <summary>完全排除：不修饰、不分裂、不透传血缘且不消耗次数。</summary>
        Excluded = 4,
    }
}
