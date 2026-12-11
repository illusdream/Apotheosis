#nullable enable

using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Apotheosis.Runtime.Foundation;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;

namespace Apotheosis.Runtime.Entities
{
    /// <summary>4 字节弹幕强类型句柄，支持存活查询与消亡后 2 周期墓碑快照；16 位代际（1..65535）采用有限代际窗口并跳零回绕。</summary>
    [StructLayout(LayoutKind.Sequential, Size = 4)]
    public readonly struct ProjectileHandle : IEquatable<ProjectileHandle>
    {
        public static readonly ProjectileHandle Invalid = default;

        public readonly ushort Slot;
        public readonly ushort Generation;

        internal ProjectileHandle(ushort slot, ushort generation)
        {
            Slot = slot;
            Generation = generation;
        }

        public bool HasValue
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                return Slot != RuntimeConstants.IndexNone
                    && Generation != RuntimeConstants.IndexNone;
            }
        }

        public EntityHandleState State
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                return EntityHandleSystem.Projectiles.GetState(Slot, Generation);
            }
        }

        public bool IsValid
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                return State != EntityHandleState.Invalid;
            }
        }

        public bool IsAlive
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                return State == EntityHandleState.Alive;
            }
        }

        public bool IsTombstone
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                return State == EntityHandleState.Tombstone;
            }
        }

        public bool HasSnapshot
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                return State != EntityHandleState.Invalid;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGet([NotNullWhen(true)] out Projectile? projectile)
        {
            return EntityHandleSystem.Projectiles.TryGetLive(Slot, Generation, out projectile);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGetSnapshot(out ProjectileSnapshot snapshot)
        {
            return EntityHandleSystem.Projectiles.TryGetSnapshot(Slot, Generation, out snapshot);
        }

        /// <summary>生成新弹幕并返回其强类型句柄；超出上限或索引无效时返回 <see cref="Invalid"/>。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ProjectileHandle NewProjectile(
            IEntitySource spawnSource, Vector2 position, Vector2 velocity, int Type, int Damage, float KnockBack,
            int Owner = -1, float ai0 = 0f, float ai1 = 0f, float ai2 = 0f, NewProjectileModifier? modifer = null)
        {
            int index = Projectile.NewProjectile(spawnSource, position, velocity, Type, Damage, KnockBack, Owner, ai0, ai1, ai2, modifer);
            if ((uint)index < (uint)Main.maxProjectiles && (uint)index < (uint)Main.projectile.Length)
            {
                return Main.projectile[index].GetHandle();
            }

            return ProjectileHandle.Invalid;
        }

        /// <summary>生成新弹幕并返回其强类型句柄；超出上限或索引无效时返回 <see cref="Invalid"/>。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ProjectileHandle NewProjectile(
            IEntitySource spawnSource, float X, float Y, float SpeedX, float SpeedY, int Type, int Damage, float KnockBack,
            int Owner = -1, float ai0 = 0f, float ai1 = 0f, float ai2 = 0f, NewProjectileModifier? modifer = null)
        {
            int index = Projectile.NewProjectile(spawnSource, X, Y, SpeedX, SpeedY, Type, Damage, KnockBack, Owner, ai0, ai1, ai2, modifer);
            if ((uint)index < (uint)Main.maxProjectiles && (uint)index < (uint)Main.projectile.Length)
            {
                return Main.projectile[index].GetHandle();
            }

            return ProjectileHandle.Invalid;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Equals(ProjectileHandle other)
        {
            return Slot == other.Slot && Generation == other.Generation;
        }

        public override bool Equals(object? obj)
        {
            return obj is ProjectileHandle other && Equals(other);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public override int GetHashCode()
        {
            return (Generation << 16) | Slot;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool operator ==(ProjectileHandle left, ProjectileHandle right)
        {
            return left.Equals(right);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool operator !=(ProjectileHandle left, ProjectileHandle right)
        {
            return !left.Equals(right);
        }

        public override string ToString()
        {
            return HasValue
                ? $"ProjectileHandle({Slot}#{Generation})"
                : "ProjectileHandle(Invalid)";
        }
    }

    /// <summary>4 字节 NPC 强类型句柄，支持存活查询与消亡后 2 周期墓碑快照；16 位代际（1..65535）采用有限代际窗口并跳零回绕。</summary>
    [StructLayout(LayoutKind.Sequential, Size = 4)]
    public readonly struct NpcHandle : IEquatable<NpcHandle>
    {
        public static readonly NpcHandle Invalid = default;

        public readonly ushort Slot;
        public readonly ushort Generation;

        internal NpcHandle(ushort slot, ushort generation)
        {
            Slot = slot;
            Generation = generation;
        }

        public bool HasValue
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                return Slot != RuntimeConstants.IndexNone
                    && Generation != RuntimeConstants.IndexNone;
            }
        }

        public EntityHandleState State
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                return EntityHandleSystem.Npcs.GetState(Slot, Generation);
            }
        }

        public bool IsValid
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                return State != EntityHandleState.Invalid;
            }
        }

        public bool IsAlive
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                return State == EntityHandleState.Alive;
            }
        }

        public bool IsTombstone
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                return State == EntityHandleState.Tombstone;
            }
        }

        public bool HasSnapshot
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                return State != EntityHandleState.Invalid;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGet([NotNullWhen(true)] out NPC? npc)
        {
            return EntityHandleSystem.Npcs.TryGetLive(Slot, Generation, out npc);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGetSnapshot(out NpcSnapshot snapshot)
        {
            return EntityHandleSystem.Npcs.TryGetSnapshot(Slot, Generation, out snapshot);
        }

        /// <summary>生成新 NPC 并返回其强类型句柄；超出上限或索引无效时返回 <see cref="Invalid"/>。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static NpcHandle NewNPC(
            IEntitySource source, int X, int Y, int Type,
            int Start = 0, float ai0 = 0f, float ai1 = 0f, float ai2 = 0f, float ai3 = 0f, int Target = 255)
        {
            int index = NPC.NewNPC(source, X, Y, Type, Start, ai0, ai1, ai2, ai3, Target);
            if ((uint)index < (uint)Main.maxNPCs && (uint)index < (uint)Main.npc.Length)
            {
                return Main.npc[index].GetHandle();
            }

            return NpcHandle.Invalid;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Equals(NpcHandle other)
        {
            return Slot == other.Slot && Generation == other.Generation;
        }

        public override bool Equals(object? obj)
        {
            return obj is NpcHandle other && Equals(other);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public override int GetHashCode()
        {
            return (Generation << 16) | Slot;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool operator ==(NpcHandle left, NpcHandle right)
        {
            return left.Equals(right);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool operator !=(NpcHandle left, NpcHandle right)
        {
            return !left.Equals(right);
        }

        public override string ToString()
        {
            return HasValue
                ? $"NpcHandle({Slot}#{Generation})"
                : "NpcHandle(Invalid)";
        }
    }

    /// <summary>本机单世界玩家进退场代际句柄（无墓碑快照）；16 位代际（1..65535）采用有限代际窗口并跳零回绕，绝不可跨网络同步。</summary>
    [StructLayout(LayoutKind.Sequential, Size = 4)]
    public readonly struct PlayerHandle : IEquatable<PlayerHandle>
    {
        public static readonly PlayerHandle Invalid = default;

        public readonly byte Index;
        public readonly ushort Generation;

        internal PlayerHandle(byte index, ushort generation)
        {
            Index = index;
            Generation = generation;
        }

        public bool HasValue
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                return Generation != RuntimeConstants.IndexNone;
            }
        }

        public bool IsValid
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                return EntityHandleSystem.Players.TryGet(this, out _);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGet([NotNullWhen(true)] out Player? player)
        {
            return EntityHandleSystem.Players.TryGet(this, out player);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Equals(PlayerHandle other)
        {
            return Index == other.Index && Generation == other.Generation;
        }

        public override bool Equals(object? obj)
        {
            return obj is PlayerHandle other && Equals(other);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public override int GetHashCode()
        {
            return (Generation << 8) | Index;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool operator ==(PlayerHandle left, PlayerHandle right)
        {
            return left.Equals(right);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool operator !=(PlayerHandle left, PlayerHandle right)
        {
            return !left.Equals(right);
        }

        public override string ToString()
        {
            return HasValue
                ? $"PlayerHandle({Index}#{Generation})"
                : "PlayerHandle(Invalid)";
        }
    }
}
