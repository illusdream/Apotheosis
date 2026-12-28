#nullable enable

using System;
using Apotheosis.Runtime.Animation;
using Apotheosis.Runtime.Timeline;

namespace Apotheosis.Runtime.Rendering.PostProcess
{
    /// <summary>向时间轴暴露全屏后处理四组动画运行时的输入集合。</summary>
    [TimelineInput(DefaultId, ResetOnComplete = true)]
    public sealed class PostProcessTimelineInput(PostProcessModule module) : TimelineInput
    {
        /// <summary>推荐默认输入标识。</summary>
        public const string DefaultId = "post_process";

        /// <summary>关联的后处理管线核心模块。</summary>
        public PostProcessModule Module { get; } = module ?? throw new ArgumentNullException(nameof(module));

        /// <summary>Bloom 动画运行时叶目标。</summary>
        [TimelineTarget("bloom")]
        public AnimationRuntime Bloom => Module.BloomAnimation;

        /// <summary>全屏扭曲动画运行时叶目标。</summary>
        [TimelineTarget("distortion")]
        public AnimationRuntime Distortion => Module.DistortionAnimation;

        /// <summary>颜色调整动画运行时叶目标。</summary>
        [TimelineTarget("color_adjustments")]
        public AnimationRuntime ColorAdjustments => Module.ColorAdjustmentsAnimation;

        /// <summary>分离色调动画运行时叶目标。</summary>
        [TimelineTarget("split_toning")]
        public AnimationRuntime SplitToning => Module.SplitToningAnimation;
    }
}
