#nullable enable

using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Sigils.Hosting;
using Terraria;

namespace Apotheosis.Runtime.Sigils.Simulation
{
    /// <summary>提供法阵效果生效时的宿主、目标和能量包信息。</summary>
    public readonly ref struct SigilEffectContext
    {
        private readonly ref readonly SigilHost _host;

        /// <summary>当前宿主。</summary>
        public ref readonly SigilHost Host
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => ref _host;
        }

        /// <summary>效果作用的目标物品。</summary>
        public Item? TargetItem { get; }

        /// <summary>能量包携带的特征。</summary>
        public FeatureSet Features { get; }

        /// <summary>当前能量。</summary>
        public float Energy { get; }

        /// <summary>创建法阵效果上下文。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public SigilEffectContext(in SigilHost host, Item? targetItem, in FeatureSet features, float energy)
        {
            _host = ref host;
            TargetItem = targetItem;
            Features = features;
            Energy = energy;
        }
    }
}
