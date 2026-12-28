#nullable enable

using Apotheosis.Runtime.Rendering.Targets;

namespace Apotheosis.Runtime.Rendering.Commands
{
    /// <summary>渲染合批器接口，由命令模块按目标句柄自动驱动判空、提交与帧末清理。</summary>
    public interface IRenderBatcher
    {
        /// <summary>O(1) 查询指定渲染目标当前是否仍有待提交的合批数据。</summary>
        bool HasPending(RenderTargetHandle target);

        /// <summary>将该目标下聚拢好的批次通过 <paramref name="commands"/>.Submit 提交到命令队列。</summary>
        void Submit(RenderTargetHandle target, RenderCommandModule commands);

        /// <summary>帧末或清理时清空本帧状态并回收内部网格缓冲。</summary>
        void Clear();
    }
}
