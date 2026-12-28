#nullable enable

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using Apotheosis.Runtime.Rendering.Commands;
using Apotheosis.Runtime.Rendering.Targets;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.DataStructures;
using Terraria.GameContent;

namespace Apotheosis.Runtime.Rendering.Players
{
    /// <summary>玩家 5 夹层虚拟主屏目标与 0-IL-Hook 哨兵分段重放管理模块。</summary>
    public sealed class PlayerLayerRenderModule
    {
        private const int MaxPlayerSlots = 256;
        private const int SentinelRectX = int.MinValue;

        private readonly object _lock = new();
        private readonly RenderTargetRegistration?[] _registrations = new RenderTargetRegistration?[MaxPlayerSlots * PlayerRenderSlotConstants.Count];
        private readonly ulong[] _activePlayerMask = new ulong[MaxPlayerSlots / 64];
        private int _registeredTotal;
        private readonly List<DrawData> _sliceScratch = new(64);
        private bool _hooked;

        internal int RegisteredCount => Volatile.Read(ref _registeredTotal);

        /// <summary>获取或惰性注册指定玩家与槽位对应的虚拟主屏渲染目标句柄。</summary>
        public RenderTargetHandle GetTarget(Player player, PlayerRenderSlot slot)
        {
            ArgumentNullException.ThrowIfNull(player);
            return GetTarget(player.whoAmI, slot);
        }

        /// <summary>按玩家索引获取或惰性注册指定槽位对应的虚拟主屏渲染目标句柄。</summary>
        public RenderTargetHandle GetTarget(int playerIndex, PlayerRenderSlot slot)
        {
            if ((uint)playerIndex >= (uint)MaxPlayerSlots)
                throw new ArgumentOutOfRangeException(nameof(playerIndex), playerIndex, $"玩家索引超出有效范围 [0, {MaxPlayerSlots - 1}]。");
            if ((uint)slot >= (uint)PlayerRenderSlotConstants.Count)
                throw new ArgumentOutOfRangeException(nameof(slot), slot, $"玩家渲染槽位超出有效范围 [0, {PlayerRenderSlotConstants.Count - 1}]。");
            if (RenderManager.IsUnloading)
                return RenderTargetHandle.Invalid;

            int index = GetFlatIndex(playerIndex, slot);
            RenderTargetRegistration? existing = Volatile.Read(ref _registrations[index]);
            if (existing is not null && existing.TryGetHandle(out RenderTargetHandle handle))
                return handle;

            lock (_lock)
            {
                if (RenderManager.IsUnloading)
                    return RenderTargetHandle.Invalid;

                existing = _registrations[index];
                if (existing is not null && existing.TryGetHandle(out handle))
                    return handle;

                bool hadStale = existing is not null;
                RenderTargetHandle created = RenderManager.Targets.RegisterVirtualMainScreen($"PlayerLayer:{playerIndex}:{(int)slot}", out RenderTargetRegistration registration);
                if (!created.IsValid)
                    return RenderTargetHandle.Invalid;

                Volatile.Write(ref _registrations[index], registration);
                if (!hadStale)
                    Interlocked.Increment(ref _registeredTotal);

                _activePlayerMask[playerIndex >> 6] |= 1UL << (playerIndex & 63);
                return created;
            }
        }

        /// <summary>尝试获取指定玩家与槽位已分配的虚拟主屏渲染目标句柄。</summary>
        public bool TryGetTarget(int playerIndex, PlayerRenderSlot slot, out RenderTargetHandle handle)
        {
            if ((uint)playerIndex < (uint)MaxPlayerSlots && (uint)slot < (uint)PlayerRenderSlotConstants.Count)
            {
                RenderTargetRegistration? reg = Volatile.Read(ref _registrations[GetFlatIndex(playerIndex, slot)]);
                if (reg is not null && reg.TryGetHandle(out handle))
                    return true;
            }

            handle = RenderTargetHandle.Invalid;
            return false;
        }

        /// <summary>释放指定玩家已分配的全部槽位虚拟目标句柄（幂等）。</summary>
        public void ReleasePlayer(int playerIndex)
        {
            if (Volatile.Read(ref _registeredTotal) == 0 || (uint)playerIndex >= (uint)MaxPlayerSlots)
                return;

            // 与 GetTarget() 保持同一严格无环锁序：PlayerLayer._lock -> RenderTargetModule._lock
            lock (_lock)
            {
                int baseIndex = playerIndex * PlayerRenderSlotConstants.Count;
                int count = 0;
                for (int i = 0; i < PlayerRenderSlotConstants.Count; i++)
                {
                    RenderTargetRegistration? reg = _registrations[baseIndex + i];
                    if (reg is null)
                        continue;

                    Volatile.Write(ref _registrations[baseIndex + i], null);
                    reg.Unregister();
                    count++;
                }

                _activePlayerMask[playerIndex >> 6] &= ~(1UL << (playerIndex & 63));
                if (count > 0)
                    Interlocked.Add(ref _registeredTotal, -count);
            }
        }

        /// <summary>扫描已登记玩家位图并回收失活玩家的全部虚拟主屏目标（联机兜底清理）。</summary>
        internal void CleanupInactivePlayers()
        {
            if (Volatile.Read(ref _registeredTotal) == 0)
                return;

            Player[]? players = Main.player;
            if (players is null)
                return;

            Span<int> inactivePlayers = stackalloc int[MaxPlayerSlots];
            int inactiveCount = 0;

            lock (_lock)
            {
                for (int wordIdx = 0; wordIdx < _activePlayerMask.Length; wordIdx++)
                {
                    ulong bits = _activePlayerMask[wordIdx];
                    while (bits != 0)
                    {
                        int bit = System.Numerics.BitOperations.TrailingZeroCount(bits);
                        bits &= bits - 1;
                        int playerIndex = (wordIdx << 6) | bit;
                        if ((uint)playerIndex >= (uint)players.Length || players[playerIndex] is not { active: true })
                            inactivePlayers[inactiveCount++] = playerIndex;
                    }
                }
            }

            for (int i = 0; i < inactiveCount; i++)
                ReleasePlayer(inactivePlayers[i]);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool HasPendingSlotCommands(int playerIndex, PlayerRenderSlot slot)
        {
            if (Volatile.Read(ref _registeredTotal) == 0 || (uint)playerIndex >= (uint)MaxPlayerSlots || (uint)slot >= (uint)PlayerRenderSlotConstants.Count)
                return false;

            RenderTargetRegistration? reg = Volatile.Read(ref _registrations[GetFlatIndex(playerIndex, slot)]);
            return reg is not null && reg.TryGetHandle(out RenderTargetHandle handle) && RenderManager.Commands.HasPendingCommands(handle);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool HasAnyPendingCommands(int playerIndex)
        {
            if (Volatile.Read(ref _registeredTotal) == 0 || (uint)playerIndex >= (uint)MaxPlayerSlots)
                return false;

            int baseIndex = playerIndex * PlayerRenderSlotConstants.Count;
            RenderCommandModule commands = RenderManager.Commands;
            for (int i = 0; i < PlayerRenderSlotConstants.Count; i++)
            {
                RenderTargetRegistration? reg = Volatile.Read(ref _registrations[baseIndex + i]);
                if (reg is not null && reg.TryGetHandle(out RenderTargetHandle handle) && commands.HasPendingCommands(handle))
                    return true;
            }

            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static bool IsRealWorldPlayer(Player? player)
        {
            // 仅放行 Main.player 同引用实体，过滤 TEDisplayDoll 人偶及 UI 假 Player
            return player is { active: true }
                && Main.player is { } players
                && (uint)player.whoAmI < (uint)players.Length
                && ReferenceEquals(players[player.whoAmI], player);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static DrawData CreateSentinel(Texture2D pixel, PlayerRenderSlot slot)
            => new(pixel, Vector2.Zero, new Rectangle(SentinelRectX, (int)slot, 0, 0), Color.Transparent);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static bool TryGetSentinelSlot(in DrawData data, Texture2D? magicPixel, out PlayerRenderSlot slot)
        {
            if (magicPixel is not null
                && ReferenceEquals(data.texture, magicPixel)
                && data.sourceRect is { X: SentinelRectX, Width: 0, Height: 0 } rect
                && (uint)rect.Y < (uint)PlayerRenderSlotConstants.Count)
            {
                slot = (PlayerRenderSlot)rect.Y;
                return true;
            }

            slot = default;
            return false;
        }

        internal void Load()
        {
            if (Main.dedServ)
                return;

            lock (_lock)
            {
                if (_hooked)
                    return;

                On_PlayerDrawLayers.DrawPlayer_RenderAllLayers += Hook_DrawPlayer_RenderAllLayers;
                _hooked = true;
            }
        }

        internal void Unhook()
        {
            lock (_lock)
            {
                if (!_hooked)
                    return;

                On_PlayerDrawLayers.DrawPlayer_RenderAllLayers -= Hook_DrawPlayer_RenderAllLayers;
                _hooked = false;
            }
        }

        internal void Clear()
        {
            // 与 GetTarget() 保持同一严格无环锁序：PlayerLayer._lock -> RenderTargetModule._lock
            lock (_lock)
            {
                for (int i = 0; i < _registrations.Length; i++)
                {
                    RenderTargetRegistration? reg = _registrations[i];
                    if (reg is null)
                        continue;

                    Volatile.Write(ref _registrations[i], null);
                    reg.Unregister();
                }

                Array.Clear(_activePlayerMask);
                Volatile.Write(ref _registeredTotal, 0);
            }
        }

        internal void Unload()
        {
            Unhook();
            Clear();
        }

        internal void ExecuteSlicedDraw(ref PlayerDrawSet drawInfo, Texture2D? magicPixel, On_PlayerDrawLayers.orig_DrawPlayer_RenderAllLayers orig,
            int playerIndex, Action<int, PlayerRenderSlot>? flushSlotOverride = null)
        {
            List<DrawData>? originalCache = drawInfo.DrawDataCache;
            if (originalCache is null || originalCache.Count == 0)
            {
                orig(ref drawInfo);
                return;
            }

            Span<int> sentinelIndices = stackalloc int[PlayerRenderSlotConstants.Count];
            Span<PlayerRenderSlot> sentinelSlots = stackalloc PlayerRenderSlot[PlayerRenderSlotConstants.Count];
            int sentinelCount = 0;

            ReadOnlySpan<DrawData> cacheSpan = CollectionsMarshal.AsSpan(originalCache);
            for (int i = 0; i < cacheSpan.Length; i++)
            {
                if (TryGetSentinelSlot(in cacheSpan[i], magicPixel, out PlayerRenderSlot slot) && sentinelCount < PlayerRenderSlotConstants.Count)
                {
                    sentinelIndices[sentinelCount] = i;
                    sentinelSlots[sentinelCount] = slot;
                    sentinelCount++;
                }
            }

            if (sentinelCount == 0)
            {
                orig(ref drawInfo);
                return;
            }

            int originalProjPos = drawInfo.projectileDrawPosition;
            bool heldProjHandled = false;
            int sliceStart = 0;

            try
            {
                for (int s = 0; s < sentinelCount; s++)
                {
                    int sentinelIdx = sentinelIndices[s];
                    _sliceScratch.Clear();
                    for (int j = sliceStart; j < sentinelIdx; j++)
                        _sliceScratch.Add(originalCache[j]);

                    // 手持弹幕位置仅认领一次（含恰好落在哨兵下标处），防止跨段双绘
                    if (!heldProjHandled && originalProjPos >= sliceStart && originalProjPos <= sentinelIdx)
                    {
                        drawInfo.projectileDrawPosition = originalProjPos - sliceStart;
                        heldProjHandled = true;
                    }
                    else
                    {
                        drawInfo.projectileDrawPosition = -1;
                    }

                    if (_sliceScratch.Count > 0 || drawInfo.projectileDrawPosition >= 0)
                    {
                        drawInfo.DrawDataCache = _sliceScratch;
                        orig(ref drawInfo);
                    }

                    if (flushSlotOverride is not null)
                        flushSlotOverride(playerIndex, sentinelSlots[s]);
                    else
                        FlushPlayerSlot(playerIndex, sentinelSlots[s]);

                    sliceStart = sentinelIdx + 1;
                }

                int totalCount = originalCache.Count;
                _sliceScratch.Clear();
                for (int j = sliceStart; j < totalCount; j++)
                    _sliceScratch.Add(originalCache[j]);

                if (!heldProjHandled && originalProjPos >= sliceStart && originalProjPos <= totalCount)
                {
                    drawInfo.projectileDrawPosition = originalProjPos - sliceStart;
                    heldProjHandled = true;
                }
                else
                {
                    drawInfo.projectileDrawPosition = -1;
                }

                if (_sliceScratch.Count > 0 || drawInfo.projectileDrawPosition >= 0)
                {
                    drawInfo.DrawDataCache = _sliceScratch;
                    orig(ref drawInfo);
                }
            }
            finally
            {
                _sliceScratch.Clear();
                drawInfo.DrawDataCache = originalCache;
                drawInfo.projectileDrawPosition = originalProjPos;
            }
        }

        private void Hook_DrawPlayer_RenderAllLayers(On_PlayerDrawLayers.orig_DrawPlayer_RenderAllLayers orig, ref PlayerDrawSet drawInfo)
        {
            if (Main.dedServ
                || RenderManager.IsUnloading
                || Main.gameMenu
                || Volatile.Read(ref _registeredTotal) == 0
                || drawInfo.shadow != 0f
                || drawInfo.headOnlyRender
                || !IsRealWorldPlayer(drawInfo.drawPlayer))
            {
                orig(ref drawInfo);
                return;
            }

            int whoAmI = drawInfo.drawPlayer.whoAmI;
            if (!HasAnyPendingCommands(whoAmI))
            {
                orig(ref drawInfo);
                return;
            }

            ExecuteSlicedDraw(ref drawInfo, TextureAssets.MagicPixel?.Value, orig, whoAmI);
        }

        private void FlushPlayerSlot(int playerIndex, PlayerRenderSlot slot)
        {
            RenderTargetRegistration? reg = Volatile.Read(ref _registrations[GetFlatIndex(playerIndex, slot)]);
            if (reg is not null && reg.TryGetHandle(out RenderTargetHandle slotTarget) && RenderManager.Commands.HasPendingCommands(slotTarget))
                FlushSlotAndRestoreSpriteBatch(slotTarget);
        }

        private static void FlushSlotAndRestoreSpriteBatch(RenderTargetHandle slotTarget)
        {
            try
            {
                RenderManager.FlushSafe(slotTarget);
            }
            finally
            {
                RestoreSpriteBatchState();
            }
        }

        private static void RestoreSpriteBatchState()
        {
            // FlushSafe 会改写 GraphicsDevice 状态与着色器，刷出后须恢复 FNA SpriteBatch 状态供后续切片继续绘制
            if (Main.spriteBatch is { } sb)
                PrepSpriteBatchRenderState(sb);

            if (Main.pixelShader?.CurrentTechnique?.Passes is { Count: > 0 } passes)
                passes[0].Apply();
        }

        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "PrepRenderState")]
        private static extern void PrepSpriteBatchRenderState(SpriteBatch spriteBatch);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int GetFlatIndex(int playerIndex, PlayerRenderSlot slot) => playerIndex * PlayerRenderSlotConstants.Count + (int)slot;
    }
}
