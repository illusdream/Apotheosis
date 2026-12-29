#nullable enable

using System;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace Apotheosis.Runtime.Utils
{
    /// <summary>通用物品攻速结算与手动发射工具。</summary>
    public static class ItemUtils
    {
        /// <summary>当前是否处于 <see cref="TriggerVanillaShoot"/> 手动触发发射作用域内。</summary>
        public static bool IsManualShootActive { get; private set; }

        /// <summary>计算包含武器前缀与玩家装备、饰品、增益及钩子加成的最终有效攻速倍率。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float GetEffectiveAttackSpeed(Player player, Item item)
        {
            if (item.IsAir)
                return 1f;

            float prefixSpeed = 1f;
            if (ContentSamples.ItemsByType.TryGetValue(item.type, out Item? baseItem) && baseItem.useAnimation > 0 && item.useAnimation > 0)
                prefixSpeed = (float)baseItem.useAnimation / item.useAnimation;

            float result = prefixSpeed * CombinedHooks.TotalUseSpeedMultiplier(player, item);
            if (!float.IsFinite(result) || result <= 0f)
                return 1f;

            return result;
        }

        /// <summary>按原版完整钩子管线手动触发一次武器发射（仅执行原版发射子管线，不修改 itemTime/itemAnimation 计时状态）；<paramref name="spreadRadians"/> 为方向随机散布半角（弧度）。</summary>
        public static bool TriggerVanillaShoot(Player player, Item item, Vector2? positionOverride = null, Vector2? directionOverride = null,
            int? projTypeOverride = null, float damageScale = 1f, float knockBackScale = 1f, float speedScale = 1f, float spreadRadians = 0f)
        {
            if (item.IsAir || player.whoAmI != Main.myPlayer)
                return false;

            bool previous = IsManualShootActive;
            IsManualShootActive = true;
            try
            {
                if (!CombinedHooks.CanShoot(player, item))
                    return false;

                // 提前校验显式覆写弹种上下界，防止无效传参白扣弹药。
                if (projTypeOverride.HasValue && (projTypeOverride.Value <= ProjectileID.None || projTypeOverride.Value >= ProjectileLoader.ProjectileCount))
                    return false;

                int defaultProjType;
                int projToShoot;
                float shootSpeed;
                int damage;
                float knockBack;
                int usedAmmoItemId;

                if (item.useAmmo > 0)
                {
                    // Player.PickAmmo 的 out 参数已合并武器基础、玩家与弹药加成，并完成弹药消耗判定。
                    if (!player.PickAmmo(item, out int ammoProjToShoot, out shootSpeed, out damage, out knockBack, out usedAmmoItemId))
                        return false;

                    defaultProjType = ammoProjToShoot;
                    projToShoot = projTypeOverride ?? ammoProjToShoot;
                }
                else
                {
                    defaultProjType = item.shoot;
                    projToShoot = projTypeOverride ?? item.shoot;
                    shootSpeed = item.shootSpeed;
                    damage = player.GetWeaponDamage(item);
                    knockBack = player.GetWeaponKnockback(item, item.knockBack);
                    usedAmmoItemId = ItemID.None;
                }

                if (projToShoot <= ProjectileID.None || projToShoot >= ProjectileLoader.ProjectileCount)
                    return false;

                // 对齐原版 ItemCheck_Shoot 的近战/投掷弹速加成（置于自定义 speedScale 之前）。
                if (item.CountsAsClass(DamageClass.Melee) && !ProjectileID.Sets.NoMeleeSpeedVelocityScaling[projToShoot])
                    shootSpeed *= player.GetTotalAttackSpeed(DamageClass.Melee);
                // 对齐原版 ItemCheck_Shoot：投掷弹速加成上限为 1 格/帧（16px）防穿墙。
                if (item.CountsAsClass(DamageClass.Throwing) && shootSpeed < 16f)
                    shootSpeed = MathF.Min(shootSpeed * player.ThrownVelocity, 16f);

                if (damage > 0)
                    damage = Math.Max(1, (int)MathF.Round(damage * damageScale));
                knockBack *= knockBackScale;
                shootSpeed *= speedScale;

                Vector2 position = positionOverride ?? player.RotatedRelativePoint(player.MountedCenter);
                Vector2 dir = directionOverride ?? (Main.MouseWorld - position);
                if (dir.LengthSquared() < 1e-6f)
                    dir = new Vector2(player.direction != 0 ? player.direction : 1, 0f);
                else
                    dir = Vector2.Normalize(dir);

                if (spreadRadians != 0f)
                    dir = dir.RotatedBy(Main.rand.NextFloat(-spreadRadians, spreadRadians));

                Vector2 velocity = dir * shootSpeed;

                // GetSource_ItemUse_WithPotentialAmmo 固定构造实现 IEntitySource_WithStatsFromItem 的 EntitySource_ItemUse_WithAmmo。
                var source = (EntitySource_ItemUse_WithAmmo)player.GetSource_ItemUse_WithPotentialAmmo(item, usedAmmoItemId);
                CombinedHooks.ModifyShootStats(player, item, ref position, ref velocity, ref projToShoot, ref damage, ref knockBack);

                if (CombinedHooks.Shoot(player, item, source, position, velocity, projToShoot, damage, knockBack))
                {
                    // 显式替换为不同于原本武器或弹药默认弹种的类型时禁止掉落回收，避免异种替换刷物品。
                    NewProjectileModifier? modifier = projTypeOverride.HasValue && projTypeOverride.Value != defaultProjType ? static p => p.noDropItem = true : null;
                    Projectile.NewProjectile(source, position, velocity, projToShoot, damage, knockBack, player.whoAmI, modifer: modifier);
                }

                return true;
            }
            finally
            {
                IsManualShootActive = previous;
            }
        }
    }
}
