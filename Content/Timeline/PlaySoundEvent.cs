#nullable enable

using Apotheosis.Runtime.Audio;
using Apotheosis.Runtime.Foundation.Serialization;
using Apotheosis.Runtime.Foundation.Transform;
using Apotheosis.Runtime.Timeline;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.Audio;

namespace Apotheosis.Content.Timeline
{
    /// <summary>在指定时间戳于变换目标位置播放空间音效的时间轴事件。</summary>
    [JsonModel, JsonDerived("audio.play")]
    public sealed partial class PlaySoundEvent(float time) : TimelineEvent<TransformHandle>(time)
    {
        /// <summary>要播放的音效引用。</summary>
        [JsonField("sound")] public SoundRef Sound { get; set; }
        /// <summary>相对基础音效的音量倍率。</summary>
        [JsonField("volume")] public float Volume { get; set; } = 1f;
        /// <summary>相对基础音效的音高偏移。</summary>
        [JsonField("pitch")] public float Pitch { get; set; } = 0f;
        /// <summary>音高随机全宽范围（±0.5 × PitchVariance）；为 0 时沿用基础音效默认。</summary>
        [JsonField("pitchVariance")] public float PitchVariance { get; set; } = 0f;
        /// <summary>同时播放实例上限；小于等于 0 时沿用基础音效默认。</summary>
        [JsonField("maxInstances")] public int MaxInstances { get; set; } = 0;
        /// <summary>超出实例上限时的处理策略；为空时沿用基础音效默认。</summary>
        [JsonField("limitBehavior")] public SoundLimitBehavior? LimitBehavior { get; set; }
        /// <summary>相对目标变换节点的局部坐标偏移。</summary>
        [JsonField("localOffset")] public Vector2 LocalOffset { get; set; }

        /// <inheritdoc/>
        public override void Execute(TransformHandle target, in TimelineEventContext context)
        {
            if (Main.dedServ || !target.TryGetNode(out TransformNode? node) || !Sound.TryResolve(out SoundStyle baseStyle))
                return;

            Vector2 pos = LocalOffset == Vector2.Zero ? node.WorldPosition2D : node.LocalToWorldPoint(LocalOffset);
            SoundStyle style = SoundRef.ApplyOptions(in baseStyle, Volume, Pitch, PitchVariance, MaxInstances, LimitBehavior);
            SoundEngine.PlaySound(in style, pos);
        }
    }
}
