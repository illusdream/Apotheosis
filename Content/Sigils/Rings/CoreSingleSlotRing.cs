#nullable enable

using Apotheosis.Runtime.Sigils.Topology;
using Microsoft.Xna.Framework;

namespace Apotheosis.Content.Sigils.Rings
{
    /// <summary>包含单个可编辑中心空槽的基础中心环。</summary>
    public sealed class CoreSingleSlotRing : SigilRingDefinition
    {
        private static readonly RingSlot[] DefaultSlots =
        [
            new RingSlot(Vector2.Zero, "Core", IsEditable: true)
        ];

        /// <summary>环占用的中心层级。</summary>
        public override SigilRingLevelId Level => SigilRingLevelId.CoreRingLevel;

        /// <summary>创建默认空槽的中心单槽环。</summary>
        public CoreSingleSlotRing() : base(DefaultSlots)
        {
        }
    }
}
