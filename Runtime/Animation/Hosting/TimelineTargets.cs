#nullable enable

using System;
using System.Collections.Generic;
using Apotheosis.Runtime.Actors.Items;
using Apotheosis.Runtime.Animation.Skeleton.Adapters;
using Apotheosis.Runtime.Rendering.Instances;
using Apotheosis.Runtime.Rendering.PostProcess;
using Terraria;

namespace Apotheosis.Runtime.Animation.Hosting
{
    /// <summary>全局时间轴槽位目标类型映射表与标准槽位标识格式化工具。</summary>
    public static partial class TimelineTargets
    {
        /// <summary>全局时间轴槽位目标类型键到运行时目标类型的映射表。</summary>
        public static readonly IReadOnlyDictionary<string, Type> Types = new Dictionary<string, Type>(StringComparer.Ordinal)
        {
            ["player"] = typeof(Player),
            ["player_anim"] = typeof(AnimationRuntime),
            ["player_rig"] = typeof(VanillaPlayerRig),
            ["item"] = typeof(TimelineDrivenActor),
            ["item_anim"] = typeof(AnimationRuntime),
            ["item_sprite"] = typeof(SpriteRenderInstance),
            ["npc"] = typeof(NPC),
            ["projectile"] = typeof(Projectile),
            ["bloom"] = typeof(BloomSettings),
            ["distortion"] = typeof(DistortionSettings),
            ["color_adjustments"] = typeof(ColorAdjustmentsSettings),
            ["split_toning"] = typeof(SplitToningSettings),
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
