#nullable enable

using System;
using System.Collections.Generic;
using Apotheosis.Runtime.Animation;
using Apotheosis.Runtime.Animation.Hosting;
using Apotheosis.Runtime.Animation.Skeleton.Adapters;
using Apotheosis.Runtime.Animation.Timeline;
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
            public AnimationRuntime? BoundPlayerAnim;
            public VanillaPlayerRig? BoundPlayerRig;
        }

        private readonly TimelineAsset? _defaultUseTimeline;
        private readonly bool _defaultScaleWithAttackSpeed;
        private readonly bool _defaultRestoreOnComplete;
        private readonly List<CachedTimelineEntry> _cachedTimelines = new(4);

        private int _lockDepth;
        private int _playVersion;
        private bool _startedThisFrame;
        private bool _hasPendingVanillaUse;

        public TimelineDrivenActor(Player player, Item item, TimelineAsset? defaultUseTimeline = null, bool defaultScaleWithAttackSpeed = true, bool defaultRestoreOnComplete = false)
            : base(player, item)
        {
            _defaultUseTimeline = defaultUseTimeline;
            _defaultScaleWithAttackSpeed = defaultScaleWithAttackSpeed;
            _defaultRestoreOnComplete = defaultRestoreOnComplete;
        }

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

        protected internal override void Build()
        {
            ComponentHandle<TransformComponent> handle = ActorSystem.AddComponent<TransformComponent>(Handle);
            if (handle.TryGet(out TransformComponent? transform))
                Transform = transform;
        }

        /// <summary>供子类在首次构建时间轴运行时绑定自定义槽位。</summary>
        protected virtual void BindTimelineSlots(TimelineRuntime runtime) { }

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

        /// <summary>响应原版物品使用并按默认配置触发默认时间轴。</summary>
        public virtual bool OnItemUse()
        {
            if (_defaultUseTimeline is null)
                return false;

            float speed = _defaultScaleWithAttackSpeed ? ItemUtils.GetEffectiveAttackSpeed(Player, Item) : 1f;
            if (!PlayTimeline(_defaultUseTimeline, speed, _defaultRestoreOnComplete))
                return false;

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
        }

        protected internal override void OnDisable() => CancelTimeline(restoreInitial: true);

        protected internal override void OnDestroy()
        {
            CancelTimeline(restoreInitial: true);
            _cachedTimelines.Clear();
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
            Player.GetAnimationPlayer().TryGetRig(out VanillaPlayerRig? rig);
            SyncItemTransform(rig);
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
                Vector2 handWorld = rig.GetFrontHandWorld(player);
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
        public virtual bool TriggerVanillaShoot(float damageScale = 1f, float knockBackScale = 1f, float speedScale = 1f, float spreadRadians = 0f)
            => ItemUtils.TriggerVanillaShoot(Player, Item, GetShootOrigin(), GetShootDirection(),
                damageScale: damageScale, knockBackScale: knockBackScale, speedScale: speedScale, spreadRadians: spreadRadians);

        /// <summary>可选覆写原版发射起点世界坐标（返回 <c>null</c> 使用原版默认起点）。</summary>
        protected virtual Vector2? GetShootOrigin() => null;

        /// <summary>可选覆写原版发射方向向量（返回 <c>null</c> 使用原版朝向鼠标方向）。</summary>
        protected virtual Vector2? GetShootDirection() => null;

        private TimelineRuntime GetOrCreateTimelineRuntime(TimelineAsset asset)
        {
            PlayerAnimationModPlayer animPlayer = Player.GetAnimationPlayer();
            AnimationRuntime playerAnim = animPlayer.GetOrCreateRuntime();
            VanillaPlayerRig playerRig = animPlayer.GetOrCreateRig();
            for (int i = 0; i < _cachedTimelines.Count; i++)
            {
                CachedTimelineEntry entry = _cachedTimelines[i];
                if (!ReferenceEquals(entry.Asset, asset))
                    continue;

                bool updated = false;
                if (!ReferenceEquals(entry.BoundPlayerAnim, playerAnim))
                {
                    entry.Runtime.TryBindPlayerAnim(playerAnim);
                    entry.BoundPlayerAnim = playerAnim;
                    updated = true;
                }

                if (!ReferenceEquals(entry.BoundPlayerRig, playerRig))
                {
                    entry.Runtime.TryBindPlayerRig(playerRig);
                    entry.BoundPlayerRig = playerRig;
                    updated = true;
                }

                if (updated)
                    _cachedTimelines[i] = entry;

                return entry.Runtime;
            }

            TimelineRuntime runtime = new(asset);
            runtime.TryBindPlayer(Player);
            runtime.TryBindPlayerAnim(playerAnim);
            runtime.TryBindPlayerRig(playerRig);
            runtime.TryBindItem(this);
            runtime.TryBindItemAnim(ItemAnimation);
            BindTimelineSlots(runtime);

            _cachedTimelines.Add(new CachedTimelineEntry { Asset = asset, Runtime = runtime, BoundPlayerAnim = playerAnim, BoundPlayerRig = playerRig });
            return runtime;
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
