#nullable enable

using System;
using Apotheosis.Runtime.Entities;
using Apotheosis.Runtime.Sigils.Hosting;
using Apotheosis.Runtime.Sigils.Nodes;
using Apotheosis.Runtime.Sigils.Simulation;
using Terraria;
using Terraria.ModLoader.IO;

namespace Apotheosis.Content.Sigils.Nodes
{
    /// <summary>以降低玩家魔力再生速度为代价周期性产出法阵能量的触发节点定义。</summary>
    public sealed class ManaDrainNodeDefinition : SigilNodeDefinition
    {
        /// <summary>默认回蓝惩罚值。</summary>
        public const int DefaultManaRegenPenalty = 15;

        /// <summary>默认能量发射周期（帧）。</summary>
        public const int DefaultEmitIntervalTicks = 30;

        /// <summary>默认单次产出能量。</summary>
        public const float DefaultOutputEnergy = 100f;

        private const string KeyManaRegenPenalty = "ManaRegenPenalty";
        private const string KeyEmitIntervalTicks = "EmitIntervalTicks";
        private const string KeyOutputEnergy = "OutputEnergy";

        /// <summary>节点激活期间施加给玩家的回蓝惩罚。</summary>
        public int ManaRegenPenalty { get; set; } = DefaultManaRegenPenalty;

        /// <summary>发射一次能量包的间隔帧数。</summary>
        public int EmitIntervalTicks { get; set; } = DefaultEmitIntervalTicks;

        /// <summary>每次发出的能量包初始能量。</summary>
        public float OutputEnergy { get; set; } = DefaultOutputEnergy;

        public override NodeSemantic Semantic => NodeSemantic.Trigger;

        public override void SaveData(TagCompound tag)
        {
            if (ManaRegenPenalty != DefaultManaRegenPenalty)
                tag[KeyManaRegenPenalty] = ManaRegenPenalty;
            if (EmitIntervalTicks != DefaultEmitIntervalTicks)
                tag[KeyEmitIntervalTicks] = EmitIntervalTicks;
            if (OutputEnergy != DefaultOutputEnergy)
                tag[KeyOutputEnergy] = OutputEnergy;
        }

        public override void LoadData(TagCompound tag)
        {
            ManaRegenPenalty = tag.TryGet(KeyManaRegenPenalty, out int penalty) ? penalty : DefaultManaRegenPenalty;
            EmitIntervalTicks = tag.TryGet(KeyEmitIntervalTicks, out int interval) ? interval : DefaultEmitIntervalTicks;
            OutputEnergy = tag.TryGet(KeyOutputEnergy, out float energy) ? energy : DefaultOutputEnergy;
        }

        public override SigilNodeRuntime CreateRuntime() => new ManaDrainNodeRuntime(ManaRegenPenalty, EmitIntervalTicks, OutputEnergy);
    }

    /// <summary>魔力抽取触发节点的运行态，负责登记与撤销回蓝惩罚并定时发射能量包。</summary>
    public sealed class ManaDrainNodeRuntime : SigilNodeRuntime
    {
        private readonly int _manaRegenPenalty;
        private readonly int _emitIntervalTicks;
        private readonly float _outputEnergy;
        private PlayerHandle _appliedPlayer;
        private int _appliedPenalty;
        private int _tickCounter;

        /// <summary>按给定参数创建魔力抽取节点运行态。</summary>
        public ManaDrainNodeRuntime(int manaRegenPenalty, int emitIntervalTicks, float outputEnergy)
        {
            _manaRegenPenalty = Math.Max(0, manaRegenPenalty);
            _emitIntervalTicks = Math.Max(1, emitIntervalTicks);
            _outputEnergy = float.IsFinite(outputEnergy) && outputEnergy > 0f ? outputEnergy : 0f;
        }

        public override void OnActivate(in SigilNodeLifecycleContext context)
        {
            if (_manaRegenPenalty > 0 && context.Host.Player.TryGet(out Player? player))
            {
                player.GetModPlayer<SigilTempStatsPlayer>().AddManaRegenPenalty(_manaRegenPenalty);
                _appliedPlayer = context.Host.Player;
                _appliedPenalty = _manaRegenPenalty;
            }
        }

        public override void OnDeactivate(in SigilNodeLifecycleContext context)
        {
            if (_appliedPenalty > 0 && _appliedPlayer.TryGet(out Player? player))
                player.GetModPlayer<SigilTempStatsPlayer>().RemoveManaRegenPenalty(_appliedPenalty);

            _appliedPlayer = PlayerHandle.Invalid;
            _appliedPenalty = 0;
            _tickCounter = 0;
        }

        public override void OnTick(in SigilTickContext context)
        {
            if (context.State != SigilRuntimeState.Active)
                return;

            _tickCounter++;
            if (_tickCounter < _emitIntervalTicks)
                return;

            _tickCounter = 0;
            if (_outputEnergy > 0f)
                context.TryEmit(new EnergyPacket { Energy = _outputEnergy });
        }
    }
}
