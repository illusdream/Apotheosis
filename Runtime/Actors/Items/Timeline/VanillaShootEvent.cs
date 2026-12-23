#nullable enable

using Apotheosis.Runtime.Animation.Timeline;
using Apotheosis.Runtime.Foundation.Serialization;

namespace Apotheosis.Runtime.Actors.Items.Timeline
{
    /// <summary>在指定时间戳触发 <see cref="TimelineDrivenActor"/> 执行原版发射的时间轴事件。</summary>
    [JsonModel, JsonDerived("item.vanilla_shoot")]
    public sealed partial class VanillaShootEvent(float time) : TimelineEvent<TimelineDrivenActor>(time)
    {
        /// <summary>本次发射的伤害倍率。</summary>
        [JsonField("damageScale")] public float DamageScale { get; set; } = 1f;
        /// <summary>本次发射的击退倍率。</summary>
        [JsonField("knockBackScale")] public float KnockBackScale { get; set; } = 1f;
        /// <summary>本次发射的弹速倍率。</summary>
        [JsonField("speedScale")] public float SpeedScale { get; set; } = 1f;
        /// <summary>本次发射的方向随机散布半角（弧度）。</summary>
        [JsonField("spreadRadians")] public float SpreadRadians { get; set; } = 0f;

        public override void Execute(TimelineDrivenActor target, in TimelineEventContext context)
            => target.TriggerVanillaShoot(DamageScale, KnockBackScale, SpeedScale, SpreadRadians);
    }
}
