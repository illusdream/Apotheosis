#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Apotheosis.Runtime.Particles.Params
{
    /// <summary>粒子动态参数键全局按名幂等注册表与编号查询工具。</summary>
    public static class ParticleParamKeyRegistry
    {
        private static readonly object SyncLock = new();
        private static readonly Dictionary<string, (ushort Id, Type ValueType)> NameToEntry = new(StringComparer.Ordinal);
        private static readonly Dictionary<ushort, string> IdToName = new();

        // 从 1 开始递增分配，0 保留为 default 无效键
        private static int _nextId;

        internal static ushort GetOrAllocate(string name, Type valueType)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);

            lock (SyncLock)
            {
                if (NameToEntry.TryGetValue(name, out (ushort Id, Type ValueType) existing))
                {
                    if (existing.ValueType != valueType)
                        throw new InvalidOperationException($"粒子动态参数键 '{name}' 已注册为类型 '{existing.ValueType.FullName}'，无法以类型 '{valueType.FullName}' 重复定义。");
                    return existing.Id;
                }

                if (_nextId >= ushort.MaxValue)
                    throw new InvalidOperationException($"粒子动态参数键数量已达上限 ({ushort.MaxValue})。");

                ushort id = (ushort)(++_nextId);
                NameToEntry.Add(name, (id, valueType));
                IdToName.Add(id, name);
                return id;
            }
        }

        /// <summary>按参数键编号查询已注册的参数名称。</summary>
        public static bool TryGetName(ushort id, [NotNullWhen(true)] out string? name)
        {
            if (id == 0)
            {
                name = null;
                return false;
            }

            lock (SyncLock)
                return IdToName.TryGetValue(id, out name);
        }

        internal static string GetDebugName(ushort id)
            => TryGetName(id, out string? name) ? name : $"Param#{id}";
    }

    /// <summary>类型安全的粒子动态参数键（2 字节只读句柄，<c>default</c> 表示无效键）。</summary>
    public readonly struct ParticleParamKey<T> : IEquatable<ParticleParamKey<T>> where T : unmanaged
    {
        /// <summary>全局唯一参数键编号（<c>0</c> 表示无效键）。</summary>
        public readonly ushort Id;

        /// <summary>当前参数键是否有效。</summary>
        public bool IsValid => Id != 0;

        private ParticleParamKey(ushort id) => Id = id;

        /// <summary>按名称幂等注册或获取强类型动态参数键（同名同类型返回同一编号，同名异类型抛出异常）。</summary>
        public static ParticleParamKey<T> Define(string name) => new(ParticleParamKeyRegistry.GetOrAllocate(name, typeof(T)));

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
            => Id == 0 ? "ParamKey(Invalid)" : $"{ParticleParamKeyRegistry.GetDebugName(Id)} (#{Id}, {typeof(T).Name})";
    }
}
