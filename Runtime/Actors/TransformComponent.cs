#nullable enable

using System.Diagnostics.CodeAnalysis;
using Apotheosis.Runtime.Foundation.Transform;
using Apotheosis.Runtime.Foundation.Transform.Pooling;
using Microsoft.Xna.Framework;
using Terraria.ModLoader.IO;

namespace Apotheosis.Runtime.Actors
{
    /// <summary>绑定归属 <see cref="ActorHandle"/> 的池化变换节点，清理时自动联动销毁 Actor。</summary>
    public sealed class ActorTransformNode : TransformNode
    {
        public ActorHandle Owner { get; internal set; }

        protected override void OnCleanup(TransformCleanupReason reason)
        {
            ActorHandle owner = Owner;
            Owner = ActorHandle.Invalid;

            if (owner.HasValue && reason != TransformCleanupReason.WorldUnload)
                ActorSystem.DestroyActor(owner);
        }

        protected override void OnResetForPool() => Owner = ActorHandle.Invalid;
    }

    /// <summary>为 Actor 挂载 3D 变换与父子层级树的标准组件。</summary>
    public sealed class TransformComponent : Component, IActorSerializable
    {
        private TransformHandle _nodeHandle;
        private Transform3D _initialLocal = Transform3D.Identity;
        private TransformParentCleanupPolicy _initialPolicy = TransformParentCleanupPolicy.CascadeCleanup;

        public TransformHandle NodeHandle => _nodeHandle;
        public ActorTransformNode? Node => TryGetNode(out ActorTransformNode? node) ? node : null;

        public bool TryGetNode([NotNullWhen(true)] out ActorTransformNode? node)
        {
            if (_nodeHandle.TryGetNode(out TransformNode? raw) && raw is ActorTransformNode actorNode) { node = actorNode; return true; }
            node = null;
            return false;
        }

        /// <summary>将当前节点挂载到目标父 Actor 的变换节点下。</summary>
        public bool SetParent(ActorHandle parentActor, bool worldPositionStays = false)
        {
            if (!TryGetNode(out ActorTransformNode? self)
                || !ActorSystem.TryGetComponent(parentActor, out ComponentHandle<TransformComponent> parentHandle)
                || !parentHandle.TryGet(out TransformComponent? parentTransform)
                || !parentTransform.TryGetNode(out ActorTransformNode? parent))
                return false;

            self.SetParent(parent, worldPositionStays);
            return true;
        }

        protected internal override void OnAttach()
        {
            ActorTransformNode node = TransformNodePool<ActorTransformNode>.Rent(_initialLocal, $"Actor#{Owner.Id}");
            node.Owner = Owner;
            node.ParentCleanupPolicy = _initialPolicy;
            _nodeHandle = node.GetHandle();
        }

        protected internal override void OnDetach()
        {
            if (!_nodeHandle.TryGetNode(out TransformNode? raw)) { _nodeHandle = TransformHandle.Invalid; return; }
            _nodeHandle = TransformHandle.Invalid;

            if (raw is ActorTransformNode actorNode)
                actorNode.Owner = ActorHandle.Invalid;

            raw.Cleanup(ActorSystem.IsClearingWorld ? TransformCleanupReason.WorldUnload : TransformCleanupReason.Manual);
        }

        public void SaveData(TagCompound tag)
        {
            Transform3D local = TryGetNode(out ActorTransformNode? node) ? node.LocalTransform : _initialLocal;
            if (local.Position != Vector3.Zero) { tag["px"] = local.Position.X; tag["py"] = local.Position.Y; tag["pz"] = local.Position.Z; }
            if (local.Rotation != Quaternion.Identity) { tag["rx"] = local.Rotation.X; tag["ry"] = local.Rotation.Y; tag["rz"] = local.Rotation.Z; tag["rw"] = local.Rotation.W; }
            if (local.Scale != Vector3.One) { tag["sx"] = local.Scale.X; tag["sy"] = local.Scale.Y; tag["sz"] = local.Scale.Z; }
            TransformParentCleanupPolicy policy = node?.ParentCleanupPolicy ?? _initialPolicy;
            if (policy != TransformParentCleanupPolicy.CascadeCleanup)
                tag["pcp"] = (byte)policy;
        }

        public void LoadData(TagCompound tag)
        {
            Vector3 pos = new(tag.GetFloat("px"), tag.GetFloat("py"), tag.GetFloat("pz"));
            Quaternion rot = tag.ContainsKey("rw") ? Transform3D.NormalizeOrIdentity(new Quaternion(tag.GetFloat("rx"), tag.GetFloat("ry"), tag.GetFloat("rz"), tag.GetFloat("rw"))) : Quaternion.Identity;
            Vector3 scale = tag.ContainsKey("sx") ? new Vector3(tag.GetFloat("sx"), tag.GetFloat("sy"), tag.GetFloat("sz")) : Vector3.One;
            _initialLocal = new Transform3D(pos, rot, scale);
            _initialPolicy = tag.ContainsKey("pcp") ? (TransformParentCleanupPolicy)tag.GetByte("pcp") : TransformParentCleanupPolicy.CascadeCleanup;
            if (TryGetNode(out ActorTransformNode? node)) { node.LocalTransform = _initialLocal; node.ParentCleanupPolicy = _initialPolicy; }
        }
    }
}
