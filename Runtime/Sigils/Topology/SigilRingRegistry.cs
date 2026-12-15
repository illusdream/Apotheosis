#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace Apotheosis.Runtime.Sigils.Topology
{
    /// <summary>按完整类型名登记和创建法阵环定义。</summary>
    public sealed class SigilRingRegistry
    {
        private readonly Dictionary<string, ConstructorInfo> _constructors = new(StringComparer.Ordinal);

        /// <summary>登记环定义类型。</summary>
        public void Register<TRing>() where TRing : SigilRingDefinition, new() => Register(typeof(TRing));

        /// <summary>登记环定义的公有无参构造函数。</summary>
        public void Register(Type ringType)
        {
            ArgumentNullException.ThrowIfNull(ringType);
            if (!typeof(SigilRingDefinition).IsAssignableFrom(ringType) || ringType.IsAbstract || ringType.ContainsGenericParameters ||
                ringType.GetConstructor(Type.EmptyTypes) is not ConstructorInfo ctor)
                throw new ArgumentException("环定义必须是具有公有无参构造函数的具体类型。", nameof(ringType));

            string typeName = ringType.FullName ?? ringType.Name;
            if (_constructors.TryGetValue(typeName, out ConstructorInfo? existing))
            {
                if (existing.DeclaringType == ringType)
                    return;

                throw new InvalidOperationException($"环定义类型名 '{typeName}' 冲突：已由 {existing.DeclaringType?.Assembly.FullName} 注册，无法再从 {ringType.Assembly.FullName} 注册。");
            }

            _constructors.Add(typeName, ctor);
        }

        /// <summary>创建已装配默认节点的环定义。</summary>
        public bool TryCreate(string typeName, [NotNullWhen(true)] out SigilRingDefinition? ring)
        {
            if (!TryCreateEmpty(typeName, out ring))
                return false;

            ring.PopulateDefaultNodes();
            return true;
        }

        /// <summary>创建未装配节点的环定义。</summary>
        public bool TryCreateEmpty(string typeName, [NotNullWhen(true)] out SigilRingDefinition? ring)
        {
            if (string.IsNullOrWhiteSpace(typeName) || !_constructors.TryGetValue(typeName, out ConstructorInfo? ctor))
            {
                ring = null;
                return false;
            }

            ring = (SigilRingDefinition)ctor.Invoke(null);
            return true;
        }

        /// <summary>清空已登记的环定义类型。</summary>
        public void Clear() => _constructors.Clear();
    }
}
