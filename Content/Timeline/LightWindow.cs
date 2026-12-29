#nullable enable

using Apotheosis.Runtime.Foundation.Serialization;
using Apotheosis.Runtime.Foundation.Transform;
using Apotheosis.Runtime.Timeline;
using Microsoft.Xna.Framework;
using Terraria;

namespace Apotheosis.Content.Timeline
{
    /// <summary>在窗口区间内于变换目标位置持续施加动态光照的时间轴窗口。</summary>
    [JsonModel, JsonDerived("vfx.light")]
    public sealed partial class LightWindow(float startTime, float endTime) : TimelineWindow<TransformHandle>(startTime, endTime)
    {
        private Runtime? _runtime;

        /// <summary>动态光照颜色。</summary>
        [JsonField("color")] public Color Color { get; set; } = Color.White;
        /// <summary>动态光照强度倍率。</summary>
        [JsonField("intensity")] public float Intensity { get; set; } = 1f;
        /// <summary>相对目标变换节点的局部坐标偏移。</summary>
        [JsonField("localOffset")] public Vector2 LocalOffset { get; set; }

        /// <inheritdoc/>
        public override ITimelineWindowInstance<TransformHandle> CreateInstance() => _runtime ??= new Runtime(this);

        private sealed class Runtime(LightWindow owner) : ITimelineWindowInstance<TransformHandle>
        {
            public void OnEnter(TransformHandle target, in TimelineWindowContext context) => EmitLight(target);
            public void OnTick(TransformHandle target, in TimelineWindowContext context) => EmitLight(target);
            public void OnExit(TransformHandle target, in TimelineWindowContext context) { }

            private void EmitLight(TransformHandle target)
            {
                if (Main.dedServ || owner.Intensity <= 0f || !target.TryGetNode(out TransformNode? node))
                    return;

                Vector2 pos = owner.LocalOffset == Vector2.Zero ? node.WorldPosition2D : node.LocalToWorldPoint(owner.LocalOffset);
                float scale = owner.Intensity / 255f;
                Lighting.AddLight(pos, owner.Color.R * scale, owner.Color.G * scale, owner.Color.B * scale);
            }
        }
    }
}
