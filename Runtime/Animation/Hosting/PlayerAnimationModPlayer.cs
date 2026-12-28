#nullable enable

using System;
using System.Diagnostics.CodeAnalysis;
using Apotheosis.Runtime.Animation.Skeleton.Adapters;
using Apotheosis.Runtime.Foundation.Transform;
using Terraria;
using Terraria.DataStructures;
using Terraria.ModLoader;

namespace Apotheosis.Runtime.Animation.Hosting
{
    /// <summary>按需为原版玩家懒持动画运行时与骨架桥接的宿主。</summary>
    public sealed class PlayerAnimationModPlayer : ModPlayer
    {
        private AnimationRuntime? _runtime;
        private VanillaPlayerRig? _rig;

        /// <summary>当前玩家是否已初始化动画运行时。</summary>
        public bool HasRuntime => _runtime is not null;

        /// <summary>每帧基础步长，单位为秒。</summary>
        public float StepDelta { get; set; } = 1f / 60f;

        /// <summary>动画时间倍率。</summary>
        public float TimeScale { get; set; } = 1f;

        /// <summary>获取或懒初始化当前玩家的动画运行时。</summary>
        public AnimationRuntime GetOrCreateRuntime()
        {
            EnsureInitialized();
            return _runtime!;
        }

        /// <summary>获取或懒初始化当前玩家的原版人物骨架桥接。</summary>
        public VanillaPlayerRig GetOrCreateRig()
        {
            EnsureInitialized();
            return _rig!;
        }

        /// <summary>零分配尝试获取当前玩家的动画运行时。</summary>
        public bool TryGetRuntime([NotNullWhen(true)] out AnimationRuntime? runtime)
        {
            runtime = _runtime;
            return runtime is not null;
        }

        /// <summary>零分配尝试获取当前玩家的原版人物骨架桥接。</summary>
        public bool TryGetRig([NotNullWhen(true)] out VanillaPlayerRig? rig)
        {
            rig = _rig;
            return rig is not null;
        }

        /// <summary>释放并归还当前玩家骨架姿态已创建的全部挂点变换节点，并失效根空间同步状态。</summary>
        public void ReleaseRigSocketTransforms(TransformCleanupReason reason)
        {
            if (_rig is null)
                return;

            _rig.Pose.ReleaseSocketTransforms(reason);
            _rig.InvalidateSyncState();
        }

        /// <inheritdoc/>
        public override void PostUpdate()
        {
            if (_runtime is null || _rig is null)
                return;

            if (Player.dead || Player.ghost)
            {
                _runtime.Stop(false);
                _rig.ResetOverrides(Player);
                return;
            }

            float dt = StepDelta * TimeScale;
            if (!float.IsFinite(dt) || dt < 0f)
                dt = 0f;

            _rig.SyncFromPlayer(Player, _runtime.Mixer);
            _runtime.Step(dt);
            _rig.Pose.UpdateWorldTransforms();
            _rig.ApplyToPlayer(Player, _runtime.Mixer);
            _rig.SyncHandSocketTransforms(Player);
        }

        /// <inheritdoc/>
        public override void ModifyDrawInfo(ref PlayerDrawSet drawInfo)
        {
            if (drawInfo.headOnlyRender || drawInfo.shadow != 0f)
                return;

            if (_rig is not null && _rig.ActiveParts != VanillaPlayerParts.None)
                _rig.ApplyDrawOverrides(ref drawInfo);
        }

        /// <inheritdoc/>
        public override void OnEnterWorld()
        {
            _runtime?.Stop(false);
            _rig?.ResetOverrides(Player);
        }

        /// <inheritdoc/>
        public override void PlayerDisconnect() => ReleaseRigSocketTransforms(TransformCleanupReason.Manual);

        /// <inheritdoc/>
        public override void UpdateDead()
        {
            _runtime?.Stop(false);
            _rig?.ResetOverrides(Player);
        }

        /// <inheritdoc/>
        public override ModPlayer Clone(Player newEntity)
        {
            // 联机快照克隆时清空引用，杜绝跨实体共享运行时与骨架实例。
            PlayerAnimationModPlayer clone = (PlayerAnimationModPlayer)base.Clone(newEntity);
            clone._runtime = null;
            clone._rig = null;
            return clone;
        }

        private void EnsureInitialized()
        {
            if (_runtime is not null && _rig is not null)
                return;

            AnimationRuntime runtime = new();
            VanillaPlayerRig rig = new();
            rig.BindTo(runtime);
            _runtime = runtime;
            _rig = rig;
        }
    }

    /// <summary>原版玩家动画宿主的便捷访问扩展。</summary>
    public static class PlayerAnimationExtensions
    {
        /// <summary>获取玩家对应的动画宿主组件。</summary>
        public static PlayerAnimationModPlayer GetAnimationPlayer(this Player player)
        {
            ArgumentNullException.ThrowIfNull(player);
            return player.GetModPlayer<PlayerAnimationModPlayer>();
        }
    }
}
