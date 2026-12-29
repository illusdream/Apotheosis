#nullable enable

using Apotheosis.Runtime.Foundation.Transform;
using Apotheosis.Runtime.Timeline;
using Terraria;

namespace Apotheosis.Runtime.Entities
{
    /// <summary>向时间轴暴露原版 NPC 实例的输入集合。</summary>
    [TimelineInput(DefaultId)]
    public sealed class NpcTimelineInput(NpcHandle handle) : TimelineInput
    {
        /// <summary>推荐默认输入标识。</summary>
        public const string DefaultId = "npc";

        /// <summary>关联的原版 NPC 代际句柄。</summary>
        public NpcHandle Handle { get; } = handle;

        /// <summary>存活状态下经句柄解析出的原版 NPC 叶目标。</summary>
        [TimelineTarget("self")]
        public NPC? Self => Handle.TryGet(out NPC? npc) ? npc : null;

        /// <summary>尝试获取原版 NPC 的根变换节点句柄。</summary>
        [TimelineTarget("transform")]
        public bool TryGetTransform(out TransformHandle transform)
        {
            if (!Handle.TryGet(out NPC? npc))
            {
                transform = default;
                return false;
            }

            TransformNode node = npc.GetTransform();
            // 仅对 Pull 绑定即时同步一次，避免同帧读取滞后且不干扰 Push/Manual 模式。
            if (node.Binding is { SyncMode: TransformSyncMode.Pull })
                node.SyncFromTarget();

            TransformHandle handle = node.GetHandle();
            if (!handle.IsValid)
            {
                transform = default;
                return false;
            }

            transform = handle;
            return true;
        }
    }

    /// <summary>向时间轴暴露原版弹幕实例的输入集合。</summary>
    [TimelineInput(DefaultId)]
    public sealed class ProjectileTimelineInput(ProjectileHandle handle) : TimelineInput
    {
        /// <summary>推荐默认输入标识。</summary>
        public const string DefaultId = "projectile";

        /// <summary>关联的原版弹幕代际句柄。</summary>
        public ProjectileHandle Handle { get; } = handle;

        /// <summary>存活状态下经句柄解析出的原版弹幕叶目标。</summary>
        [TimelineTarget("self")]
        public Projectile? Self => Handle.TryGet(out Projectile? projectile) ? projectile : null;

        /// <summary>尝试获取原版弹幕的根变换节点句柄。</summary>
        [TimelineTarget("transform")]
        public bool TryGetTransform(out TransformHandle transform)
        {
            if (!Handle.TryGet(out Projectile? projectile))
            {
                transform = default;
                return false;
            }

            TransformNode node = projectile.GetTransform();
            // 仅对 Pull 绑定即时同步一次，避免同帧读取滞后且不干扰 Push/Manual 模式。
            if (node.Binding is { SyncMode: TransformSyncMode.Pull })
                node.SyncFromTarget();

            TransformHandle handle = node.GetHandle();
            if (!handle.IsValid)
            {
                transform = default;
                return false;
            }

            transform = handle;
            return true;
        }
    }
}
