#nullable enable

using System;
using Apotheosis.Content.Particles;
using Apotheosis.Runtime.Actors.Items;
using Apotheosis.Runtime.Foundation.Serialization;
using Apotheosis.Runtime.Foundation.Transform;
using Apotheosis.Runtime.Timeline;
using Apotheosis.Runtime.Utils;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace Apotheosis.Content.Timeline
{
    /// <summary>在指定时间戳于手持武器抛壳口发射弹壳粒子的时间轴事件（建议放在开火事件之前或同帧靠前顺序，以读取当次消耗前的弹药贴图）。</summary>
    [JsonModel, JsonDerived("vfx.shell_casing")]
    public sealed partial class ShellCasingEvent(float time) : TimelineEvent<TimelineDrivenActor>(time)
    {
        /// <summary>相对武器变换节点的抛壳口局部坐标偏移。</summary>
        [JsonField("localOffset")] public Vector2 LocalOffset { get; set; }

        /// <summary>相对武器局部空间的抛壳基准初速度（像素/秒）。</summary>
        [JsonField("localVelocity")] public Vector2 LocalVelocity { get; set; } = new(-90f, -150f);

        /// <summary>每颗弹壳初速方向的随机偏转角度范围（度）。</summary>
        [JsonField("velocityRandomOffset")] public float VelocityRandomOffset { get; set; }

        /// <summary>弹壳粒子缩放倍率。</summary>
        [JsonField("scale")] public float Scale { get; set; } = 0.65f;

        /// <summary>本次事件抛出的弹壳数量。</summary>
        [JsonField("count")] public int Count { get; set; } = 1;

        /// <summary>武器不耗弹药或背包无匹配弹药时的兜底弹壳物品 ID（0 表示不抛壳）。</summary>
        [JsonField("fallbackAmmoItemId")] public int FallbackAmmoItemId { get; set; } = ItemID.MusketBall;

        /// <inheritdoc/>
        public override void Execute(TimelineDrivenActor target, in TimelineEventContext context)
        {
            if (Main.dedServ || Count <= 0 || !float.IsFinite(Scale) || !(Scale > 0f))
                return;

            if (target.Transform is not { } transform || !transform.NodeHandle.TryGetNode(out TransformNode? node))
                return;

            int ammoItemId = 0;
            if (target.Item.useAmmo > 0)
                ammoItemId = target.Player.PickAmmo_PickAmmoItem(target.Item)?.type ?? 0;
            if (ammoItemId <= 0)
                ammoItemId = FallbackAmmoItemId;
            if (ammoItemId <= 0)
                return;

            Vector2 worldPos = LocalOffset == Vector2.Zero ? node.WorldPosition2D : node.LocalToWorldPoint(LocalOffset);
            Matrix worldMatrix = node.WorldMatrix;
            Vector2 baseVel = MathUtils.TransformLocalDirection2D(LocalVelocity, in worldMatrix);

            float spreadDeg = float.IsFinite(VelocityRandomOffset) ? MathF.Abs(VelocityRandomOffset) : 0f;
            float spreadRad = spreadDeg > 0f ? MathHelper.ToRadians(spreadDeg) : 0f;
            bool applySpread = spreadRad > 0f && baseVel != Vector2.Zero && Main.rand is not null;

            for (int i = 0; i < Count; i++)
            {
                Vector2 vel = baseVel;
                if (applySpread)
                {
                    float angle = Main.rand!.NextFloat(-spreadRad, spreadRad);
                    (float s, float c) = MathF.SinCos(angle);
                    vel = new Vector2(baseVel.X * c - baseVel.Y * s, baseVel.X * s + baseVel.Y * c);
                }

                if (!ShellCasingSystem.TryEmit(worldPos, ammoItemId, vel, Scale))
                    break;
            }
        }
    }
}
