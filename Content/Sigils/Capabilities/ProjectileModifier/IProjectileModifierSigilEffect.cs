#nullable enable

using Apotheosis.Runtime.Sigils.Simulation;

namespace Apotheosis.Content.Sigils.Capabilities.ProjectileModifier
{
    /// <summary>定义可作用于弹幕修饰目标的法阵效果能力接口。</summary>
    public interface IProjectileModifierSigilEffect : ISigilEffect
    {
        /// <summary>向目标弹幕修饰视图写入或刷新修饰数据。</summary>
        void ApplyModifier(ref ProjectileModifierTarget target, in FeatureSet features, float energy);
    }
}
