#nullable enable

using System;
using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Foundation.Transform;
using Microsoft.Xna.Framework;

namespace Apotheosis.Runtime.Particles.Core
{
    /// <summary>粒子子系统原点绑定类型。</summary>
    public enum ParticleOriginKind : byte
    {
        /// <summary>使用绑定时指定的固定变换。</summary>
        Static = 0,
        /// <summary>从绑定的变换节点采集世界变换。</summary>
        TransformNode = 1,
        /// <summary>通过自定义回调采集原点快照。</summary>
        Custom = 2,
    }

    /// <summary>主线程采集的只读原点世界变换快照，用于向粒子工作线程安全传递坐标。</summary>
    public readonly struct ParticleOriginSnapshot
    {
        public static readonly ParticleOriginSnapshot Identity = new(Matrix.Identity, Matrix.Identity, Vector3.Zero, isAlive: true);

        public readonly Matrix WorldMatrix;
        public readonly Matrix InverseWorldMatrix;
        public readonly Vector3 Position;
        public readonly bool IsAlive;

        public ParticleOriginSnapshot(in Matrix worldMatrix, in Matrix inverseWorldMatrix, Vector3 position, bool isAlive)
        {
            WorldMatrix = worldMatrix;
            InverseWorldMatrix = inverseWorldMatrix;
            Position = position;
            IsAlive = isAlive;
        }

        /// <summary>从 <see cref="Transform3D"/> 构建存活原点快照。</summary>
        public static ParticleOriginSnapshot FromTransform(in Transform3D transform, bool isAlive = true)
        {
            Matrix world = transform.ToMatrix();
            Matrix inverse = InvertSafe(in world);
            return new ParticleOriginSnapshot(in world, in inverse, transform.Position, isAlive);
        }

        /// <summary>从纯平移世界坐标快速构建原点快照（免去矩阵求逆开销）。</summary>
        public static ParticleOriginSnapshot FromPosition(Vector3 position, bool isAlive = true)
        {
            Matrix world = Matrix.CreateTranslation(position);
            Matrix inverse = Matrix.CreateTranslation(-position);
            return new ParticleOriginSnapshot(in world, in inverse, position, isAlive);
        }

        /// <summary>保留上一帧有效变换矩阵，仅将存活标记置为失活（用于目标销毁时的脱钩烘焙）。</summary>
        public ParticleOriginSnapshot AsDead() => new(in WorldMatrix, in InverseWorldMatrix, Position, isAlive: false);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static Matrix InvertSafe(in Matrix matrix)
        {
            float det = matrix.Determinant();
            return float.IsFinite(det) && MathF.Abs(det) > 1e-12f ? Matrix.Invert(matrix) : Matrix.Identity;
        }
    }

    /// <summary>粒子子系统的原点绑定描述（支持静态变换、<see cref="TransformHandle"/> 或自定义采样委托）。</summary>
    public readonly struct ParticleOriginBinding
    {
        public readonly ParticleOriginKind Kind;
        public readonly bool HasLocalOffset;
        public readonly Transform3D StaticTransform;
        public readonly TransformHandle TransformHandle;
        public readonly Func<ParticleOriginSnapshot, ParticleOriginSnapshot>? CustomSampler;

        /// <summary>绑定到 <see cref="TransformHandle"/> 时的局部偏移变换（未配置或非节点绑定时返回单位变换）。</summary>
        public Transform3D LocalOffset => Kind == ParticleOriginKind.TransformNode && HasLocalOffset ? StaticTransform : Transform3D.Identity;

        public ParticleOriginBinding()
        {
            Kind = ParticleOriginKind.Static;
            HasLocalOffset = false;
            StaticTransform = Transform3D.Identity;
            TransformHandle = TransformHandle.Invalid;
            CustomSampler = null;
        }

        private ParticleOriginBinding(ParticleOriginKind kind, bool hasLocalOffset, in Transform3D staticTransform, TransformHandle transformHandle,
            Func<ParticleOriginSnapshot, ParticleOriginSnapshot>? customSampler)
        {
            Kind = kind;
            HasLocalOffset = hasLocalOffset;
            StaticTransform = staticTransform;
            TransformHandle = transformHandle;
            CustomSampler = customSampler;
        }

        /// <summary>世界原点静态绑定。</summary>
        public static ParticleOriginBinding Identity => FromStatic(Transform3D.Identity);

        /// <summary>绑定到固定 3D 变换。</summary>
        public static ParticleOriginBinding FromStatic(in Transform3D transform)
            => new(ParticleOriginKind.Static, false, in transform, TransformHandle.Invalid, null);

        /// <summary>绑定到固定 3D 坐标。</summary>
        public static ParticleOriginBinding FromPosition(Vector3 position)
            => FromStatic(new Transform3D(position));

        /// <summary>绑定到固定 2D 世界坐标（可选景深）。</summary>
        public static ParticleOriginBinding FromPosition2D(Vector2 position, float depthZ = 0f)
            => FromStatic(new Transform3D(new Vector3(position, depthZ)));

        /// <summary>绑定到既有的 <see cref="TransformHandle"/> 节点。</summary>
        public static ParticleOriginBinding FromTransform(TransformHandle handle)
            => new(ParticleOriginKind.TransformNode, false, Transform3D.Identity, handle, null);

        /// <summary>绑定到既有的 <see cref="TransformHandle"/> 节点并叠加局部空间偏移变换。</summary>
        public static ParticleOriginBinding FromTransform(TransformHandle handle, in Transform3D localOffset)
        {
            if (IsDefaultZero(in localOffset) || localOffset.Equals(Transform3D.Identity))
                return new(ParticleOriginKind.TransformNode, false, Transform3D.Identity, handle, null);

            // 复用 StaticTransform 槽位保存节点局部偏移，保持结构体零膨胀
            return new(ParticleOriginKind.TransformNode, true, in localOffset, handle, null);
        }

        /// <summary>绑定到接收上一帧快照的自定义主线程采样委托。</summary>
        public static ParticleOriginBinding FromCustom(Func<ParticleOriginSnapshot, ParticleOriginSnapshot> sampler)
        {
            ArgumentNullException.ThrowIfNull(sampler);
            return new(ParticleOriginKind.Custom, false, Transform3D.Identity, TransformHandle.Invalid, sampler);
        }

        /// <summary>绑定到无参自定义主线程采样委托。</summary>
        public static ParticleOriginBinding FromCustom(Func<ParticleOriginSnapshot> sampler)
        {
            ArgumentNullException.ThrowIfNull(sampler);
            return new(ParticleOriginKind.Custom, false, Transform3D.Identity, TransformHandle.Invalid, _ => sampler());
        }

        /// <summary>在主线程安全采样当前帧的原点世界矩阵快照；绑定目标失活或回调异常时保留上一帧有效矩阵。</summary>
        public ParticleOriginSnapshot SampleOnMainThread(in ParticleOriginSnapshot previous)
        {
            switch (Kind)
            {
                case ParticleOriginKind.Static:
                    // 防御绕过无参构造的 default(ParticleOriginBinding)（全部字段为零时回退单位变换）
                    if (IsDefaultZero(in StaticTransform))
                        return ParticleOriginSnapshot.Identity;
                    return ParticleOriginSnapshot.FromTransform(in StaticTransform, isAlive: true);

                case ParticleOriginKind.TransformNode:
                    if (TransformHandle.TryGetNode(out TransformNode? node))
                    {
                        if (!HasLocalOffset)
                        {
                            Matrix world = node.WorldMatrix;
                            Matrix inv = node.WorldInverseMatrix;
                            return new ParticleOriginSnapshot(in world, in inv, world.Translation, isAlive: true);
                        }

                        // FNA 行向量体系下局部偏移左乘节点世界矩阵：localMat * node.WorldMatrix
                        Matrix offsetWorld = StaticTransform.ToMatrix() * node.WorldMatrix;
                        Matrix offsetInv = ParticleOriginSnapshot.InvertSafe(in offsetWorld);
                        return new ParticleOriginSnapshot(in offsetWorld, in offsetInv, offsetWorld.Translation, isAlive: true);
                    }

                    return previous.AsDead();

                case ParticleOriginKind.Custom:
                    if (CustomSampler is null)
                        return previous.AsDead();

                    try
                    {
                        return CustomSampler(previous);
                    }
                    catch
                    {
                        return previous.AsDead();
                    }

                default:
                    return previous.AsDead();
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool IsDefaultZero(in Transform3D t)
            => t.Scale == Vector3.Zero && t.Rotation == default && t.Position == Vector3.Zero;
    }
}
