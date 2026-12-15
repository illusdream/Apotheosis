#nullable enable

using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Sigils.Hosting;
using Apotheosis.Runtime.Sigils.Topology;

namespace Apotheosis.Runtime.Sigils.Simulation
{
    /// <summary>提供环每帧更新时的运行信息。</summary>
    public readonly struct SigilRingTickContext
    {
        private readonly SigilRuntime _runtime;

        /// <summary>当前法阵。</summary>
        public Sigil Sigil
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _runtime.Sigil;
        }

        /// <summary>当前宿主。</summary>
        public ref readonly SigilHost Host
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => ref _runtime.Host;
        }

        /// <summary>当前环层级。</summary>
        public SigilRingLevelId Level { get; }

        /// <summary>当前运行态。</summary>
        public SigilRuntimeState State
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _runtime.State;
        }

        /// <summary>当前超载热量。</summary>
        public float Overload
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _runtime.Overload;
        }

        /// <summary>载体消亡后的帧数。</summary>
        public int OrphanTicks
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _runtime.OrphanTicks;
        }

        internal SigilRingTickContext(SigilRuntime runtime, SigilRingLevelId level)
        {
            _runtime = runtime;
            Level = level;
        }

        /// <summary>调整法阵超载热量。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AddOverload(float delta) => _runtime.AddOverload(delta);
    }
}
