#nullable enable

using System;
using System.Collections.Generic;
using Apotheosis.Runtime.Actors.Items;
using Apotheosis.Runtime.Animation;
using Apotheosis.Runtime.Animation.Skeleton.Adapters;
using Terraria;

namespace Apotheosis.Runtime.Timeline.Hosting
{
    /// <summary>全局时间轴槽位目标类型映射表与标准槽位标识格式化工具。</summary>
    public static partial class TimelineTargets
    {
        /// <summary>全局时间轴槽位目标类型键到运行时目标类型与分组路径的映射表。</summary>
        public static readonly IReadOnlyDictionary<string, (Type Type, string Category)> Types = new Dictionary<string, (Type Type, string Category)>(StringComparer.Ordinal)
        {
            ["player"] = (typeof(Player), "Player"),
            ["player_anim"] = (typeof(AnimationRuntime), "Player"),
            ["player_rig"] = (typeof(VanillaPlayerRig), "Player"),
            ["item"] = (typeof(TimelineDrivenActor), "Item"),
            ["item_anim"] = (typeof(AnimationRuntime), "Item"),
            ["npc"] = (typeof(NPC), "Entity"),
            ["projectile"] = (typeof(Projectile), "Entity"),
            ["bloom"] = (typeof(AnimationRuntime), "PostProcess"),
            ["distortion"] = (typeof(AnimationRuntime), "PostProcess"),
            ["color_adjustments"] = (typeof(AnimationRuntime), "PostProcess"),
            ["split_toning"] = (typeof(AnimationRuntime), "PostProcess"),
        };

        /// <summary>按目标类型键与实例索引格式化标准槽位标识。</summary>
        public static string GetSlotId(string targetType, int index = 0)
        {
            ArgumentException.ThrowIfNullOrEmpty(targetType);
            ArgumentOutOfRangeException.ThrowIfNegative(index);
            return $"{targetType}_{index}";
        }
    }
}
