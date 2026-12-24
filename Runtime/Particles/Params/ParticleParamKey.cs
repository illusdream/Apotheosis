#nullable enable

using System;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading;

namespace Apotheosis.Runtime.Particles.Params
{
    /// <summary>粒子动态参数键全局 ID 分配器与调试名称表。</summary>
    internal static class ParticleParamKeyRegistry
    {
        // 从 1 开始递增分配，0 保留为 default 无效键
        internal static int _nextId;

#if DEBUG
        private static readonly ConcurrentDictionary<ushort, string> DebugNames = new();
#endif

        internal static ushort Allocate(string? name)
        {
            int next = Interlocked.Increment(ref _nextId);
            if ((uint)next > ushort.MaxValue)
                throw new InvalidOperationException($"粒子动态参数键数量已达上限 ({ushort.MaxValue})。");

            ushort id = (ushort)next;
#if DEBUG
            DebugNames[id] = string.IsNullOrWhiteSpace(name) ? $"Param#{id}" : name;
#endif
            return id;
        }

#if DEBUG
        internal static string GetDebugName(ushort id)
            => id != 0 && DebugNames.TryGetValue(id, out string? name) ? name : $"Param#{id}";
#endif
    }

    /// <summary>类型安全的粒子动态参数键（2 字节只读句柄，<c>default</c> 表示无效键）。</summary>
    public readonly struct ParticleParamKey<T> : IEquatable<ParticleParamKey<T>> where T : unmanaged
    {
        /// <summary>全局唯一参数键编号（<c>0</c> 表示无效键）。</summary>
        public readonly ushort Id;

        /// <summary>当前参数键是否有效。</summary>
        public bool IsValid => Id != 0;

        private ParticleParamKey(ushort id) => Id = id;

        /// <summary>注册并分配一个新的强类型动态参数键（应在静态只读字段中定义复用）。</summary>
        public static ParticleParamKey<T> Define(string name) => new(ParticleParamKeyRegistry.Allocate(name));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Equals(ParticleParamKey<T> other) => Id == other.Id;

        public override bool Equals(object? obj) => obj is ParticleParamKey<T> other && Id == other.Id;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public override int GetHashCode() => Id;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool operator ==(ParticleParamKey<T> left, ParticleParamKey<T> right) => left.Id == right.Id;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool operator !=(ParticleParamKey<T> left, ParticleParamKey<T> right) => left.Id != right.Id;

        public override string ToString()
        {
            if (Id == 0)
                return "ParamKey(Invalid)";

#if DEBUG
            return $"{ParticleParamKeyRegistry.GetDebugName(Id)} (#{Id}, {typeof(T).Name})";
#else
            return $"Param#{Id} ({typeof(T).Name})";
#endif
        }
    }
}
