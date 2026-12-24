#nullable enable

using Apotheosis.Runtime.Rendering.Targets;

namespace Apotheosis.Runtime.Rendering.Commands
{
    /// <summary>渲染合批器接口，由命令模块按渲染时机自动驱动提交与帧末清理。</summary>
    public interface IRenderBatcher
    {
        /// <summary>将该时机下聚拢好的批次通过 <paramref name="commands"/>.Submit 提交到命令队列。</summary>
        void Submit(RenderTiming timing, RenderCommandModule commands);

        /// <summary>帧末或清理时清空本帧状态并回收内部网格缓冲。</summary>
        void Clear();
    }
}
