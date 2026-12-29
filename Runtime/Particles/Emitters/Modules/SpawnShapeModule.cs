#nullable enable

using System;
using Apotheosis.Runtime.Particles.Components;
using Apotheosis.Runtime.Particles.Fragments;
using Apotheosis.Runtime.Particles.Params;
using Apotheosis.Runtime.Utils;
using Friflo.Engine.ECS;
using Microsoft.Xna.Framework;

namespace Apotheosis.Runtime.Particles.Emitters.Modules
{
    /// <summary>形状位置与初速度初始化模块（提供并初始化 <see cref="ParticleSpatial"/>）。</summary>
    [ProvidesComponents(typeof(ParticleSpatial))]
    public sealed class SpawnShapeModule : IParticleSpawnModule
    {
        private static readonly ComponentTypes Provided = ComponentTypes.Get<ParticleSpatial>();

        /// <summary>采样几何形状与基础方向分布。</summary>
        public EmitterShape Shape { get; }

        /// <summary>沿采样方向的初始速率范围（像素/秒）。</summary>
        public ParamValue<FloatRange> Speed { get; }

        /// <summary>叠加在每个粒子初速度上的恒定速度偏移（像素/秒）。</summary>
        public ParamValue<Vector3> ConstantVelocityOffset { get; }

        /// <summary>附加的景深 Z 坐标随机偏移范围。</summary>
        public ParamValue<FloatRange> DepthZ { get; }

        /// <summary>世界空间发射时是否按宿主原点的归一化旋转轴向同步旋转初始速度方向。</summary>
        public bool InheritOriginRotation { get; }

        /// <summary>点/盒/线段形状在 2D 模板下是否仍按 3D 球面方向采样（3D 姿态模板自动启用）。</summary>
        public bool Prefer3DDirection { get; }

        public ParticleSpawnPhase Phase => ParticleSpawnPhase.Core;
        public ComponentTypes ProvidedComponents => Provided;

        public SpawnShapeModule(EmitterShape shape, ParamValue<FloatRange> speed = default, ParamValue<Vector3> constantVelocityOffset = default,
            ParamValue<FloatRange> depthZ = default, bool inheritOriginRotation = false, bool prefer3DDirection = false)
        {
            Shape = shape;
            Speed = speed;
            ConstantVelocityOffset = constantVelocityOffset;
            DepthZ = depthZ;
            InheritOriginRotation = inheritOriginRotation;
            Prefer3DDirection = prefer3DDirection;
        }

        public void Initialize(in ParticleSpawnBatch batch, in ParticleEmitContext ctx, ref ParticleRandom rng)
        {
            Span<ParticleSpatial> spatials = batch.GetSpan<ParticleSpatial>();
            bool transformToWorld = !ctx.IsLocalSpace;
            Matrix originWorld = ctx.Origin.WorldMatrix;
            bool rotateVelocity = transformToWorld && InheritOriginRotation;

            Vector3 basisX = Vector3.UnitX;
            Vector3 basisY = Vector3.UnitY;
            Vector3 basisZ = Vector3.UnitZ;
            if (rotateVelocity)
                MathUtils.ExtractNormalizedAxes(in originWorld, out basisX, out basisY, out basisZ);

            bool prefer3DDir = Prefer3DDirection || batch.Has<ParticlePose3D>();
            EmitterShape shape = Shape;
            FloatRange speed = Speed.Resolve(in ctx.Params);
            FloatRange depthZ = DepthZ.Resolve(in ctx.Params);
            Vector3 velOffset = ConstantVelocityOffset.Resolve(in ctx.Params);
            bool hasDepthZ = depthZ.Min != 0f || depthZ.Max != 0f;

            for (int i = 0; i < spatials.Length; i++)
            {
                shape.Sample(ref rng, prefer3DDir, out Vector3 localPos, out Vector3 localDir);
                if (hasDepthZ)
                    localPos.Z += depthZ.Sample(ref rng);

                Vector3 vel = localDir * speed.Sample(ref rng) + velOffset;
                if (transformToWorld)
                {
                    localPos = Vector3.Transform(localPos, originWorld);
                    if (rotateVelocity)
                        vel = basisX * vel.X + basisY * vel.Y + basisZ * vel.Z;
                }

                spatials[i] = new ParticleSpatial(localPos, vel);
            }
        }
    }
}
