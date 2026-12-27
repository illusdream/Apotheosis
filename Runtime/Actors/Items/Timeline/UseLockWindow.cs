#nullable enable

using Apotheosis.Runtime.Animation.Timeline;
using Apotheosis.Runtime.Foundation.Serialization;

namespace Apotheosis.Runtime.Actors.Items.Timeline
{
    /// <summary>在窗口区间内接管并维持 <see cref="TimelineDrivenActor"/> 原版使用锁的时间轴窗口。</summary>
    [JsonModel, JsonDerived("item.use_lock")]
    public sealed partial class UseLockWindow(float startTime, float endTime) : TimelineWindow<TimelineDrivenActor>(startTime, endTime)
    {
        // 本窗口无每播放可变状态，所有播放实例复用同一无状态运行态单例。
        private static readonly Runtime Shared = new();

        /// <inheritdoc/>
        public override ITimelineWindowInstance<TimelineDrivenActor> CreateInstance() => Shared;

        private sealed class Runtime : ITimelineWindowInstance<TimelineDrivenActor>
        {
            public void OnEnter(TimelineDrivenActor target, in TimelineWindowContext context) => target.EnterUseLock();
            public void OnTick(TimelineDrivenActor target, in TimelineWindowContext context) => target.MaintainUseLock();
            public void OnExit(TimelineDrivenActor target, in TimelineWindowContext context) => target.ExitUseLock();
        }
    }
}
