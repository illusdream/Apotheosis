#nullable enable

using System;
using System.Collections.Generic;

namespace Apotheosis.Runtime.Sigils.Simulation
{
    /// <summary>携带能量、特征与效果的法阵载荷。</summary>
    public sealed class EnergyPacket
    {
        /// <summary>当前能量。</summary>
        public float Energy
        {
            get;
            set
            {
                if (!float.IsFinite(value) || value < 0f)
                    throw new ArgumentOutOfRangeException(nameof(value));
                field = value;
            }
        }

        /// <summary>能量是否已耗尽。</summary>
        public bool IsDepleted => !(Energy > 0f);

        /// <summary>能量包当前携带的特征。</summary>
        public FeatureSet Features = FeatureSet.Default;

        /// <summary>能量包当前携带的效果。</summary>
        public List<ISigilEffect> Effects { get; } = new();

        /// <summary>扣除能量，耗尽时清空载荷并返回 false。</summary>
        public bool ConsumeEnergy(float amount)
        {
            if (!float.IsFinite(amount) || amount < 0f)
                throw new ArgumentOutOfRangeException(nameof(amount));

            if (Energy > amount)
            {
                Energy -= amount;
                return true;
            }

            Energy = 0f;
            Features.Reset();
            Effects.Clear();
            return false;
        }

        /// <summary>复制能量包及其全部效果。</summary>
        public EnergyPacket Clone()
        {
            EnergyPacket copy = new() { Energy = Energy, Features = Features };
            copy.Effects.EnsureCapacity(Effects.Count);
            for (int i = 0; i < Effects.Count; i++)
                copy.Effects.Add(Effects[i].Clone());
            return copy;
        }
    }
}
