#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Sigils.Nodes;

namespace Apotheosis.Runtime.Sigils.Serialization
{
    /// <summary>基于反射缓存构造 <see cref="SigilNode"/> 具体子类的激活器。</summary>
    public sealed class SigilNodeActivator
    {
        private readonly Dictionary<string, ConstructorInfo> _constructors = new(StringComparer.Ordinal);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static string GetTypeKey(Type type) => type.FullName ?? type.Name;

        /// <summary>已登记的节点类型数量。</summary>
        public int Count => _constructors.Count;

        /// <summary>扫描程序集中的所有具体 <see cref="SigilNode"/> 子类并登记。</summary>
        public void RegisterAssembly(Assembly assembly)
        {
            ArgumentNullException.ThrowIfNull(assembly);

            Type?[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                types = ex.Types;
            }

            for (int i = 0; i < types.Length; i++)
            {
                Type? type = types[i];
                if (type != null)
                    Register(type);
            }
        }

        /// <summary>登记单个具体 <see cref="SigilNode"/> 子类的无参构造函数。</summary>
        public bool Register(Type type)
        {
            if (type == null || !typeof(SigilNode).IsAssignableFrom(type) || type.IsAbstract || type.ContainsGenericParameters)
                return false;

            ConstructorInfo? ctor = type.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, binder: null, Type.EmptyTypes, modifiers: null);
            if (ctor == null)
                return false;

            string typeKey = GetTypeKey(type);
            if (string.IsNullOrWhiteSpace(typeKey))
                return false;

            if (_constructors.TryGetValue(typeKey, out ConstructorInfo? existing))
            {
                if (existing.DeclaringType == type)
                    return true;

                throw new InvalidOperationException($"节点类型标识 '{typeKey}' 冲突：已由 {existing.DeclaringType?.FullName} 注册，无法再注册 {type.FullName}。");
            }

            _constructors.Add(typeKey, ctor);
            return true;
        }

        /// <summary>按节点类型标识实例化新的节点。</summary>
        public bool TryCreate(string? nodeType, [NotNullWhen(true)] out SigilNode? node)
        {
            if (string.IsNullOrWhiteSpace(nodeType) || !_constructors.TryGetValue(nodeType, out ConstructorInfo? ctor))
            {
                node = null;
                return false;
            }

            node = (SigilNode)ctor.Invoke(null);
            return true;
        }

        /// <summary>清空已缓存的构造函数映射。</summary>
        public void Clear() => _constructors.Clear();
    }
}
