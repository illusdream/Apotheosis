#nullable enable

namespace Apotheosis.Runtime.Sigils.Simulation
{
    /// <summary>定义可随能量包复制的效果。</summary>
    public interface ISigilEffect
    {
        /// <summary>创建独立的效果副本。</summary>
        ISigilEffect Clone();

        /// <summary>在指定上下文中应用效果。</summary>
        void Apply(in SigilEffectContext context);
    }
}
