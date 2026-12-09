#nullable enable

namespace Apotheosis.Runtime.Sigils.Topology
{
    /// <summary>按环层级和槽位序号定位节点。</summary>
    public readonly record struct SlotAddress(SigilRingLevelId Level, int SlotIndex)
    {
        public override string ToString() => $"{Level}[{SlotIndex}]";
    }
}
