#nullable enable

using System;
using System.Collections.Generic;
using Apotheosis.Runtime.Animation.Skeleton.Adapters;
using Apotheosis.Runtime.Foundation.Transform;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using ReLogic.Content;
using Terraria;
using Terraria.DataStructures;
using Terraria.GameContent;
using Terraria.ModLoader;

namespace Apotheosis.Runtime.Animation.Hosting
{
    /// <summary>挂接原版人物绘制钩子，负责裸腿皮肤层错位校准与整身挤压拉伸。</summary>
    public sealed class PlayerAnimationRenderSystem : ModSystem
    {
        private const int BareLegSkinTextureSlot = 10;
        private const VanillaPlayerParts LegSkinFixParts = VanillaPlayerParts.Legs | VanillaPlayerParts.Body;

        private static readonly object LifecycleLock = new();
        private static volatile bool _unloading;
        private static bool _hooked;

        /// <summary>注册原版人物绘制挂钩并重置卸载态。</summary>
        public override void Load()
        {
            bool shouldHook;
            lock (LifecycleLock)
            {
                _unloading = false;
                shouldHook = !Main.dedServ && !_hooked;
            }

            if (shouldHook)
            {
                On_PlayerDrawLayers.DrawPlayer_12_Skin += Hook_DrawPlayer_12_Skin;
                On_PlayerDrawLayers.DrawPlayer_TransformDrawData += Hook_DrawPlayer_TransformDrawData;
                lock (LifecycleLock)
                {
                    _hooked = true;
                }
            }
        }

        /// <summary>摘除挂钩并与可能仍在主线程执行的绘制回调串行化。</summary>
        public override void Unload()
        {
            // 先置位卸载标记并借锁等待主线程在途回调退出，再在锁外摘除挂钩避免与 Detour 内部锁死锁。
            _unloading = true;

            bool shouldUnhook;
            lock (LifecycleLock)
            {
                shouldUnhook = _hooked;
                _hooked = false;
            }

            if (shouldUnhook)
            {
                On_PlayerDrawLayers.DrawPlayer_12_Skin -= Hook_DrawPlayer_12_Skin;
                On_PlayerDrawLayers.DrawPlayer_TransformDrawData -= Hook_DrawPlayer_TransformDrawData;
            }

            ReleaseAllPlayerSocketTransforms(TransformCleanupReason.WorldUnload);
        }

        /// <inheritdoc/>
        public override void PostUpdatePlayers()
        {
            if (Main.gameMenu || Main.player is null)
                return;

            int count = Math.Min(Main.maxPlayers, Main.player.Length);
            for (int i = 0; i < count; i++)
            {
                Player? player = Main.player[i];
                if (player is not null && !player.active && player.TryGetModPlayer(out PlayerAnimationModPlayer modPlayer) && modPlayer.HasRuntime)
                    modPlayer.ReleaseRigSocketTransforms(TransformCleanupReason.Manual);
            }
        }

        /// <inheritdoc/>
        public override void OnWorldUnload() => ReleaseAllPlayerSocketTransforms(TransformCleanupReason.WorldUnload);

        private static void ReleaseAllPlayerSocketTransforms(TransformCleanupReason reason)
        {
            if (Main.player is null)
                return;

            for (int i = 0; i < Main.player.Length; i++)
            {
                Player? player = Main.player[i];
                if (player is not null && player.TryGetModPlayer(out PlayerAnimationModPlayer modPlayer) && modPlayer.HasRuntime)
                    modPlayer.ReleaseRigSocketTransforms(reason);
            }
        }

        private static void Hook_DrawPlayer_12_Skin(On_PlayerDrawLayers.orig_DrawPlayer_12_Skin orig, ref PlayerDrawSet drawInfo)
        {
            // 热路径前置零分配拦截：卸载态、专用服、仅头像渲染、残影、坐姿或空图元列表直接透传 orig。
            if (_unloading || Main.dedServ || drawInfo.headOnlyRender || drawInfo.shadow != 0f || drawInfo.isSitting || drawInfo.drawPlayer is null || drawInfo.DrawDataCache is null)
            {
                orig(ref drawInfo);
                return;
            }

            // 仅在玩家已懒初始化骨架且本帧驱动了腿部或躯干时参与校准，绝不触发懒创建，且严禁持锁调用 orig。
            if (!ShouldFixBareLegSkin(drawInfo.drawPlayer))
            {
                orig(ref drawInfo);
                return;
            }

            int startIndex = drawInfo.DrawDataCache.Count;
            orig(ref drawInfo);

            if (_unloading)
                return;

            lock (LifecycleLock)
            {
                if (!_unloading)
                    FixBareLegSkinDrawData(ref drawInfo, startIndex);
            }
        }

        private static void Hook_DrawPlayer_TransformDrawData(On_PlayerDrawLayers.orig_DrawPlayer_TransformDrawData orig, ref PlayerDrawSet drawInfo)
        {
            // 热路径前置零分配拦截：卸载态、专用服、仅头像渲染、残影或空图元列表直接透传 orig。
            if (!_unloading && !Main.dedServ && !drawInfo.headOnlyRender && drawInfo.shadow == 0f && drawInfo.drawPlayer is not null && drawInfo.DrawDataCache is { Count: > 0 })
            {
                lock (LifecycleLock)
                {
                    if (!_unloading)
                        ApplyPlayerDrawScale(ref drawInfo);
                }
            }

            orig(ref drawInfo);
        }

        private static bool ShouldFixBareLegSkin(Player drawPlayer)
        {
            if (!drawPlayer.TryGetModPlayer(out PlayerAnimationModPlayer? modPlayer) || modPlayer is null)
                return false;

            return modPlayer.TryGetRig(out VanillaPlayerRig? rig) && (rig.ActiveParts & LegSkinFixParts) != 0;
        }

        private static void FixBareLegSkinDrawData(ref PlayerDrawSet drawInfo, int startIndex)
        {
            List<DrawData>? cache = drawInfo.DrawDataCache;
            Player? drawPlayer = drawInfo.drawPlayer;
            if (cache is null || drawPlayer is null || drawInfo.isSitting || startIndex < 0 || startIndex >= cache.Count)
                return;

            Asset<Texture2D>[,]? playerTextures = TextureAssets.Players;
            int skinVar = drawInfo.skinVar;
            if (playerTextures is null || (uint)skinVar >= (uint)playerTextures.GetLength(0) || playerTextures.GetLength(1) <= BareLegSkinTextureSlot)
                return;

            Asset<Texture2D>? legSkinAsset = playerTextures[skinVar, BareLegSkinTextureSlot];
            if (legSkinAsset is null || !legSkinAsset.IsLoaded)
                return;

            Texture2D? legSkinTexture = legSkinAsset.Value;
            if (legSkinTexture is null)
                return;

            // DrawPlayer_12_Skin(_Composite) 误用 bodyFrame 尺寸、bodyPosition + (bodyFrame.Width/2, bodyFrame.Height/2) 与 origin = bodyVect 绘制裸腿皮肤；
            // DrawPlayer_13_Leggings 在正/倒重力下均用 legFrame 尺寸、legPosition + legVect 与 origin = legVect（垂直翻转仅交换 UV，不改变 origin/position）。
            Vector2 frameBaseDelta = Vector2.Zero;
            if (drawPlayer.bodyFrame.Width != drawPlayer.legFrame.Width || drawPlayer.bodyFrame.Height != drawPlayer.legFrame.Height)
            {
                float screenX = drawInfo.Position.X - Main.screenPosition.X;
                float screenY = drawInfo.Position.Y - Main.screenPosition.Y;
                float halfPlayerWidth = drawPlayer.width / 2;
                frameBaseDelta = new Vector2(
                    (int)(screenX - (drawPlayer.legFrame.Width / 2) + halfPlayerWidth) - (int)(screenX - (drawPlayer.bodyFrame.Width / 2) + halfPlayerWidth),
                    (int)(screenY + drawPlayer.height - drawPlayer.legFrame.Height + 4f) - (int)(screenY + drawPlayer.height - drawPlayer.bodyFrame.Height + 4f));
            }

            Vector2 bodyHalfFrame = new(drawPlayer.bodyFrame.Width / 2, drawPlayer.bodyFrame.Height / 2);
            Vector2 positionDelta = frameBaseDelta + (drawPlayer.legPosition - drawPlayer.bodyPosition) + (drawInfo.legVect - bodyHalfFrame);

            int count = cache.Count;
            for (int i = startIndex; i < count; i++)
            {
                DrawData data = cache[i];
                // 兼容退场守卫：若其他 Mod 或未来 tML 已将裸腿皮肤 origin 修正为 legVect，此处自动不命中，避免双重偏移。
                if (data.texture != legSkinTexture || data.origin != drawInfo.bodyVect)
                    continue;

                data.position += positionDelta;
                data.origin = drawInfo.legVect;
                cache[i] = data;
            }
        }

        private static void ApplyPlayerDrawScale(ref PlayerDrawSet drawInfo)
        {
            Player? drawPlayer = drawInfo.drawPlayer;
            if (drawPlayer is null || !drawPlayer.TryGetModPlayer(out PlayerAnimationModPlayer? modPlayer) || modPlayer is null)
                return;

            // 仅在玩家已懒初始化骨架且本帧驱动了整身缩放时修改 DrawDataCache，绝不触发懒创建。
            if (modPlayer.TryGetRig(out VanillaPlayerRig? rig) && (rig.ActiveParts & VanillaPlayerParts.RootScale) != 0)
                rig.ApplyDrawScale(ref drawInfo);
        }
    }
}
