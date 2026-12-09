#nullable enable

namespace Apotheosis.Runtime.Sigils.Topology
{
    /// <summary>构造指定类型的法阵环。</summary>
    public interface ISigilRingFactory
    {
        /// <summary>工厂创建的环类型标识。</summary>
        string RingType { get; }

        /// <summary>创建独立的环实例。</summary>
        SigilRing Create();
    }
}
