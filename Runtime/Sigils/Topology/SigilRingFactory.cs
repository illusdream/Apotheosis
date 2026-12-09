#nullable enable

using System;
using Apotheosis.Runtime.Sigils.Nodes;

namespace Apotheosis.Runtime.Sigils.Topology
{
    /// <summary>创建法阵环并装配默认节点。</summary>
    public abstract class SigilRingFactory<TRing> : ISigilRingFactory where TRing : SigilRing
    {
        public abstract string RingType { get; }

        /// <summary>创建独立的空环。</summary>
        protected abstract TRing CreateRing();

        /// <summary>装配环的默认节点。</summary>
        protected virtual void Assemble(TRing ring)
        {
        }

        /// <summary>将默认节点放入指定槽位。</summary>
        protected static void Place(TRing ring, int slotIndex, SigilNode node)
        {
            ArgumentNullException.ThrowIfNull(ring);
            ArgumentNullException.ThrowIfNull(node);
            if (ring.IsAttached)
                throw new InvalidOperationException("Cannot assemble an attached ring.");

            ring.SetNodeInternal(slotIndex, node);
        }

        public SigilRing Create()
        {
            TRing ring = CreateRing() ?? throw new InvalidOperationException("The factory returned a null ring.");
            if (ring.IsAttached || ring.RingType != RingType)
                throw new InvalidOperationException($"Expected an unattached ring of type '{RingType}'.");

            try
            {
                Assemble(ring);
                return ring;
            }
            catch
            {
                ring.ClearAllNodes();
                throw;
            }
        }
    }
}
