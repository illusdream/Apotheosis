#nullable enable

using System;
using Apotheosis.Content.Sigils.Nodes;
using Apotheosis.Runtime.Sigils.Nodes;
using Apotheosis.Runtime.Sigils.Topology;
using Microsoft.Xna.Framework;

namespace Apotheosis.Content.Sigils.Rings
{
    /// <summary>勘测防卫步枪制式外环，按 120° 均分三个不可换节点槽位。</summary>
    public sealed class SurveyorRifleOuterRing : SigilRingDefinition
    {
        /// <summary>外环槽位分布半径。</summary>
        public const float Radius = 60f;

        private static readonly RingSlot[] DefaultSlots =
        [
            new RingSlot(CreateSlotPosition(-90f), "SurveyorOuterTrigger", IsEditable: false),
            new RingSlot(CreateSlotPosition(30f), "SurveyorOuterFunction", IsEditable: false),
            new RingSlot(CreateSlotPosition(150f), "SurveyorOuterTarget", IsEditable: false)
        ];

        /// <summary>环占用的外环层级。</summary>
        public override SigilRingLevelId Level => SigilRingLevelId.OuterRingLevel;

        /// <summary>创建勘测防卫步枪制式外环。</summary>
        public SurveyorRifleOuterRing() : base(DefaultSlots)
        {
        }

        /// <summary>按固定槽位索引创建默认制式节点。</summary>
        public override SigilNodeDefinition? CreateDefaultNode(int slotIndex) => slotIndex switch
        {
            0 => new ManaDrainNodeDefinition(),
            1 => new PhaseWarpNodeDefinition(),
            2 => new WeaponEnhanceNodeDefinition(),
            _ => null
        };

        private static Vector2 CreateSlotPosition(float degrees)
        {
            float radians = MathHelper.ToRadians(degrees);
            return new Vector2(MathF.Cos(radians), MathF.Sin(radians)) * Radius;
        }
    }
}
