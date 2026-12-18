#nullable enable

using Apotheosis.Runtime.Actors;
using Apotheosis.Runtime.Animation.Timeline;

namespace Apotheosis.Runtime.Animation.Hosting
{
    /// <summary>在 Actor 更新阶段推进时间轴。</summary>
    public sealed class TimelineComponent : Component, IActorUpdatable
    {
        /// <summary>当前托管的时间轴运行时。</summary>
        public TimelineRuntime? Runtime { get; private set; }

        /// <summary>推进时间轴的阶段。</summary>
        public ActorUpdatePhase UpdatePhase { get; }

        /// <summary>每帧的基础步长，单位为秒。</summary>
        public float StepDelta { get; set; } = 1f / 60f;

        /// <summary>时间轴时间倍率。</summary>
        public float TimeScale { get; set; } = 1f;

        /// <summary>拆卸时是否还原时间轴属性的初值。</summary>
        public bool RestoreOnDetach { get; set; } = true;

        /// <summary>创建未绑定时间轴的组件。</summary>
        public TimelineComponent() : this((TimelineRuntime?)null) { }

        /// <summary>创建时间轴组件，可指定运行时和更新阶段。</summary>
        public TimelineComponent(TimelineRuntime? runtime, ActorUpdatePhase updatePhase = ActorUpdatePhase.Update)
        {
            Runtime = runtime;
            UpdatePhase = updatePhase;
        }

        /// <summary>从时间轴蓝图创建组件。</summary>
        public TimelineComponent(TimelineAsset asset, ActorUpdatePhase updatePhase = ActorUpdatePhase.Update) : this(new TimelineRuntime(asset), updatePhase) { }

        /// <summary>替换时间轴，默认停止旧运行时并还原初值。</summary>
        public void SetRuntime(TimelineRuntime? runtime, bool stopPrevious = true, bool restorePrevious = true)
        {
            if (ReferenceEquals(Runtime, runtime))
                return;
            if (stopPrevious)
                Runtime?.Stop(restorePrevious);
            Runtime = runtime;
        }

        /// <summary>推进正在播放的时间轴。</summary>
        public void Update()
        {
            if (Runtime is null || Runtime.State != TimelinePlayState.Playing)
                return;

            float dt = StepDelta * TimeScale;
            if (!float.IsFinite(dt) || dt <= 0f)
                return;
            Runtime.Tick(dt);
        }

        protected internal override void OnDetach() => Runtime?.Stop(RestoreOnDetach);
    }
}
