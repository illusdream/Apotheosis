#nullable enable

using Apotheosis.Runtime.Utils;

namespace Apotheosis.Runtime.Animation
{
    /// <summary>提供动画后处理所需的时间步长和当前属性值。</summary>
    public readonly struct AnimationModifierContext
    {
        private readonly AnimationMixer _mixer;

        /// <summary>自上次求值以来的时间步长，同帧重复求值时为零。</summary>
        public float DeltaTime { get; }

        internal AnimationModifierContext(AnimationMixer mixer, float deltaTime)
        {
            _mixer = mixer;
            DeltaTime = deltaTime;
        }

        /// <summary>尝试读取当前属性值。</summary>
        public bool TryGet<TValue>(string propertyId, out TValue value) => _mixer.TryGetValue(propertyId, out value);

        /// <summary>直接设置本帧的属性值。</summary>
        public void Set<TValue>(string propertyId, TValue value) => _mixer.SetCurrent(propertyId, value);

        /// <summary>按权重覆盖当前属性值。</summary>
        public void BlendOverride<TValue>(string propertyId, TValue value, float weight) => _mixer.BlendOverrideCurrent(propertyId, value, weight);

        /// <summary>按权重叠加属性增量。</summary>
        public void BlendAdditive<TValue>(string propertyId, TValue delta, float weight) => _mixer.BlendAdditiveCurrent(propertyId, delta, weight);
    }

    /// <summary>在动画混合和惯性过渡后修正属性值。</summary>
    public abstract class AnimationModifier
    {
        private AnimationFade _fade = new(1f);

        /// <summary>是否启用后处理。</summary>
        public bool Enabled { get; set; } = true;
        /// <summary>供后处理使用的混合权重。</summary>
        public float Weight
        {
            get => _fade.Weight;
            set => StartFade(value, 0f);
        }
        /// <summary>是否正在淡变。</summary>
        public bool IsFading => _fade.IsFading;

        /// <summary>从当前权重淡变至目标权重。</summary>
        public void StartFade(float targetWeight, float duration, EaseType ease = EaseType.Linear) => _fade.Start(targetWeight, duration, ease);

        internal void AdvanceFade(float deltaTime) => _fade.Advance(deltaTime);

        /// <summary>修正本帧的动画结果。</summary>
        public abstract void Apply(in AnimationModifierContext context);
    }
}
