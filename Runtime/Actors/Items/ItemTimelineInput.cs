#nullable enable

using System;
using Apotheosis.Runtime.Animation;
using Apotheosis.Runtime.Foundation.Transform;
using Apotheosis.Runtime.Timeline;

namespace Apotheosis.Runtime.Actors.Items
{
    /// <summary>向时间轴暴露手持物品 Actor 及其物品动画运行时的输入集合。</summary>
    [TimelineInput(DefaultId)]
    public class ItemTimelineInput(TimelineDrivenActor actor) : TimelineInput
    {
        /// <summary>推荐默认输入标识。</summary>
        public const string DefaultId = "item";

        /// <summary>关联的手持物品 Actor。</summary>
        public TimelineDrivenActor Actor { get; } = actor ?? throw new ArgumentNullException(nameof(actor));

        /// <summary>存活状态下暴露给时间轴的物品 Actor 叶目标。</summary>
        [TimelineTarget("self")]
        public virtual TimelineDrivenActor? Self => Actor.IsAlive ? Actor : null;

        /// <summary>存活状态下暴露给时间轴的物品动画运行时叶目标。</summary>
        [TimelineTarget("anim")]
        public AnimationRuntime? Anim => Actor.IsAlive ? Actor.ItemAnimation : null;

        /// <summary>尝试获取物品根变换节点句柄。</summary>
        [TimelineTarget("transform")]
        public bool TryGetTransform(out TransformHandle transform)
        {
            if (Actor.IsAlive && Actor.Transform is { NodeHandle.IsValid: true } transformComponent)
            {
                transform = transformComponent.NodeHandle;
                return true;
            }

            transform = default;
            return false;
        }
    }

    /// <summary>向时间轴暴露单精灵手持物品 Actor 及其精灵动画能力的输入集合。</summary>
    [TimelineInput(DefaultId)]
    public class SingleSpriteItemTimelineInput(SingleSpriteItemActor spriteActor) : ItemTimelineInput(spriteActor)
    {
        /// <summary>强类型的单精灵手持物品 Actor。</summary>
        public SingleSpriteItemActor SpriteActor { get; } = spriteActor;

        /// <summary>存活状态下暴露给时间轴的单精灵物品 Actor 叶目标。</summary>
        [TimelineTarget("self")]
        public override SingleSpriteItemActor? Self => SpriteActor.IsAlive ? SpriteActor : null;
    }
}
