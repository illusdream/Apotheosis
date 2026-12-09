#nullable enable

namespace Apotheosis.Runtime.Sigils.Topology
{
    /// <summary>表示法阵构筑操作的结果。</summary>
    public enum SigilEditResult
    {
        /// <summary>构筑操作成功。</summary>
        Success,
        /// <summary>环未指定有效层级。</summary>
        InvalidLevel,
        /// <summary>环已挂载到法阵。</summary>
        RingAlreadyAttached,
        /// <summary>目标层级已被其他环占用。</summary>
        LevelOccupied,
        /// <summary>指定层级上没有环。</summary>
        RingNotFound,
        /// <summary>环的移除规则拒绝此次操作。</summary>
        RingNotRemovable,
        /// <summary>指定地址无法解析到槽位。</summary>
        SlotNotFound,
        /// <summary>目标槽位不允许编辑。</summary>
        SlotNotEditable,
        /// <summary>节点已挂载在其他槽位。</summary>
        NodeAlreadyAttached,
        /// <summary>挂载规则拒绝将节点放入目标槽位。</summary>
        NodeRejected,
        /// <summary>连接的起点与终点是同一槽位。</summary>
        SelfConnection,
        /// <summary>起点到终点的同向连接已存在。</summary>
        DuplicateConnection,
        /// <summary>起点缺少输出端口或终点缺少输入端口。</summary>
        MissingRequiredPort,
        /// <summary>连接将超过端口允许的连接数。</summary>
        PortLimitReached,
        /// <summary>此次编辑与锁定连接冲突。</summary>
        LockedConnectionConflict,
        /// <summary>未找到指定连接。</summary>
        ConnectionNotFound
    }
}
