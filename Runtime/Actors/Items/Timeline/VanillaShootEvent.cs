#nullable enable

using Apotheosis.Runtime.Foundation.Serialization;
using Apotheosis.Runtime.Projectiles;
using Apotheosis.Runtime.Timeline;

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
        /// <summary>可选弹幕覆写；为空时沿用武器或弹药默认弹幕。</summary>
        [JsonField("projectile")] public ProjectileRef Projectile { get; set; }

        public override void Execute(TimelineDrivenActor target, in TimelineEventContext context)
        {
            int? projTypeOverride = null;
            if (!Projectile.IsEmpty)
            {
                // 显式指定了弹幕但解析失败时直接跳过，避免静默退回默认弹幕。
                if (!Projectile.TryResolve(out int projType))
                    return;

                projTypeOverride = projType;
            }

            target.TriggerVanillaShoot(DamageScale, KnockBackScale, SpeedScale, SpreadRadians, projTypeOverride);
        }
    }
}
