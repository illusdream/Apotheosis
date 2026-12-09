#nullable enable

namespace Apotheosis.Runtime.Sigils.Simulation
{
    /// <summary>存储能量包的倍率和附加量。</summary>
    public struct FeatureSet
    {
        public float DamageMultiplier;
        public float SpeedMultiplier;
        public float ScaleMultiplier;
        public int CountBonus;
        public float SpreadDegrees;

        /// <summary>创建倍率为一的特征集。</summary>
        public FeatureSet()
        {
            DamageMultiplier = 1f;
            SpeedMultiplier = 1f;
            ScaleMultiplier = 1f;
        }

        /// <summary>提供初始特征值。</summary>
        public static FeatureSet Default => new();

        /// <summary>恢复初始特征值。</summary>
        public void Reset() => this = Default;

        /// <summary>相乘叠加倍率，相加叠加数量和散射角。</summary>
        public void Merge(in FeatureSet other)
        {
            DamageMultiplier *= other.DamageMultiplier;
            SpeedMultiplier *= other.SpeedMultiplier;
            ScaleMultiplier *= other.ScaleMultiplier;
            CountBonus += other.CountBonus;
            SpreadDegrees += other.SpreadDegrees;
        }
    }
}
