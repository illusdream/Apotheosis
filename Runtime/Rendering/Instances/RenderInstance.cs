#nullable enable

using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Rendering.Geometry;
using Apotheosis.Runtime.Rendering.Materials;
using Apotheosis.Runtime.Rendering.Targets;

namespace Apotheosis.Runtime.Rendering.Instances
{
    /// <summary>持久化渲染实例，绑定目标、材质与网格并在每帧自动提交渲染命令。</summary>
    /// <remarks>实例为对象池借用对象，跨帧应持有 <see cref="RenderInstanceHandle"/> 并通过 <c>RenderManager.Instances.Release(handle)</c> 释放。</remarks>
    public sealed class RenderInstance
    {
        internal RenderInstance() { }

        /// <summary>当前实例对应的代际句柄。</summary>
        public RenderInstanceHandle Handle { get; internal set; }

        /// <summary>提交目标渲染缓冲区句柄。</summary>
        public RenderTargetHandle Target { get; set; }

        /// <summary>子层级排序键。</summary>
        public byte SubLayer { get; set; }

        /// <summary>同子层内排序键。</summary>
        public short SortOrder { get; set; }

        /// <summary>是否参与每帧自动提交。</summary>
        public bool Visible { get; set; } = true;

        /// <summary>当前绑定的材质句柄。</summary>
        public MaterialHandle Material { get; private set; }

        /// <summary>当前绑定的网格句柄。</summary>
        public MeshHandle Mesh { get; private set; }

        /// <summary>当前实例是否独占并负责释放所绑定的材质。</summary>
        public bool OwnsMaterial { get; private set; }

        /// <summary>当前实例是否持有内部自动借出的静态网格代理并负责归还对象池。</summary>
        public bool OwnsStaticInstance { get; private set; }

        /// <summary>替换绑定材质；若此前独占旧材质且句柄变化，则自动延迟释放旧材质。</summary>
        public RenderInstance SetMaterial(MaterialHandle material)
        {
            if (!Handle.IsValid || material == Material)
                return this;

            MaterialHandle oldMaterial = Material;
            bool oldOwnsMaterial = OwnsMaterial;
            Material = material;
            OwnsMaterial = false;

            if (oldOwnsMaterial && oldMaterial.IsValid)
                RenderManager.Materials.Release(oldMaterial);

            return this;
        }

        /// <summary>替换绑定网格；若此前持有内部借出的静态网格代理且句柄变化，则自动归还对象池。</summary>
        public RenderInstance SetMesh(MeshHandle mesh)
        {
            if (!Handle.IsValid || mesh == Mesh)
                return this;

            MeshHandle oldMesh = Mesh;
            bool oldOwnsStatic = OwnsStaticInstance;
            Mesh = mesh;
            OwnsStaticInstance = false;

            if (oldOwnsStatic && oldMesh.IsValid)
                RenderManager.Meshes.ReleaseStaticInstance(oldMesh);

            return this;
        }

        /// <summary>尝试解析当前绑定的受管材质实例。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGetManagedMaterial([NotNullWhen(true)] out ManagedMaterial? material)
        {
            if (!Handle.IsValid || !Material.IsValid)
            {
                material = null;
                return false;
            }

            return RenderManager.Materials.TryGet(Material, out material);
        }

        /// <summary>按写时复制（CoW）语义确保当前实例独占材质，并返回可安全修改的材质对象。</summary>
        public bool TryEnsureUniqueMaterial([NotNullWhen(true)] out ManagedMaterial? material)
        {
            if (!Handle.IsValid || !Material.IsValid)
            {
                material = null;
                return false;
            }

            if (OwnsMaterial)
                return RenderManager.Materials.TryGet(Material, out material);

            // 共享材质首次写入时克隆持久化副本，失败则保持原绑定状态不变
            MaterialHandle cloned = RenderManager.Materials.Clone(Material);
            if (!cloned.IsValid)
            {
                material = null;
                return false;
            }

            Material = cloned;
            OwnsMaterial = true;
            return RenderManager.Materials.TryGet(cloned, out material);
        }

        internal void Initialize(RenderInstanceHandle handle, RenderTargetHandle target, MaterialHandle material, MeshHandle mesh,
            byte subLayer, short sortOrder, bool ownsStaticInstance)
        {
            Handle = handle;
            Target = target;
            SubLayer = subLayer;
            SortOrder = sortOrder;
            Visible = true;
            Material = material;
            Mesh = mesh;
            OwnsMaterial = false;
            OwnsStaticInstance = ownsStaticInstance;
        }

        internal void DetachOwnedResourcesAndResetForPool(out MaterialHandle ownedMaterial, out MeshHandle ownedStaticInstanceMesh)
        {
            ownedMaterial = OwnsMaterial && Material.IsValid ? Material : MaterialHandle.Invalid;
            ownedStaticInstanceMesh = OwnsStaticInstance && Mesh.IsValid ? Mesh : MeshHandle.Invalid;

            // 先复位实例全部字段，再由调用方在锁外释放独占句柄，避免跨模块嵌套锁与池化对象残留状态
            ResetForPool();
        }

        internal void ResetForPool()
        {
            Handle = RenderInstanceHandle.Invalid;
            Target = default;
            SubLayer = 0;
            SortOrder = 0;
            Visible = true;
            Material = MaterialHandle.Invalid;
            Mesh = MeshHandle.Invalid;
            OwnsMaterial = false;
            OwnsStaticInstance = false;
        }
    }
}
