#nullable enable

using System;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Sigils.Topology;

namespace Apotheosis.Runtime.Sigils.Simulation
{
    /// <summary>记录能量包在有向连接上的传输进度。</summary>
    public struct InFlightPacket
    {
        /// <summary>出发槽位。</summary>
        public SlotAddress Source { get; }

        internal int TargetRingIndex { get; }

        /// <summary>目标槽位地址。</summary>
        public SlotAddress TargetAddress { get; }

        /// <summary>目标槽位。</summary>
        public SlotAddress Target => TargetAddress;

        /// <summary>到达所需的总帧数。</summary>
        public int TotalTicks { get; }

        /// <summary>已传输的帧数。</summary>
        public int ElapsedTicks => TotalTicks - RemainingTicks;

        /// <summary>距离到达剩余的帧数。</summary>
        public int RemainingTicks { get; internal set; }

        /// <summary>当前传输进度。</summary>
        public float Progress
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => TotalTicks > 0 ? Math.Clamp((float)ElapsedTicks / TotalTicks, 0f, 1f) : 1f;
        }

        /// <summary>正在传输的能量包。</summary>
        public EnergyPacket Packet { get; }

        internal float LossPerTick { get; }

        internal InFlightPacket(SlotAddress source, int targetRingIndex, SlotAddress targetAddress, EnergyPacket packet, int totalTicks, float lossPerTick)
        {
            Source = source;
            TargetRingIndex = targetRingIndex;
            TargetAddress = targetAddress;
            Packet = packet;
            TotalTicks = totalTicks;
            RemainingTicks = totalTicks;
            LossPerTick = lossPerTick;
        }
    }
}
