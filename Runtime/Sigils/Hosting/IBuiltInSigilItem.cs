#nullable enable

using Apotheosis.Runtime.Sigils.Topology;

namespace Apotheosis.Runtime.Sigils.Hosting
{
    /// <summary>定义物品出厂时自带的法阵。</summary>
    public interface IBuiltInSigilItem
    {
        /// <summary>配置物品的内置法阵。</summary>
        void ConfigureBuiltInSigil(Sigil sigil);
    }
}
