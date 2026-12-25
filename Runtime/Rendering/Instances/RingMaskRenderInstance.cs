#nullable enable

using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Foundation.Binding;
using Apotheosis.Runtime.Foundation.Transform;
using Microsoft.Xna.Framework;

namespace Apotheosis.Runtime.Rendering.Instances
{
    /// <summary>法阵擦除遮罩渲染实例抽象基类，提供共享变换节点解析与通用遮罩参数。</summary>
    public abstract partial class RingMaskRenderInstance : RenderInstance
    {
        protected RingMaskRenderInstance()
        {
            Target = RenderManager.Sigil.Mask;
        }

        /// <summary>可选绑定的 3D 变换节点句柄。</summary>
        public TransformHandle TransformNodeHandle { get; set; } = TransformHandle.Invalid;

        /// <summary>局部空间变换偏移。</summary>
        public Transform3D LocalTransform { get; set; } = Transform3D.Identity;

        /// <summary>擦除不透明度（<c>[0, 1]</c>）。</summary>
        [Bindable]
        public float Opacity { get; set; } = 1f;

        /// <summary>按 XNA 行向量顺序合成几何世界变换矩阵；绑定父节点失效时返回 <c>false</c> 隐藏实例。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        protected bool TryBuildWorldMatrix(in Matrix localGeometryMatrix, out Matrix worldMatrix)
        {
            // 绑定了宿主变换节点但已失效时直接隐藏，严禁回退到世界原点
            TransformNode? node = null;
            if (TransformNodeHandle != TransformHandle.Invalid && !TransformNodeHandle.TryGetNode(out node))
            {
                worldMatrix = default;
                return false;
            }

            worldMatrix = LocalTransform == Transform3D.Identity
                ? localGeometryMatrix
                : localGeometryMatrix * LocalTransform.ToMatrix();

            if (node is not null)
                worldMatrix *= node.WorldMatrix;

            return true;
        }

        /// <summary>将通用渲染目标、排序、变换与不透明度重置为默认值。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        protected void ResetMaskDefaults()
        {
            Target = RenderManager.Sigil.Mask;
            SubLayer = 0;
            SortOrder = 0;
            Visible = true;
            TransformNodeHandle = TransformHandle.Invalid;
            LocalTransform = Transform3D.Identity;
            Opacity = 1f;
        }
    }
}
