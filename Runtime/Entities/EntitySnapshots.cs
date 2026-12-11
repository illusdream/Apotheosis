#nullable enable

using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using Terraria;

namespace Apotheosis.Runtime.Entities
{
    /// <summary>弹幕冻结状态快照。</summary>
    public readonly struct ProjectileSnapshot
    {
        public readonly int Type;
        public readonly int WhoAmI;
        public readonly int Owner;
        public readonly int Damage;
        public readonly Vector2 Position;
        public readonly Vector2 Size;
        public readonly Vector2 Velocity;
        public readonly float Rotation;
        public readonly float Scale;
        public readonly float KnockBack;
        public readonly bool Friendly;
        public readonly bool Hostile;

        public ProjectileSnapshot(
            int type,
            int whoAmI,
            int owner,
            Vector2 position,
            Vector2 size,
            Vector2 velocity,
            float rotation,
            float scale,
            int damage,
            float knockBack,
            bool friendly,
            bool hostile)
        {
            Type = type;
            WhoAmI = whoAmI;
            Owner = owner;
            Position = position;
            Size = size;
            Velocity = velocity;
            Rotation = rotation;
            Scale = scale;
            Damage = damage;
            KnockBack = knockBack;
            Friendly = friendly;
            Hostile = hostile;
        }

        public Vector2 Center
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                return Position + Size * 0.5f;
            }
        }

        public Rectangle Hitbox
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                return new((int)Position.X, (int)Position.Y, (int)Size.X, (int)Size.Y);
            }
        }

        /// <summary>从原版弹幕实例提取快照。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ProjectileSnapshot From(Projectile projectile)
        {
            return new(
                projectile.type,
                projectile.whoAmI,
                projectile.owner,
                projectile.position,
                projectile.Size,
                projectile.velocity,
                projectile.rotation,
                projectile.scale,
                projectile.damage,
                projectile.knockBack,
                projectile.friendly,
                projectile.hostile);
        }
    }

    /// <summary>NPC 冻结状态快照。</summary>
    public readonly struct NpcSnapshot
    {
        public readonly int Type;
        public readonly int NetID;
        public readonly int WhoAmI;
        public readonly int LifeMax;
        public readonly int Damage;
        public readonly int Defense;
        public readonly Vector2 Position;
        public readonly Vector2 Size;
        public readonly Vector2 Velocity;
        public readonly float Rotation;
        public readonly float Scale;
        public readonly bool Friendly;
        public readonly bool Boss;

        public NpcSnapshot(
            int type,
            int netID,
            int whoAmI,
            Vector2 position,
            Vector2 size,
            Vector2 velocity,
            float rotation,
            float scale,
            int lifeMax,
            int damage,
            int defense,
            bool friendly,
            bool boss)
        {
            Type = type;
            NetID = netID;
            WhoAmI = whoAmI;
            Position = position;
            Size = size;
            Velocity = velocity;
            Rotation = rotation;
            Scale = scale;
            LifeMax = lifeMax;
            Damage = damage;
            Defense = defense;
            Friendly = friendly;
            Boss = boss;
        }

        public Vector2 Center
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                return Position + Size * 0.5f;
            }
        }

        public Rectangle Hitbox
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                return new((int)Position.X, (int)Position.Y, (int)Size.X, (int)Size.Y);
            }
        }

        /// <summary>从原版 NPC 实例提取快照。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static NpcSnapshot From(NPC npc)
        {
            return new(
                npc.type,
                npc.netID,
                npc.whoAmI,
                npc.position,
                npc.Size,
                npc.velocity,
                npc.rotation,
                npc.scale,
                npc.lifeMax,
                npc.damage,
                npc.defense,
                npc.friendly,
                npc.boss);
        }
    }
}
