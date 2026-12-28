#nullable enable

using System.Diagnostics.CodeAnalysis;
using Apotheosis.Runtime.Animation.Skeleton.Adapters;
using Apotheosis.Runtime.Entities;
using Apotheosis.Runtime.Timeline;
using Terraria;

namespace Apotheosis.Runtime.Animation.Hosting
{
    /// <summary>向时间轴暴露原版玩家、骨架桥接与动画运行时的输入集合。</summary>
    [TimelineInput(DefaultId)]
    public sealed class PlayerTimelineInput(PlayerHandle handle) : TimelineInput
    {
        /// <summary>推荐默认输入标识。</summary>
        public const string DefaultId = "player";

        /// <summary>关联的原版玩家代际句柄。</summary>
        public PlayerHandle Handle { get; } = handle;

        /// <summary>有效状态下经句柄解析出的原版玩家叶目标。</summary>
        [TimelineTarget("player")]
        public Player? Player => Handle.TryGet(out Player? player) ? player : null;

        /// <summary>暴露给时间轴的原版玩家骨架桥接叶目标。</summary>
        [TimelineTarget("rig")]
        public VanillaPlayerRig? Rig => TryGetModPlayer(out PlayerAnimationModPlayer? modPlayer) ? modPlayer.GetOrCreateRig() : null;

        /// <summary>暴露给时间轴的原版玩家动画运行时叶目标。</summary>
        [TimelineTarget("anim")]
        public AnimationRuntime? Anim => TryGetModPlayer(out PlayerAnimationModPlayer? modPlayer) ? modPlayer.GetOrCreateRuntime() : null;

        private bool TryGetModPlayer([NotNullWhen(true)] out PlayerAnimationModPlayer? modPlayer)
        {
            if (Handle.TryGet(out Player? player) && player.TryGetModPlayer(out PlayerAnimationModPlayer? resolved) && resolved is not null)
            {
                modPlayer = resolved;
                return true;
            }

            modPlayer = null;
            return false;
        }
    }
}
