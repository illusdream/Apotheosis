#nullable enable

namespace Apotheosis.Runtime.Sigils.Topology
{
    /// <summary>描述两个槽位之间的有向连接。</summary>
    public readonly record struct SigilConnection(SlotAddress Source, SlotAddress Target, float Distance, bool IsLocked);
}
