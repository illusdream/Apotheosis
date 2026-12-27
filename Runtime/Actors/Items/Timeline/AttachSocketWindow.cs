#nullable enable

using Apotheosis.Runtime.Animation.Timeline;
using Apotheosis.Runtime.Foundation.Serialization;

namespace Apotheosis.Runtime.Actors.Items.Timeline
{
    /// <summary>在窗口区间内临时切换 <see cref="TimelineDrivenActor"/> 挂载的玩家骨架挂点。</summary>
    [JsonModel, JsonDerived("item.attach_socket")]
    public sealed partial class AttachSocketWindow(float startTime, float endTime) : TimelineWindow<TimelineDrivenActor>(startTime, endTime)
    {
        /// <summary>目标玩家骨架挂点名（如 <c>FrontHand</c>、<c>BackHand</c>、<c>Back</c>、<c>HeadTop</c>）。</summary>
        [JsonField("socketName")] public string SocketName { get; set; } = string.Empty;

        /// <inheritdoc/>
        public override ITimelineWindowInstance<TimelineDrivenActor> CreateInstance() => new Runtime(SocketName);

        private sealed class Runtime(string socketName) : ITimelineWindowInstance<TimelineDrivenActor>
        {
            private int _overrideToken;

            public void OnEnter(TimelineDrivenActor target, in TimelineWindowContext context) => _overrideToken = target.SetAttachSocketOverride(socketName);

            public void OnExit(TimelineDrivenActor target, in TimelineWindowContext context)
            {
                if (_overrideToken == 0)
                    return;

                target.ClearAttachSocketOverride(_overrideToken);
                _overrideToken = 0;
            }
        }
    }
}
