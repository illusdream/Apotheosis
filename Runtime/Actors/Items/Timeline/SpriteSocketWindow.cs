#nullable enable

using Apotheosis.Runtime.Animation.Timeline;
using Apotheosis.Runtime.Foundation.Serialization;

namespace Apotheosis.Runtime.Actors.Items.Timeline
{
    /// <summary>在窗口区间内临时切换 <see cref="SingleSpriteItemActor"/> 精灵绑定的物品骨架挂点。</summary>
    [JsonModel, JsonDerived("item.sprite_socket")]
    public sealed partial class SpriteSocketWindow(float startTime, float endTime) : TimelineWindow<TimelineDrivenActor>(startTime, endTime)
    {
        /// <summary>目标物品骨架挂点名（如 <c>Sprite</c>）。</summary>
        [JsonField("socketName")] public string SocketName { get; set; } = string.Empty;

        /// <inheritdoc/>
        public override ITimelineWindowInstance<TimelineDrivenActor> CreateInstance() => new Runtime(SocketName);

        private sealed class Runtime(string socketName) : ITimelineWindowInstance<TimelineDrivenActor>
        {
            private int _overrideToken;

            public void OnEnter(TimelineDrivenActor target, in TimelineWindowContext context)
            {
                if (target is SingleSpriteItemActor spriteActor)
                    _overrideToken = spriteActor.SetSpriteSocketOverride(socketName);
            }

            public void OnExit(TimelineDrivenActor target, in TimelineWindowContext context)
            {
                if (_overrideToken == 0)
                    return;

                if (target is SingleSpriteItemActor spriteActor)
                    spriteActor.ClearSpriteSocketOverride(_overrideToken);
                _overrideToken = 0;
            }
        }
    }
}
