#nullable enable

namespace Apotheosis.Runtime.Sigils.Topology
{
    /// <summary>限定节点的输入与输出连接数，负数表示不限。</summary>
    public readonly record struct PortRule(int MaxInputs, int MaxOutputs)
    {
        /// <summary>允许任意数量的输入与输出。</summary>
        public static PortRule Unlimited => new(-1, -1);

        /// <summary>各允许一条输入和输出连接。</summary>
        public static PortRule Single => new(1, 1);

        /// <summary>判断节点能否再接入一条连接。</summary>
        public bool CanAddInput(int current) => MaxInputs < 0 || current < MaxInputs;

        /// <summary>判断节点能否再引出一条连接。</summary>
        public bool CanAddOutput(int current) => MaxOutputs < 0 || current < MaxOutputs;
    }
}
