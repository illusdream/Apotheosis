#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace Apotheosis.Runtime.Sigils.Topology
{
    /// <summary>按环类型标识管理工厂。</summary>
    public sealed class SigilRingRegistry
    {
        private readonly Dictionary<string, ISigilRingFactory> _factories = new(StringComparer.Ordinal);

        /// <summary>登记环工厂，同一标识只能登记一次。</summary>
        public void Register(ISigilRingFactory factory)
        {
            ArgumentNullException.ThrowIfNull(factory);
            string ringType = factory.RingType;
            ArgumentException.ThrowIfNullOrWhiteSpace(ringType, nameof(factory));
            if (!_factories.TryAdd(ringType, factory))
                throw new InvalidOperationException($"A factory is already registered for ring type '{ringType}'.");
        }

        /// <summary>查找指定类型的环工厂。</summary>
        public bool TryGet(string? ringType, [NotNullWhen(true)] out ISigilRingFactory? factory)
        {
            if (string.IsNullOrWhiteSpace(ringType))
            {
                factory = null;
                return false;
            }

            return _factories.TryGetValue(ringType, out factory);
        }

        /// <summary>通过已登记的工厂创建环。</summary>
        public SigilRing Create(string ringType)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(ringType);
            if (!_factories.TryGetValue(ringType, out ISigilRingFactory? factory))
                throw new KeyNotFoundException($"No factory is registered for ring type '{ringType}'.");

            return factory.Create();
        }

        /// <summary>清空已登记的环工厂。</summary>
        public void Clear() => _factories.Clear();
    }
}
