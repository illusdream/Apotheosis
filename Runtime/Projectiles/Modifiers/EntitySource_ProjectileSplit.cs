#nullable enable

using Terraria;
using Terraria.DataStructures;

namespace Apotheosis.Runtime.Projectiles.Modifiers
{
    /// <summary>标识由弹幕分裂修饰派生出的副弹幕实体来源，防止递归二次分裂。</summary>
    public sealed class EntitySource_ProjectileSplit : EntitySource_Parent
    {
        /// <summary>构造以主弹幕为父实体的分裂来源。</summary>
        public EntitySource_ProjectileSplit(Projectile parent, string? context = null) : base(parent, context) { }
    }
}
