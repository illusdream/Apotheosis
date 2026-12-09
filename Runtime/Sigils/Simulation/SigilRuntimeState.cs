#nullable enable

namespace Apotheosis.Runtime.Sigils.Simulation
{
    /// <summary>描述法阵的模拟状态。</summary>
    public enum SigilRuntimeState
    {
        /// <summary>法阵处于活跃状态。</summary>
        Active,
        /// <summary>法阵处于后台衰减状态。</summary>
        BackgroundDecay,
        /// <summary>载体消亡，法阵按逸散规则衰减。</summary>
        OrphanDissipating
    }
}
