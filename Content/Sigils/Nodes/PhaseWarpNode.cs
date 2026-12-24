#nullable enable

using System;
using Apotheosis.Content.Sigils.Effects;
using Apotheosis.Runtime.Sigils.Nodes;
using Apotheosis.Runtime.Sigils.Simulation;
using Terraria.ModLoader.IO;

namespace Apotheosis.Content.Sigils.Nodes
{
    /// <summary>消耗能量为能量包附着相位折跃效果的功能节点定义。</summary>
    public sealed class PhaseWarpNodeDefinition : SigilNodeDefinition
    {
        /// <summary>默认单次能量消耗。</summary>
        public const float DefaultEnergyCost = 20f;

        /// <summary>默认相位折跃最大叠层次数。</summary>
        public const int DefaultMaxCharges = 5;

        /// <summary>默认修饰持续时间（帧，4 秒）。</summary>
        public const int DefaultDurationTicks = 240;

        private const string KeyEnergyCost = "EnergyCost";
        private const string KeyMaxCharges = "MaxCharges";
        private const string KeyDurationTicks = "DurationTicks";

        /// <summary>每经过一个能量包扣除的能量。</summary>
        public float EnergyCost { get; set; } = DefaultEnergyCost;

        /// <summary>武器相位折跃修饰的最大层数上限。</summary>
        public int MaxCharges { get; set; } = DefaultMaxCharges;

        /// <summary>每次刷新后的修饰持续帧数。</summary>
        public int DurationTicks { get; set; } = DefaultDurationTicks;

        public override NodeSemantic Semantic => NodeSemantic.Function;

        public override void SaveData(TagCompound tag)
        {
            if (EnergyCost != DefaultEnergyCost)
                tag[KeyEnergyCost] = EnergyCost;
            if (MaxCharges != DefaultMaxCharges)
                tag[KeyMaxCharges] = MaxCharges;
            if (DurationTicks != DefaultDurationTicks)
                tag[KeyDurationTicks] = DurationTicks;
        }

        public override void LoadData(TagCompound tag)
        {
            EnergyCost = tag.TryGet(KeyEnergyCost, out float cost) ? cost : DefaultEnergyCost;
            MaxCharges = tag.TryGet(KeyMaxCharges, out int charges) ? charges : DefaultMaxCharges;
            DurationTicks = tag.TryGet(KeyDurationTicks, out int duration) ? duration : DefaultDurationTicks;
        }

        public override SigilNodeRuntime CreateRuntime() => new PhaseWarpNodeRuntime(EnergyCost, MaxCharges, DurationTicks);
    }

    /// <summary>相位折跃功能节点的无状态运行态，负责扣能附着折跃效果并延迟至下帧转发。</summary>
    public sealed class PhaseWarpNodeRuntime : SigilNodeRuntime
    {
        private readonly float _energyCost;
        private readonly int _maxCharges;
        private readonly int _durationTicks;

        /// <summary>按给定参数创建相位折跃节点运行态。</summary>
        public PhaseWarpNodeRuntime(float energyCost, int maxCharges, int durationTicks)
        {
            _energyCost = float.IsFinite(energyCost) && energyCost > 0f ? energyCost : 0f;
            _maxCharges = Math.Max(0, maxCharges);
            _durationTicks = Math.Max(0, durationTicks);
        }

        public override bool OnInputEnergy(in SigilInputContext context, EnergyPacket packet)
        {
            if (!packet.ConsumeEnergy(_energyCost))
                return false;

            packet.Effects.Add(new PhaseWarpSigilEffect(_maxCharges, _durationTicks));
            // 交由 SigilRuntime 原生 PendingInputs 托管，下帧于 OnTick 转发。
            return true;
        }

        public override void OnTick(in SigilTickContext context)
        {
            for (int i = 0; i < context.PendingInputs.Count; i++)
                context.TryEmit(context.PendingInputs[i]);
        }
    }
}
