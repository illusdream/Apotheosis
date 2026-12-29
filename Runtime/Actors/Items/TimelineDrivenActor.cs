#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Apotheosis.Runtime.Animation;
using Apotheosis.Runtime.Animation.Hosting;
using Apotheosis.Runtime.Animation.Skeleton.Adapters;
using Apotheosis.Runtime.Entities;
#if DEBUG
using Apotheosis.Runtime.Foundation.Serialization.Hosting;
using Terraria.ModLoader;
#endif
using Apotheosis.Runtime.Foundation.Transform;
using Apotheosis.Runtime.Timeline;
using Apotheosis.Runtime.Utils;
using Microsoft.Xna.Framework;
using Terraria;

namespace Apotheosis.Runtime.Actors.Items
{
    /// <summary>由时间轴驱动人物动画、使用锁、原版发射与物品变换的手持 Actor 基类。</summary>
    public class TimelineDrivenActor : HeldItemActor
    {
        private struct CachedTimelineEntry
        {
            public TimelineAsset Asset;
            public TimelineRuntime Runtime;
        }

        private readonly List<CachedTimelineEntry> _cachedTimelines = new(4);
#if DEBUG
        private int _cacheEpoch = JsonAssetManager.ReloadEpoch;
#endif

        private ItemTimelineInput? _timelineInput;
        private PlayerTimelineInput? _playerTimelineInput;

        private int _lockDepth;
        private int _playVersion;
        private bool _startedThisFrame;
        private bool _hasPendingVanillaUse;
        // 零分配单令牌挂点覆写：仅持有当前生效覆写令牌与名称，旧窗口晚退出不会冲掉新窗口。
        private int _attachSocketOverrideToken;
        private int _nextAttachSocketToken;
        private string? _attachSocketOverrideName;

        public TimelineDrivenActor(Player player, Item item) : base(player, item) { }

        /// <summary>挂载在当前 Actor 上的根变换组件。</summary>
        public TransformComponent? Transform { get; private set; }

        /// <summary>物品自身直接持有的动画运行时。</summary>
        public AnimationRuntime ItemAnimation { get; } = new();

        /// <summary>当前正在或最近播放的时间轴运行时。</summary>
        public TimelineRuntime? ActiveTimeline { get; private set; }

        /// <summary>当前时间轴运行时对应的资产引用。</summary>
        public TimelineAsset? ActiveTimelineAsset => ActiveTimeline?.Asset;

        /// <summary>当前是否有时间轴处于播放状态。</summary>
        public bool IsTimelinePlaying => ActiveTimeline is { State: TimelinePlayState.Playing };

        /// <summary>当前是否处于使用锁窗口内。</summary>
        public bool IsInUseLock => _lockDepth > 0;

        /// <summary>默认自动挂载的玩家骨架挂点名称；返回空值时跳过父子级挂接并回退手工同步。</summary>
        protected virtual string? AttachPlayerSocketName => VanillaPlayerRig.SocketFrontHand;

        protected internal override void Build()
        {
            ComponentHandle<TransformComponent> handle = ActorSystem.AddComponent<TransformComponent>(Handle);
            if (handle.TryGet(out TransformComponent? transform))
            {
                Transform = transform;
                // 玩家挂点释放时仅将物品脱离至世界根，防止级联销毁由 HeldItemActorModPlayer 托管的物品 Actor。
                if (transform.TryGetNode(out ActorTransformNode? node))
                    node.ParentCleanupPolicy = TransformParentCleanupPolicy.DetachToWorld;
            }
        }

        /// <summary>创建当前 Actor 暴露给时间轴的输入集合实例，子类可覆写以返回派生输入类型。</summary>
        protected virtual ItemTimelineInput CreateTimelineInput() => new(this);

        /// <summary>获取或懒初始化当前 Actor 的时间轴输入集合。</summary>
        public ItemTimelineInput GetOrCreateTimelineInput() => _timelineInput ??= CreateTimelineInput();

        /// <summary>供子类在首次构建时间轴运行时绑定自定义输入集合。</summary>
        protected virtual void BindTimelineInputs(TimelineRuntime runtime) { }

        /// <summary>按资产引用缓存并播放指定时间轴。</summary>
        public bool PlayTimeline(TimelineAsset asset, float speed = 1f, bool restoreOnComplete = false)
        {
            ArgumentNullException.ThrowIfNull(asset);
            if (!IsAlive || !IsEnabled)
                return false;

            int targetVersion = ++_playVersion;
            _hasPendingVanillaUse = false;

            if (ActiveTimeline is not null)
            {
                // 无论旧时间轴处于 Playing/Paused/Completed 均统一 Stop(true)，复位动画轨道并闭合残留窗口。
                TimelineRuntime previous = ActiveTimeline;
                ActiveTimeline = null;
                previous.Stop(restoreInitial: true);

                // 若 OnExit 回调内已重入发起新的 PlayTimeline/CancelTimeline 或触发失活/销毁，中止当前外层启动。
                if (_playVersion != targetVersion || !IsAlive || !IsEnabled)
                    return false;
            }

            TimelineRuntime runtime = GetOrCreateTimelineRuntime(asset);
            runtime.Speed = float.IsFinite(speed) && speed > 0f ? speed : 1f;
            runtime.RestoreOnComplete = restoreOnComplete;
            ActiveTimeline = runtime;
            _startedThisFrame = true;
            runtime.Play(0f);
            return _playVersion == targetVersion && IsAlive && IsEnabled;
        }

        /// <summary>响应原版物品使用；默认无操作，由子类覆写并按需调度时间轴。</summary>
        public virtual bool OnItemUse() => false;

        internal bool TryHandleItemUse()
        {
            if (!OnItemUse())
                return false;

            if (_lockDepth == 0)
                _hasPendingVanillaUse = true;

            return true;
        }

        /// <summary>取消当前时间轴并释放使用锁；空闲状态下直接早退。</summary>
        public void CancelTimeline(bool restoreInitial = true)
        {
            // 空闲早退：避免未激活武器在切格进入 OnDisable 时干扰新切换武器的原版状态或人物混合器。
            if (ActiveTimeline is null && _lockDepth == 0 && !_startedThisFrame && !_hasPendingVanillaUse)
                return;

            int cancelVersion = ++_playVersion;
            TimelineRuntime? current = ActiveTimeline;
            ActiveTimeline = null;
            _startedThisFrame = false;
            bool hadLock = _lockDepth > 0;
            bool hadPendingVanillaUse = _hasPendingVanillaUse;
            _hasPendingVanillaUse = false;

            if (current is not null)
            {
                current.Stop(restoreInitial);
                if (_playVersion != cancelVersion)
                    return;
            }

            if (_lockDepth != 0 || hadLock || hadPendingVanillaUse)
            {
                _lockDepth = 0;
                ReleaseLockFromPlayer();
            }

            if (restoreInitial)
            {
                // 立刻刷新混合器并写回原版人物，避免在 PostUpdatePlayers 等晚于动画步进的时机取消后多画 1 帧旧姿势。
                if (Player is not null && Player.TryGetModPlayer(out PlayerAnimationModPlayer animPlayer) && animPlayer.TryGetRuntime(out AnimationRuntime? playerAnim))
                {
                    playerAnim.Mixer.Update(0f);
                    playerAnim.Evaluate();
                    if (animPlayer.TryGetRig(out VanillaPlayerRig? rig))
                    {
                        rig.Pose.UpdateWorldTransforms();
                        rig.ApplyToPlayer(Player, playerAnim.Mixer);
                        rig.SyncHandSocketTransforms(Player);
                    }
                }

                ItemAnimation.Stop(restoreInitial: true);
            }
        }

        /// <summary>取消当前播放并清空按资产缓存的时间轴运行时。</summary>
        public void ClearTimelineCache()
        {
            CancelTimeline(restoreInitial: true);
            _cachedTimelines.Clear();
#if DEBUG
            _cacheEpoch = JsonAssetManager.ReloadEpoch;
#endif
        }

        /// <summary>临时覆写物品挂载的玩家骨架挂点名，返回用于精准撤销的非零令牌；目标挂点无效时返回 <c>0</c> 且不修改原覆写状态。</summary>
        public int SetAttachSocketOverride(string socketName)
        {
            if (string.IsNullOrEmpty(socketName) || Transform is null || !Transform.TryGetNode(out ActorTransformNode? node)
                || !TryGetValidPlayer(out Player? player) || !player.TryGetModPlayer(out PlayerAnimationModPlayer animPlayer))
                return 0;

            VanillaPlayerRig rig = animPlayer.GetOrCreateRig();
            rig.EnsureSyncedFromPlayer(player);

            TransformHandle socketHandle = rig.Pose.GetOrCreateSocketTransform(socketName);
            if (!socketHandle.TryGetNode(out TransformNode? socketNode))
            {
#if DEBUG
                ModContent.GetInstance<global::Apotheosis.Apotheosis>()?.Logger.Warn($"[TimelineDrivenActor] 玩家骨架挂点 \"{socketName}\" 不存在（物品 {GetType().Name}）。");
#endif
                return 0;
            }

            rig.SyncHandSocketTransforms(player);
            int token = unchecked(++_nextAttachSocketToken);
            if (token == 0)
                token = ++_nextAttachSocketToken;

            _attachSocketOverrideToken = token;
            _attachSocketOverrideName = socketName;
            node.SetParent(socketNode, worldPositionStays: false);
            node.LocalTransform = Transform3D.Identity;
            return token;
        }

        /// <summary>撤销匹配令牌的玩家挂点覆写并还原默认挂点；令牌为 <c>0</c> 或已被新覆写取代时忽略。</summary>
        public void ClearAttachSocketOverride(int token)
        {
            if (token == 0 || _attachSocketOverrideToken != token)
                return;

            _attachSocketOverrideToken = 0;
            _attachSocketOverrideName = null;
            AttachToActivePlayerSocket();
        }

        protected internal override void OnEnable() => AttachToActivePlayerSocket();

        protected internal override void OnDisable()
        {
            CancelTimeline(restoreInitial: true);
            _attachSocketOverrideToken = 0;
            _attachSocketOverrideName = null;
            Transform?.Node?.SetParent(null, worldPositionStays: false);
        }

        protected internal override void OnDestroy()
        {
            CancelTimeline(restoreInitial: true);
            _attachSocketOverrideToken = 0;
            _attachSocketOverrideName = null;
            Transform?.Node?.SetParent(null, worldPositionStays: false);
            _cachedTimelines.Clear();
            _playerTimelineInput = null;
#if DEBUG
            _cacheEpoch = JsonAssetManager.ReloadEpoch;
#endif
            Transform = null;
        }

        protected internal override void OnHeldPostItemCheck(float deltaTime)
        {
            Player player = Player;
            if (player.dead || player.ghost || player.CCed)
            {
                CancelTimeline(restoreInitial: true);
                return;
            }

            int versionBeforeTick = _playVersion;
            bool startedBeforeTick = _startedThisFrame;
            if (ActiveTimeline is { State: TimelinePlayState.Playing } timeline)
                timeline.Tick(deltaTime);

            if (versionBeforeTick == _playVersion)
            {
                _startedThisFrame = false;
                if (startedBeforeTick && _lockDepth == 0 && _hasPendingVanillaUse)
                {
                    // 是否处于 UseLockWindow 内是唯一锁定真源：原版 UseItem 起手且首帧无锁窗时立即解除原版计时。
                    _hasPendingVanillaUse = false;
                    ReleaseLockFromPlayer();
                }
            }

            if (_lockDepth > 0)
                MaintainVanillaLock();
        }

        protected internal override void OnHeldPostPlayerAnimation(float deltaTime)
        {
            // 已挂接玩家挂点时由父节点 WorldMatrix 自动惰性传递，仅在无父节点时回退手工同步。
            if (Transform?.Node?.Parent is null)
            {
                Player.GetAnimationPlayer().TryGetRig(out VanillaPlayerRig? rig);
                SyncItemTransform(rig);
            }

            ItemAnimation.Step(deltaTime);
        }

        /// <summary>在玩家动画推进后同步物品根变换的位置与朝向/拉伸缩放。</summary>
        protected virtual void SyncItemTransform(VanillaPlayerRig? rig)
        {
            if (Transform is null || !Transform.TryGetNode(out ActorTransformNode? node))
                return;

            Player player = Player;
            float dirSign = player.direction < 0 ? -1f : 1f;
            float gravSign = player.gravDir < 0f ? -1f : 1f;

            if (rig is not null)
            {
                Vector2 handWorld = ResolveFallbackSocketWorld(player, rig);
                Vector2 rootScale = rig.ActiveRootScale;
                node.WorldPosition2D = handWorld;
                node.LocalScale2D = new Vector2(dirSign * rootScale.X, gravSign * rootScale.Y);
            }
            else
            {
                Vector2 center = player.MountedCenter;
                center.Y += player.gfxOffY;
                node.WorldPosition2D = center;
                node.LocalScale2D = new Vector2(dirSign, gravSign);
            }
        }

        /// <summary>进入一层使用锁计数并维持原版使用锁。</summary>
        public void EnterUseLock()
        {
            _lockDepth++;
            _hasPendingVanillaUse = false;
            MaintainVanillaLock();
        }

        /// <summary>在存在活跃使用锁期间持续维持原版使用锁。</summary>
        public void MaintainUseLock()
        {
            if (_lockDepth > 0)
                MaintainVanillaLock();
        }

        /// <summary>退出一层使用锁计数，归零时立即释放原版玩家使用锁。</summary>
        public void ExitUseLock()
        {
            if (_lockDepth <= 0)
                return;

            _lockDepth--;
            if (_lockDepth == 0)
                ReleaseLockFromPlayer();
        }

        /// <summary>通过原版完整发射管线触发一次武器发射。</summary>
        public virtual bool TriggerVanillaShoot(float damageScale = 1f, float knockBackScale = 1f, float speedScale = 1f, float spreadRadians = 0f, int? projTypeOverride = null)
            => ItemUtils.TriggerVanillaShoot(Player, Item, GetShootOrigin(), GetShootDirection(),
                projTypeOverride: projTypeOverride, damageScale: damageScale, knockBackScale: knockBackScale, speedScale: speedScale, spreadRadians: spreadRadians);

        /// <summary>可选覆写原版发射起点世界坐标（返回 <c>null</c> 使用原版默认起点）。</summary>
        public virtual Vector2? GetShootOrigin() => null;

        /// <summary>可选覆写原版发射方向向量（返回 <c>null</c> 使用原版朝向鼠标方向）。</summary>
        public virtual Vector2? GetShootDirection() => null;

        /// <summary>按挂点名解析对应变换节点；未指定或不存在时回退至物品根变换节点。</summary>
        public virtual TransformNode? ResolveSocketOrRootTransform(string? socketName)
            => Transform is { NodeHandle: var handle } && handle.TryGetNode(out TransformNode? node) ? node : null;

        private Vector2 ResolveFallbackSocketWorld(Player player, VanillaPlayerRig rig)
        {
            string? activeSocket = _attachSocketOverrideToken != 0 ? _attachSocketOverrideName : AttachPlayerSocketName;
            if (string.Equals(activeSocket, VanillaPlayerRig.SocketBackHand, StringComparison.Ordinal))
                return rig.GetBackHandWorld(player);

            if (string.IsNullOrEmpty(activeSocket) || string.Equals(activeSocket, VanillaPlayerRig.SocketFrontHand, StringComparison.Ordinal))
                return rig.GetFrontHandWorld(player);

            if (rig.Pose.Asset.TryGetSocketIndex(activeSocket, out int socketIndex))
                return rig.GetSocketWorld2D(socketIndex);

            return rig.GetFrontHandWorld(player);
        }

        private void AttachToActivePlayerSocket()
        {
            if (Transform is null || !Transform.TryGetNode(out ActorTransformNode? node))
                return;

            bool isOverride = _attachSocketOverrideToken != 0;
            string? socketName = isOverride ? _attachSocketOverrideName : AttachPlayerSocketName;
            if (!TryGetValidPlayer(out Player? player))
            {
                node.SetParent(null, worldPositionStays: false);
                return;
            }

            if (string.IsNullOrEmpty(socketName))
            {
                node.SetParent(null, worldPositionStays: false);
                VanillaPlayerRig? fallbackRig = null;
                if (player.TryGetModPlayer(out PlayerAnimationModPlayer fallbackAnimPlayer) && fallbackAnimPlayer.TryGetRig(out VanillaPlayerRig? existingRig))
                {
                    existingRig.EnsureSyncedFromPlayer(player);
                    fallbackRig = existingRig;
                }
                SyncItemTransform(fallbackRig);
                return;
            }

            if (!player.TryGetModPlayer(out PlayerAnimationModPlayer animPlayer))
            {
                node.SetParent(null, worldPositionStays: false);
                SyncItemTransform(null);
                return;
            }

            VanillaPlayerRig rig = animPlayer.GetOrCreateRig();
            rig.EnsureSyncedFromPlayer(player);

            TransformHandle socketHandle = rig.Pose.GetOrCreateSocketTransform(socketName);
            if (socketHandle.TryGetNode(out TransformNode? socketNode))
            {
                rig.SyncHandSocketTransforms(player);
                node.SetParent(socketNode, worldPositionStays: false);
                node.LocalTransform = Transform3D.Identity;
                return;
            }

#if DEBUG
            ModContent.GetInstance<global::Apotheosis.Apotheosis>()?.Logger.Warn($"[TimelineDrivenActor] 玩家骨架挂点 \"{socketName}\" 不存在（物品 {GetType().Name}）。");
#endif
            // 覆写挂点名无效时保留原父节点避免丢飞；默认挂点名无效时脱离父节点并立刻同步到玩家位置，防止首帧停留在原点。
            if (!isOverride)
            {
                node.SetParent(null, worldPositionStays: false);
                SyncItemTransform(rig);
            }
        }

        private bool TryGetValidPlayer([NotNullWhen(true)] out Player? player)
        {
            if (Main.player is not null && (uint)PlayerIndex < (uint)Main.player.Length)
            {
                player = Main.player[PlayerIndex];
                return player is not null;
            }

            player = null;
            return false;
        }

        private TimelineRuntime GetOrCreateTimelineRuntime(TimelineAsset asset)
        {
#if DEBUG
            if (_cacheEpoch != JsonAssetManager.ReloadEpoch)
            {
                _cachedTimelines.Clear();
                _cacheEpoch = JsonAssetManager.ReloadEpoch;
            }
#endif
            PlayerTimelineInput? playerInput = GetOrCreatePlayerTimelineInput();
            for (int i = 0; i < _cachedTimelines.Count; i++)
            {
                CachedTimelineEntry entry = _cachedTimelines[i];
                if (!ReferenceEquals(entry.Asset, asset))
                    continue;

                // 依托 BindInput 同引用短路，且玩家宿主变空时同步解绑旧输入。
                entry.Runtime.TryBindInput(PlayerTimelineInput.DefaultId, playerInput);
                return entry.Runtime;
            }

            TimelineRuntime runtime = new(asset);
            runtime.TryBindInput(ItemTimelineInput.DefaultId, GetOrCreateTimelineInput());
            if (playerInput is not null)
                runtime.TryBindInput(PlayerTimelineInput.DefaultId, playerInput);
            BindTimelineInputs(runtime);

            _cachedTimelines.Add(new CachedTimelineEntry { Asset = asset, Runtime = runtime });
            return runtime;
        }

        private PlayerTimelineInput? GetOrCreatePlayerTimelineInput()
        {
            if (!TryGetValidPlayer(out Player? player))
                return null;

            PlayerHandle handle = player.GetHandle();
            if (!handle.HasValue)
                return null;

            if (_playerTimelineInput is null || _playerTimelineInput.Handle != handle)
                _playerTimelineInput = new PlayerTimelineInput(handle);

            return _playerTimelineInput;
        }

        private void MaintainVanillaLock()
        {
            Player player = Player;
            player.itemAnimation = 2;
            player.itemTime = 2;
        }

        private void ReleaseLockFromPlayer()
        {
            Player player = Player;
            player.itemAnimation = 0;
            player.itemAnimationMax = 0;
            player.itemTime = 0;
            player.itemTimeMax = 0;
            player.reuseDelay = 0;
            player.channel = false;
            player.pendingItemReuse = false;
            if (player.altFunctionUse == 2)
                player.altFunctionUse = 0;
        }
    }
}
