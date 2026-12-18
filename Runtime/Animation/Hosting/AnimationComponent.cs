#nullable enable

using Apotheosis.Runtime.Actors;

namespace Apotheosis.Runtime.Animation.Hosting
{
    /// <summary>在 Actor 更新阶段推进动画。</summary>
    public sealed class AnimationComponent : Component, IActorUpdatable
    {
        /// <summary>当前托管的动画运行时。</summary>
        public AnimationRuntime Runtime { get; }

        /// <summary>推进动画并写回目标的阶段。</summary>
        public ActorUpdatePhase UpdatePhase { get; }

        /// <summary>每帧的基础步长，单位为秒。</summary>
        public float StepDelta { get; set; } = 1f / 60f;

        /// <summary>动画时间倍率。</summary>
        public float TimeScale { get; set; } = 1f;

        /// <summary>拆卸时是否还原受驱动属性的初值。</summary>
        public bool RestoreOnDetach { get; set; }

        /// <summary>创建默认在后期更新的动画组件。</summary>
        public AnimationComponent() : this(null) { }

        /// <summary>创建动画组件，可指定运行时和更新阶段。</summary>
        public AnimationComponent(AnimationRuntime? runtime, ActorUpdatePhase updatePhase = ActorUpdatePhase.LateUpdate)
        {
            Runtime = runtime ?? new AnimationRuntime();
            UpdatePhase = updatePhase;
        }

        /// <summary>推进动画并写回所有目标。</summary>
        public void Update()
        {
            float dt = StepDelta * TimeScale;
            if (!float.IsFinite(dt) || dt < 0f)
                dt = 0f;

            Runtime.Step(dt);
        }

        protected internal override void OnDetach() => Runtime.Stop(RestoreOnDetach);
    }
}
