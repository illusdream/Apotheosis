#nullable enable

using Apotheosis.Runtime.Foundation.Serialization;
using Apotheosis.Runtime.Timeline;

namespace Apotheosis.Runtime.Actors.Items.Timeline
{
    /// <summary>在窗口区间内临时切换 <see cref="SingleSpriteItemActor"/> 精灵绑定的物品骨架挂点。</summary>
    [JsonModel, JsonDerived("item.sprite_socket")]
    public sealed partial class SpriteSocketWindow(float startTime, float endTime) : TimelineWindow<SingleSpriteItemActor>(startTime, endTime)
    {
        /// <summary>目标物品骨架挂点名（如 <c>Sprite</c>）。</summary>
        [JsonField("socketName")] public string SocketName { get; set; } = string.Empty;

        /// <inheritdoc/>
        public override ITimelineWindowInstance<SingleSpriteItemActor> CreateInstance() => new Runtime(SocketName);

        private sealed class Runtime(string socketName) : ITimelineWindowInstance<SingleSpriteItemActor>
        {
            private int _overrideToken;

            public void OnEnter(SingleSpriteItemActor target, in TimelineWindowContext context)
                => _overrideToken = target.SetSpriteSocketOverride(socketName);

            public void OnExit(SingleSpriteItemActor target, in TimelineWindowContext context)
            {
                if (_overrideToken == 0)
                    return;

                target.ClearSpriteSocketOverride(_overrideToken);
                _overrideToken = 0;
            }
        }
    }
}
