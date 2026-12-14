#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Apotheosis.Runtime.Projectiles.Modifiers
{
    /// <summary>弹幕修饰通道的静态注册表与 O(1) 泛型缓存，维持 DataType 与 Kind 的一对一映射。</summary>
    public static class ProjectileModifierRegistry
    {
        private static class KindCache<TData> where TData : struct
        {
            internal static int KindId = -1;
        }

        private static readonly List<ProjectileModifierKind> _byId = new();
        private static readonly Dictionary<Type, int> _byDataType = new();
        private static ProjectileModifierKind[] _orderedKinds = Array.Empty<ProjectileModifierKind>();

        /// <summary>当前已注册的修饰通道总数。</summary>
        public static int Count => _byId.Count;
        /// <summary>按 <c>(Order, KindId)</c> 稳定升序排列的只读通道视图（零分配）。</summary>
        public static ReadOnlySpan<ProjectileModifierKind> OrderedKinds => _orderedKinds;

        /// <summary>按 <see cref="ProjectileModifierKind.DataType"/> 唯一注册修饰通道并分配连续 <see cref="ProjectileModifierKind.KindId"/>。</summary>
        public static int Register(ProjectileModifierKind kind)
        {
            ArgumentNullException.ThrowIfNull(kind);
            Type dataType = kind.DataType;
            if (_byDataType.TryGetValue(dataType, out int existingId))
            {
                ProjectileModifierKind existing = _byId[existingId];
                // 同运行时类型幂等返回原 KindId，不污染未入表的重复实例。
                if (existing.GetType() == kind.GetType())
                    return existingId;
                throw new InvalidOperationException($"DataType '{dataType.FullName}' is already registered by '{existing.GetType().FullName}'.");
            }

            int kindId = _byId.Count;
            kind.KindId = kindId;
            _byId.Add(kind);
            _byDataType[dataType] = kindId;
            RebuildOrderedKinds();
            return kindId;
        }

        /// <summary>O(1) 无字典热路径查询指定数据类型对应的 <see cref="ProjectileModifierKind.KindId"/>。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryGetKindId<TData>(out int kindId) where TData : struct
        {
            int id = KindCache<TData>.KindId;
            if (id >= 0)
            {
                kindId = id;
                return true;
            }
            return TryGetKindIdSlow<TData>(out kindId);
        }

        /// <summary>按 <paramref name="kindId"/> 获取已注册的修饰通道实例。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryGetKind(int kindId, [NotNullWhen(true)] out ProjectileModifierKind? kind)
        {
            bool hit = (uint)kindId < (uint)_byId.Count;
            kind = hit ? _byId[kindId] : null;
            return hit;
        }

        /// <summary>清空全部注册记录并重置所有已注册类型的泛型缓存。</summary>
        public static void Clear()
        {
            for (int i = 0; i < _byId.Count; i++)
            {
                ProjectileModifierKind kind = _byId[i];
                kind.ResetCache();
                kind.KindId = -1;
            }
            _byId.Clear();
            _byDataType.Clear();
            _orderedKinds = Array.Empty<ProjectileModifierKind>();
        }

        internal static void ResetCache<TData>() where TData : struct => KindCache<TData>.KindId = -1;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool TryGetKindIdSlow<TData>(out int kindId) where TData : struct
        {
            // 仅在查表命中时回填静态缓存，不缓存未注册负结果，避免注册前误查污染缓存。
            if (_byDataType.TryGetValue(typeof(TData), out int id) && id >= 0)
            {
                KindCache<TData>.KindId = id;
                kindId = id;
                return true;
            }
            kindId = -1;
            return false;
        }

        private static void RebuildOrderedKinds()
        {
            var ordered = new ProjectileModifierKind[_byId.Count];
            _byId.CopyTo(ordered);
            Array.Sort(ordered, static (a, b) => a.Order != b.Order ? a.Order.CompareTo(b.Order) : a.KindId.CompareTo(b.KindId));
            _orderedKinds = ordered;
        }
    }
}
