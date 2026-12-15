#nullable enable

using System;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Actors;
using Apotheosis.Runtime.Entities;
using Apotheosis.Runtime.Foundation.Transform;
using Terraria;

namespace Apotheosis.Runtime.Sigils.Hosting
{
    /// <summary>描述法阵绑定的宿主及其关联实体。</summary>
    public readonly struct SigilHost : IEquatable<SigilHost>
    {
        public SigilHostKind Kind { get; }
        public PlayerHandle Player { get; }
        public Item? Item { get; }
        public ActorHandle Actor { get; }
        public ProjectileHandle Projectile { get; }
        public NpcHandle Npc { get; }
        public TransformHandle Transform { get; }

        /// <summary>是否绑定了载体变换。</summary>
        public bool HasCarrierTransform
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => Kind == SigilHostKind.Carrier && Transform != TransformHandle.Invalid;
        }

        private SigilHost(SigilHostKind kind, PlayerHandle player, Item? item, ActorHandle actor, ProjectileHandle projectile, NpcHandle npc, TransformHandle transform)
        {
            Kind = kind;
            Player = player;
            Item = item;
            Actor = actor;
            Projectile = projectile;
            Npc = npc;
            Transform = transform;
        }

        /// <summary>返回清除变换绑定后的宿主。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public SigilHost WithoutCarrierTransform() => new(Kind, Player, Item, Actor, Projectile, Npc, default);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static SigilHost ForInventoryItem(PlayerHandle player, Item? item) => new(SigilHostKind.InventoryItem, player, item, default, default, default, default);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static SigilHost ForActor(ActorHandle actor, PlayerHandle player = default, TransformHandle transform = default)
            => new(SigilHostKind.Carrier, player, null, actor, default, default, transform);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static SigilHost ForProjectile(ProjectileHandle projectile, PlayerHandle player = default, TransformHandle transform = default)
            => new(SigilHostKind.Carrier, player, null, default, projectile, default, transform);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static SigilHost ForNpc(NpcHandle npc, TransformHandle transform = default) => new(SigilHostKind.Carrier, default, null, default, default, npc, transform);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static SigilHost ForCarrier(TransformHandle transform = default) => new(SigilHostKind.Carrier, default, null, default, default, default, transform);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static SigilHost ForWorld(TransformHandle transform = default) => new(SigilHostKind.World, default, null, default, default, default, transform);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Equals(SigilHost other)
        {
            return Kind == other.Kind && Player == other.Player && ReferenceEquals(Item, other.Item)
                && Actor == other.Actor && Projectile == other.Projectile && Npc == other.Npc && Transform == other.Transform;
        }

        public override bool Equals(object? obj) => obj is SigilHost other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(Kind, Player, RuntimeHelpers.GetHashCode(Item), Actor, Projectile, Npc, Transform);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool operator ==(SigilHost left, SigilHost right) => left.Equals(right);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool operator !=(SigilHost left, SigilHost right) => !left.Equals(right);
    }
}
