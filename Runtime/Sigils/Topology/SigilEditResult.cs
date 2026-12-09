#nullable enable

namespace Apotheosis.Runtime.Sigils.Topology
{
    /// <summary>表示法阵构筑操作的结果。</summary>
    public enum SigilEditResult
    {
        Success,
        InvalidLevel,
        RingAlreadyAttached,
        LevelOccupied,
        RingNotFound,
        RingNotRemovable,
        SlotNotFound,
        SlotNotEditable,
        NodeAlreadyAttached,
        NodeRejected,
        SelfConnection,
        DuplicateConnection,
        MissingRequiredPort,
        PortLimitReached,
        LockedConnectionConflict,
        ConnectionNotFound
    }
}
