#nullable enable

namespace Apotheosis.Runtime.Sigils.Simulation
{
    /// <summary>配置法阵传输、超载与逸散参数。</summary>
    public class SigilSimulationConfig
    {
        /// <summary>基础每帧传输距离。</summary>
        public float BaseDistancePerTick { get; set; } = 8f;

        /// <summary>每单位距离的基础损耗。</summary>
        public float BaseEnergyLossPerUnit { get; set; } = 0.05f;

        /// <summary>超载热量上限。</summary>
        public float MaxOverload { get; set; } = 100f;

        /// <summary>每帧自然冷却量。</summary>
        public float OverloadCoolPerTick { get; set; } = 0.5f;

        /// <summary>单位热量对速度的增幅。</summary>
        public float OverloadSpeedFactor { get; set; } = 0.05f;

        /// <summary>单位热量对传输损耗的增幅。</summary>
        public float OverloadLossFactor { get; set; } = 0.02f;

        /// <summary>在途与待处理包的数量上限。</summary>
        public int MaxActivePackets { get; set; } = 256;

        /// <summary>计算超载时的传输速度倍率。</summary>
        public virtual float GetOverloadSpeedMultiplier(float overload) => 1f + overload * OverloadSpeedFactor;

        /// <summary>计算超载时的传输损耗倍率。</summary>
        public virtual float GetOverloadLossMultiplier(float overload) => 1f + overload * OverloadLossFactor;

        /// <summary>载体消亡后的额外逸散规则。</summary>
        public virtual bool EvaluateDissipation(int orphanTicks, out float flatLoss, out float percentLoss)
        {
            bool dissipate = orphanTicks >= 30;
            flatLoss = dissipate ? 2f : 0f;
            percentLoss = dissipate ? 0.05f : 0f;
            return dissipate;
        }
    }
}
