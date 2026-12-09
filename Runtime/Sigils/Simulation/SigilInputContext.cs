#nullable enable

using Apotheosis.Runtime.Sigils.Topology;

namespace Apotheosis.Runtime.Sigils.Simulation
{
    /// <summary>提供能量包抵达槽位时的运行信息。</summary>
    public readonly struct SigilInputContext
    {
        /// <summary>当前法阵。</summary>
        public Sigil Sigil { get; }

        /// <summary>当前槽位。</summary>
        public SlotAddress Address { get; }

        /// <summary>当前运行态。</summary>
        public SigilRuntimeState State { get; }

        /// <summary>当前超载热量。</summary>
        public float Overload { get; }

        internal SigilInputContext(SigilRuntime runtime, SlotAddress address)
        {
            Sigil = runtime.Sigil;
            State = runtime.State;
            Overload = runtime.Overload;
            Address = address;
        }
    }
}
