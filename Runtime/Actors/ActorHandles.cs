#nullable enable

using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Apotheosis.Runtime.Foundation;

namespace Apotheosis.Runtime.Actors
{
    /// <summary>Actor 持久化策略。</summary>
    public enum ActorPersistence : byte
    {
        /// <summary>临时 Actor，不随世界存档保存。</summary>
        Transient = 0,
        /// <summary>随世界存档保存的 Actor。</summary>
        World = 1
    }

    /// <summary>逻辑组件更新阶段。</summary>
    public enum ActorUpdatePhase : byte
    {
        /// <summary>在常规组件更新前执行。</summary>
        PreUpdate = 0,
        /// <summary>在常规组件更新阶段执行。</summary>
        Update = 1,
        /// <summary>在常规组件更新后执行。</summary>
        LateUpdate = 2
    }

    /// <summary>4 字节 Actor 句柄。</summary>
    [StructLayout(LayoutKind.Sequential, Size = 4)]
    public readonly struct ActorHandle : IEquatable<ActorHandle>
    {
        // 0=无效, <0=临时(不随世界序列化，含 PlayerActor), >0=世界持久化(1..int.MaxValue)
        public static readonly ActorHandle Invalid = default;
        public readonly int Id;

        public ActorHandle(int id) => Id = id;

        public bool HasValue => Id != RuntimeConstants.IndexNone;
        public bool IsTransient => Id < 0;
        public bool IsPersistent => Id > 0;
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
