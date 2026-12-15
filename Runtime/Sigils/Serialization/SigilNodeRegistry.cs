#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Sigils.Nodes;

namespace Apotheosis.Runtime.Sigils.Serialization
{
    /// <summary>按完整类型名登记和创建法阵节点定义。</summary>
    public sealed class SigilNodeRegistry
    {
        private readonly Dictionary<string, ConstructorInfo> _constructors = new(StringComparer.Ordinal);

        /// <summary>已登记的节点定义类型数量。</summary>
        public int Count => _constructors.Count;

        /// <summary>获取节点定义的类型标识。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static string GetTypeName(Type type) => type.FullName ?? type.Name;

        /// <summary>登记程序集中的具体节点定义类型。</summary>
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

        /// <summary>登记节点定义的无参构造函数。</summary>
        public bool Register(Type type)
        {
            if (type == null || !typeof(SigilNodeDefinition).IsAssignableFrom(type) || type.IsAbstract || type.ContainsGenericParameters)
                return false;

            ConstructorInfo? ctor = type.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, binder: null, Type.EmptyTypes, modifiers: null);
            if (ctor == null)
                return false;

            string typeName = GetTypeName(type);
            if (string.IsNullOrWhiteSpace(typeName))
                return false;

            if (_constructors.TryGetValue(typeName, out ConstructorInfo? existing))
            {
                if (existing.DeclaringType == type)
                    return true;

                throw new InvalidOperationException($"节点定义类型名 '{typeName}' 冲突：已由 {existing.DeclaringType?.Assembly.FullName} 注册，无法再从 {type.Assembly.FullName} 注册。");
            }

            _constructors.Add(typeName, ctor);
            return true;
        }

        /// <summary>按类型名创建节点定义。</summary>
        public bool TryCreate(string? typeName, [NotNullWhen(true)] out SigilNodeDefinition? definition)
        {
            if (string.IsNullOrWhiteSpace(typeName) || !_constructors.TryGetValue(typeName, out ConstructorInfo? ctor))
            {
                definition = null;
                return false;
            }

            definition = (SigilNodeDefinition)ctor.Invoke(null);
            return true;
        }

        /// <summary>清空已登记的节点定义类型。</summary>
        public void Clear() => _constructors.Clear();
    }
}
