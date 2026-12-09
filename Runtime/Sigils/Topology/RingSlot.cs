#nullable enable

using Microsoft.Xna.Framework;

namespace Apotheosis.Runtime.Sigils.Topology
{
    /// <summary>描述槽位的局部位置、样式与编辑规则。</summary>
    public readonly record struct RingSlot(Vector2 LocalPosition, string StyleId, bool IsEditable);
}
