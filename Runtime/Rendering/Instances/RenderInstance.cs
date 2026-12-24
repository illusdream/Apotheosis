#nullable enable

using Apotheosis.Runtime.Foundation.Binding;
using Apotheosis.Runtime.Rendering.Commands;
using Apotheosis.Runtime.Rendering.Targets;

namespace Apotheosis.Runtime.Rendering.Instances
{
    /// <summary>持久化渲染实例基类，提供统一代际句柄、层级配置与每帧提交钩子。</summary>
    public abstract partial class RenderInstance
    {
        protected RenderInstance() { }

        /// <summary>当前实例对应的代际句柄。</summary>
        public RenderInstanceHandle Handle { get; internal set; }

        /// <summary>提交目标渲染缓冲区句柄。</summary>
        public RenderTargetHandle Target { get; set; }

        /// <summary>子层级排序键。</summary>
        public byte SubLayer { get; set; }

        /// <summary>同子层内排序键。</summary>
        public short SortOrder { get; set; }

        /// <summary>是否参与每帧自动提交。</summary>
        [Bindable]
        public bool Visible { get; set; } = true;

        /// <summary>在帧前提交阶段将自身绘制数据写入命令队列或合批器。</summary>
        protected internal abstract void OnSubmit(RenderCommandModule commands);

        /// <summary>当实例从 <see cref="RenderInstanceModule"/> 释放、清空或卸载时触发。</summary>
        protected internal virtual void OnReleased() { }
    }
}
