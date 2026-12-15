#nullable enable

using System;
using Terraria;
using Terraria.DataStructures;
using Terraria.ModLoader;

namespace Apotheosis.Runtime.Projectiles.Modifiers
{
    /// <summary>追踪弹幕发射血缘并在出生时结算玩家与来源物品的修饰。</summary>
    public sealed class ProjectileModifierGlobalProjectile : GlobalProjectile
    {
        private enum ProjectileLineageState : byte
        {
            /// <summary>尚未结算或非玩家修饰血缘。</summary>
            None = 0,
            /// <summary>已完成单次修饰结算，派生子弹幕直接跳过。</summary>
            Settled = 1,
            /// <summary>血缘中继载体，仅向下透传来源。</summary>
            SourceRelay = 2,
        }

        private ProjectileLineageState _lineageState;
        private int _relayPlayerIndex = -1;
        private Item? _relaySourceItem;

        public override bool InstancePerEntity => true;

        public override void OnSpawn(Projectile projectile, IEntitySource source)
        {
            if (source is EntitySource_ProjectileSplit)
            {
                _lineageState = ProjectileLineageState.Settled;
                return;
            }

            Player ownerPlayer;
            Item? sourceItem;
            switch (source)
            {
                case IEntitySource_WithStatsFromItem { Player: { } itemOwner } itemSource:
                    ownerPlayer = itemOwner;
                    sourceItem = itemSource.Item;
                    break;

                case EntitySource_Parent { Entity: Projectile parentProj }:
                    if (!parentProj.TryGetGlobalProjectile(out ProjectileModifierGlobalProjectile parentGlobal))
                        return;

                    if (parentGlobal._lineageState == ProjectileLineageState.Settled)
                    {
                        _lineageState = ProjectileLineageState.Settled;
                        return;
                    }

                    if (parentGlobal._lineageState != ProjectileLineageState.SourceRelay || (uint)parentGlobal._relayPlayerIndex >= (uint)Main.maxPlayers
                        || Main.player[parentGlobal._relayPlayerIndex] is not { active: true } relayedPlayer)
                        return;

                    ownerPlayer = relayedPlayer;
                    sourceItem = parentGlobal._relaySourceItem;
                    break;

                case EntitySource_Parent { Entity: Player directOwner }:
                    ownerPlayer = directOwner;
                    sourceItem = null;
                    break;

                default:
                    return;
            }

            if (ownerPlayer is not { active: true })
                return;

            ProjectileModifierPolicy policy = ProjectileModifierRules.ResolvePolicy(projectile);
            if (policy == ProjectileModifierPolicy.Excluded)
                return;

            if (policy == ProjectileModifierPolicy.SourceRelay)
            {
                _lineageState = ProjectileLineageState.SourceRelay;
                _relayPlayerIndex = ownerPlayer.whoAmI;
                _relaySourceItem = sourceItem;
                return;
            }

            // 即便本帧没有修饰，也不允许后续子段补领新获得的修饰。
            _lineageState = ProjectileLineageState.Settled;
            ProjectileModifierContainer? playerContainer = ownerPlayer.GetModPlayer<ProjectileModifierModPlayer>().Container;
            ProjectileModifierContainer? itemContainer = sourceItem is { IsAir: false } && sourceItem.TryGetGlobalItem(out ProjectileModifierGlobalItem global) ? global.Container : null;
            if (playerContainer is not { HasActive: true } && itemContainer is not { HasActive: true })
                return;

            Span<int> splitBuffer = stackalloc int[ProjectileSplitModifier.MaxExtraSplitCount];
            var context = new ProjectileModifierContext(projectile, policy, ownerPlayer, sourceItem, splitBuffer);
            ulong currentTick = Main.GameUpdateCount;
            ReadOnlySpan<ProjectileModifierKind> orderedKinds = ProjectileModifierRegistry.OrderedKinds;
            for (int i = 0; i < orderedKinds.Length; i++)
                orderedKinds[i].ApplyFromContainers(playerContainer, itemContainer, ref context, currentTick);
        }
    }
}
