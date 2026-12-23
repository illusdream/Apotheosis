#nullable enable

using Apotheosis.Runtime.Animation.Timeline;
using Apotheosis.Runtime.Foundation.Serialization;

namespace Apotheosis.Runtime.Actors.Items.Timeline
{
    /// <summary>在窗口区间内接管并维持 <see cref="TimelineDrivenActor"/> 原版使用锁的时间轴窗口。</summary>
    [JsonModel, JsonDerived("item.use_lock")]
    public sealed partial class UseLockWindow(float startTime, float endTime) : TimelineWindow<TimelineDrivenActor>(startTime, endTime)
    {
        public override void OnEnter(TimelineDrivenActor target, in TimelineWindowContext context) => target.EnterUseLock();
        public override void OnTick(TimelineDrivenActor target, in TimelineWindowContext context) => target.MaintainUseLock();
        public override void OnExit(TimelineDrivenActor target, in TimelineWindowContext context) => target.ExitUseLock();
    }
}
