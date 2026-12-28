#nullable enable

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
    }
}
