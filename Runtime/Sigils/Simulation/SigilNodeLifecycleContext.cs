#nullable enable

using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Sigils.Hosting;
using Apotheosis.Runtime.Sigils.Topology;

namespace Apotheosis.Runtime.Sigils.Simulation
{
    /// <summary>提供节点激活与失活时的宿主和槽位信息。</summary>
    public readonly struct SigilNodeLifecycleContext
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

        /// <summary>当前槽位。</summary>
        public SlotAddress Address { get; }

        internal SigilNodeLifecycleContext(SigilRuntime runtime, SlotAddress address)
        {
            _runtime = runtime;
            Address = address;
        }
    }
}
