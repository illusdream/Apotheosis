#nullable enable

using System;
using Apotheosis.Runtime.Actors.Items;
using Apotheosis.Runtime.Entities;
using Apotheosis.Runtime.Foundation;
using Apotheosis.Runtime.Foundation.Serialization;
using Apotheosis.Runtime.Foundation.Transform;
using Apotheosis.Runtime.Projectiles;
using Apotheosis.Runtime.Timeline;
using Apotheosis.Runtime.Utils;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;

namespace Apotheosis.Content.Timeline
{
    /// <summary>在指定时间戳于物品挂点或根变换处直接生成自定义弹幕（支持局部方向、多发扇形散射与随机散布）的时间轴事件。</summary>
    [JsonModel, JsonDerived("projectile.spawn")]
    public sealed partial class SpawnItemProjectileEvent(float time) : TimelineEvent<TimelineDrivenActor>(time)
    {
        /// <summary>要生成的弹幕引用。</summary>
        [JsonField("projectile")] public ProjectileRef Projectile { get; set; }
        /// <summary>参考物品骨架挂点名；留空或不存在时回退至物品根变换节点。</summary>
        [JsonField("socketName")] public string SocketName { get; set; } = string.Empty;
        /// <summary>相对参考挂点或物品根变换的局部坐标偏移。</summary>
        [JsonField("localOffset")] public Vector2 LocalOffset { get; set; }
        /// <summary>参考挂点或物品局部空间下的基准发射方向（编辑器输出归一化向量，运行时自动兜底归一化）。</summary>
        [JsonField("direction"), Direction2D] public Vector2 Direction { get; set; } = Vector2.UnitX;
        /// <summary>本次事件生成的弹幕数量。</summary>
        [JsonField("count")] public int Count { get; set; } = 1;
        /// <summary>弹幕发射速度；小于等于 0 时沿用武器默认弹速。</summary>
        [JsonField("speed")] public float Speed { get; set; } = 0f;
        /// <summary>相对武器最终伤害的伤害倍率。</summary>
        [JsonField("damageScale")] public float DamageScale { get; set; } = 1f;
        /// <summary>相对武器最终击退的击退倍率。</summary>
        [JsonField("knockBackScale")] public float KnockBackScale { get; set; } = 1f;
        /// <summary>多发弹幕均匀分布的扇形总张角（度；绝对值达到 360° 时按满圆等分防止首尾重叠）。</summary>
        [JsonField("fanAngleDegrees")] public float FanAngleDegrees { get; set; } = 0f;
        /// <summary>每发弹幕独立附加的随机散布半角（度）。</summary>
        [JsonField("spreadDegrees")] public float SpreadDegrees { get; set; } = 0f;

        /// <inheritdoc/>
        public override void Execute(TimelineDrivenActor target, in TimelineEventContext context)
        {
            Player player = target.Player;
            Item item = target.Item;
            if (item.IsAir || player.whoAmI != Main.myPlayer || Count <= 0)
                return;

            if (!Projectile.TryResolve(out int projType))
                return;

            TransformNode? node = target.ResolveSocketOrRootTransform(SocketName);
            if (node is null)
                return;

            Vector2 origin = LocalOffset == Vector2.Zero ? node.WorldPosition2D : node.LocalToWorldPoint(LocalOffset);

            // 严格按挂点局部坐标系变换方向（自动保留骨骼旋转与负缩放镜像手性），并对零向量/退化矩阵兜底。
            Matrix worldMatrix = node.WorldMatrix;
            Vector2 localDir = Direction.LengthSquared() >= 1e-6f ? Direction : Vector2.UnitX;
            Vector2 baseDir = MathUtils.TransformLocalDirection2D(localDir, in worldMatrix);
            if (!(baseDir.LengthSquared() >= 1e-6f))
                baseDir = new Vector2(player.direction == 0 ? 1f : player.direction, 0f);
            else
                baseDir.Normalize();

            float speed = Speed > 0f ? Speed : item.shootSpeed;
            int damage = Math.Max(0, (int)MathF.Round(player.GetWeaponDamage(item) * DamageScale));
            float knockBack = MathF.Max(0f, player.GetWeaponKnockback(item) * KnockBackScale);
            IEntitySource source = player.GetSource_ItemUse(item);

            float fanRad = MathHelper.ToRadians(FanAngleDegrees);
            bool fullCircle = MathF.Abs(FanAngleDegrees) >= 360f - 1e-3f;
            float spreadRad = SpreadDegrees > 0f ? MathHelper.ToRadians(SpreadDegrees) : 0f;

            for (int i = 0; i < Count; i++)
            {
                float angle = 0f;
                if (Count > 1 && FanAngleDegrees != 0f)
                {
                    // 满圆分布时按等分步进，避免首尾角度重合。
                    if (fullCircle)
                        angle += i * (fanRad / Count);
                    else
                        angle += (-0.5f + i / (float)(Count - 1)) * fanRad;
                }
                if (spreadRad > 0f)
                    angle += Main.rand.NextFloat(-spreadRad, spreadRad);

                Vector2 dir = angle == 0f ? baseDir : baseDir.RotatedBy(angle);
                ProjectileHandle.NewProjectile(source, origin, dir * speed, projType, damage, knockBack, player.whoAmI, modifer: static p => p.noDropItem = true);
            }
        }
    }
}
