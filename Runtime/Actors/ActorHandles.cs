#nullable enable

using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Apotheosis.Runtime.Foundation;

namespace Apotheosis.Runtime.Actors
{
    /// <summary>Actor 持久化策略。</summary>
    public enum ActorPersistence : byte { Transient = 0, World = 1, Player = 2 }

    /// <summary>逻辑组件更新阶段。</summary>
    public enum ActorUpdatePhase : byte { PreUpdate = 0, Update = 1, LateUpdate = 2 }

    /// <summary>4 字节 Actor 句柄。</summary>
    [StructLayout(LayoutKind.Sequential, Size = 4)]
    public readonly struct ActorHandle : IEquatable<ActorHandle>
    {
        // bit 31: 1=临时(<0), 0=持久化(>0); bit 30(仅正数): 0=World, 1=Player; 0=无效
        internal const int PlayerPersistenceBit = 1 << 30;
        internal const int PersistenceValueMask = PlayerPersistenceBit - 1;

        public static readonly ActorHandle Invalid = default;
        public readonly int Id;

        public ActorHandle(int id) => Id = id;

        public bool HasValue => Id != RuntimeConstants.IndexNone;
        public bool IsTransient => Id < 0;
        public bool IsPersistent => Id > 0;
        public bool IsWorldPersistent => Id > 0 && (Id & PlayerPersistenceBit) == 0;
        public bool IsPlayerPersistent => Id > 0 && (Id & PlayerPersistenceBit) != 0;
        public bool IsValid => ActorSystem.IsAlive(this);

        public bool Equals(ActorHandle other) => Id == other.Id;
        public override bool Equals(object? obj) => obj is ActorHandle other && Equals(other);
        public override int GetHashCode() => Id;
        public static bool operator ==(ActorHandle left, ActorHandle right) => left.Id == right.Id;
        public static bool operator !=(ActorHandle left, ActorHandle right) => left.Id != right.Id;
        public override string ToString() => HasValue ? $"ActorHandle({Id})" : "ActorHandle(Invalid)";
    }

    /// <summary>8 字节无类型组件句柄。</summary>
    [StructLayout(LayoutKind.Sequential, Size = 8)]
    public readonly struct ComponentHandle : IEquatable<ComponentHandle>
    {
        public static readonly ComponentHandle Invalid = default;
        public readonly ActorHandle Actor;
        public readonly int ComponentId;

        public ComponentHandle(ActorHandle actor, int componentId) { Actor = actor; ComponentId = componentId; }

        public bool HasValue => Actor.HasValue && ComponentId > 0;
        public bool IsValid => ActorSystem.TryGetComponent(this, out _);
        public bool TryGet([NotNullWhen(true)] out Component? component) => ActorSystem.TryGetComponent(this, out component);
        public bool TryGet<T>([NotNullWhen(true)] out T? component) where T : Component => ActorSystem.TryGetComponent(this, out component);

        public bool Equals(ComponentHandle other) => Actor.Id == other.Actor.Id && ComponentId == other.ComponentId;
        public override bool Equals(object? obj) => obj is ComponentHandle other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(Actor.Id, ComponentId);
        public static bool operator ==(ComponentHandle left, ComponentHandle right) => left.Equals(right);
        public static bool operator !=(ComponentHandle left, ComponentHandle right) => !left.Equals(right);
        public override string ToString() => HasValue ? $"ComponentHandle({Actor.Id}#{ComponentId})" : "ComponentHandle(Invalid)";
    }

    /// <summary>8 字节强类型组件句柄。</summary>
    [StructLayout(LayoutKind.Sequential, Size = 8)]
    public readonly struct ComponentHandle<T> : IEquatable<ComponentHandle<T>> where T : Component
    {
        public static readonly ComponentHandle<T> Invalid = default;
        public readonly ActorHandle Actor;
        public readonly int ComponentId;

        public ComponentHandle(ActorHandle actor, int componentId) { Actor = actor; ComponentId = componentId; }

        public bool HasValue => Actor.HasValue && ComponentId > 0;
        public bool IsValid => ActorSystem.TryGetComponent<T>(this, out _);
        public static implicit operator ComponentHandle(ComponentHandle<T> handle) => new(handle.Actor, handle.ComponentId);
        public bool TryGet([NotNullWhen(true)] out T? component) => ActorSystem.TryGetComponent(this, out component);

        public bool Equals(ComponentHandle<T> other) => Actor.Id == other.Actor.Id && ComponentId == other.ComponentId;
        public override bool Equals(object? obj) => obj is ComponentHandle<T> other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(Actor.Id, ComponentId);
        public static bool operator ==(ComponentHandle<T> left, ComponentHandle<T> right) => left.Equals(right);
        public static bool operator !=(ComponentHandle<T> left, ComponentHandle<T> right) => !left.Equals(right);
        public override string ToString() => HasValue ? $"ComponentHandle<{typeof(T).Name}>({Actor.Id}#{ComponentId})" : $"ComponentHandle<{typeof(T).Name}>(Invalid)";
    }
}
