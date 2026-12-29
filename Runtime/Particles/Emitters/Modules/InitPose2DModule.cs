#nullable enable

using System;
using Apotheosis.Runtime.Particles.Components;
using Apotheosis.Runtime.Particles.Fragments;
using Apotheosis.Runtime.Particles.Params;
using Friflo.Engine.ECS;
using Microsoft.Xna.Framework;

namespace Apotheosis.Runtime.Particles.Emitters.Modules
{
    /// <summary>2D 姿态初始化模块（提供并初始化 <see cref="ParticlePose2D"/>）。</summary>
    [ProvidesComponents(typeof(ParticlePose2D))]
    public sealed class InitPose2DModule : IParticleSpawnModule
    {
        private static readonly ComponentTypes Provided = ComponentTypes.Get<ParticlePose2D>();

        /// <summary>等比初始缩放范围。</summary>
        public ParamValue<FloatRange> Scale { get; }

        /// <summary>非等比缩放乘数（叠加于 <see cref="Scale"/> 采样结果之上）。</summary>
        public ParamValue<Vector2> ScaleMultiplier { get; }

        /// <summary>初始旋转弧度范围（<see cref="RandomRotation"/> 为真时忽略）。</summary>
        public ParamValue<FloatRange> Rotation { get; }

        /// <summary>是否在 <c>[0, 2π)</c> 内完全随机化初始旋转角。</summary>
        public bool RandomRotation { get; }

        /// <summary>初始 2D 角速度范围（弧度/秒）。</summary>
        public ParamValue<FloatRange> AngularVelocity { get; }

        /// <summary>世界空间发射时是否继承宿主原点 2D 旋转角与镜像手性。</summary>
        public bool InheritOriginRotation { get; }

        public ParticleSpawnPhase Phase => ParticleSpawnPhase.Pose;
        public ComponentTypes ProvidedComponents => Provided;

        public InitPose2DModule(ParamValue<FloatRange>? scale = null, ParamValue<Vector2>? scaleMultiplier = null, ParamValue<FloatRange> rotation = default,
            bool randomRotation = false, ParamValue<FloatRange> angularVelocity = default, bool inheritOriginRotation = false)
        {
            Scale = scale ?? new FloatRange(1f);
            ScaleMultiplier = scaleMultiplier ?? Vector2.One;
            Rotation = rotation;
            RandomRotation = randomRotation;
            AngularVelocity = angularVelocity;
            InheritOriginRotation = inheritOriginRotation;
        }

        public void Initialize(in ParticleSpawnBatch batch, in ParticleEmitContext ctx, ref ParticleRandom rng)
        {
            Span<ParticlePose2D> poses = batch.GetSpan<ParticlePose2D>();
            FloatRange scale = Scale.Resolve(in ctx.Params);
            Vector2 mul = ScaleMultiplier.Resolve(in ctx.Params);
            FloatRange rotRange = Rotation.Resolve(in ctx.Params);
            bool randomRot = RandomRotation;
            FloatRange angRange = AngularVelocity.Resolve(in ctx.Params);

            float originRot = 0f;
            bool mirror2D = false;
            if (!ctx.IsLocalSpace && InheritOriginRotation)
            {
                Matrix m = ctx.Origin.WorldMatrix;
                bool hasAxisX = float.IsFinite(m.M11) && float.IsFinite(m.M12) && (m.M11 != 0f || m.M12 != 0f);
                // 直接消费发射器在世界空间预判定的 2D 镜像真源：还原未翻转基准角并同步反转局部旋转、角速度与 X 缩放符号，防止倒翻 180°
                mirror2D = ctx.OriginMirror2D;
                if (mirror2D)
                    originRot = hasAxisX ? MathF.Atan2(-m.M12, -m.M11) : 0f;
                else
                    originRot = hasAxisX ? MathF.Atan2(m.M12, m.M11) : 0f;
            }

            if (mirror2D)
            {
                for (int i = 0; i < poses.Length; i++)
                {
                    float s = scale.Sample(ref rng);
                    float localRot = randomRot ? rng.NextAngle() : rotRange.Sample(ref rng);
                    float angVel = -angRange.Sample(ref rng);
                    poses[i] = new ParticlePose2D(originRot - localRot, angVel, new Vector2(-(s * mul.X), s * mul.Y));
                }
            }
            else
            {
                for (int i = 0; i < poses.Length; i++)
                {
                    float s = scale.Sample(ref rng);
                    float localRot = randomRot ? rng.NextAngle() : rotRange.Sample(ref rng);
                    float angVel = angRange.Sample(ref rng);
                    poses[i] = new ParticlePose2D(localRot + originRot, angVel, new Vector2(s * mul.X, s * mul.Y));
                }
            }
        }
    }
}
