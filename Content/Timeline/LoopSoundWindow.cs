#nullable enable

using Apotheosis.Runtime.Audio;
using Apotheosis.Runtime.Foundation.Serialization;
using Apotheosis.Runtime.Foundation.Transform;
using Apotheosis.Runtime.Timeline;
using Microsoft.Xna.Framework;
using ReLogic.Utilities;
using Terraria;
using Terraria.Audio;

namespace Apotheosis.Content.Timeline
{
    /// <summary>在窗口区间内于变换目标位置持续播放并跟随位置的循环音效时间轴窗口。</summary>
    [JsonModel, JsonDerived("audio.loop")]
    public sealed partial class LoopSoundWindow(float startTime, float endTime) : TimelineWindow<TransformHandle>(startTime, endTime)
    {
        /// <summary>要循环播放的音效引用。</summary>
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
        public override ITimelineWindowInstance<TransformHandle> CreateInstance() => new Runtime(this);

        private sealed class Runtime(LoopSoundWindow owner) : ITimelineWindowInstance<TransformHandle>
        {
            private SlotId _slotId = SlotId.Invalid;

            public void OnEnter(TransformHandle target, in TimelineWindowContext context)
            {
                StopSound();
                if (Main.dedServ || !target.TryGetNode(out TransformNode? node) || !owner.Sound.TryResolve(out SoundStyle baseStyle))
                    return;

                Vector2 pos = owner.LocalOffset == Vector2.Zero ? node.WorldPosition2D : node.LocalToWorldPoint(owner.LocalOffset);
                SoundStyle style = SoundRef.ApplyOptions(in baseStyle, owner.Volume, owner.Pitch, owner.PitchVariance, owner.MaxInstances, owner.LimitBehavior, isLooped: true);
                _slotId = SoundEngine.PlaySound(in style, pos);
            }

            public void OnTick(TransformHandle target, in TimelineWindowContext context)
            {
                if (Main.dedServ || !_slotId.IsValid)
                    return;

                if (!target.TryGetNode(out TransformNode? node))
                    return;

                if (SoundEngine.TryGetActiveSound(_slotId, out ActiveSound? active))
                    active.Position = owner.LocalOffset == Vector2.Zero ? node.WorldPosition2D : node.LocalToWorldPoint(owner.LocalOffset);
                else
                    _slotId = SlotId.Invalid;
            }

            public void OnExit(TransformHandle target, in TimelineWindowContext context) => StopSound();

            public void OnAbort() => StopSound();

            private void StopSound()
            {
                if (!Main.dedServ && _slotId.IsValid && SoundEngine.TryGetActiveSound(_slotId, out ActiveSound? active))
                    active.Stop();

                _slotId = SlotId.Invalid;
            }
        }
    }
}
