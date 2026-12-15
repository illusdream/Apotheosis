#nullable enable

namespace Apotheosis.Runtime.Sigils.Nodes
{
    /// <summary>描述节点在法阵中的职责。</summary>
    public enum NodeSemantic
    {
        /// <summary>触发节点。</summary>
        Trigger,
        /// <summary>流转节点。</summary>
        Flow,
        /// <summary>功能节点。</summary>
        Function,
        /// <summary>目标节点。</summary>
        Target
    }
}
