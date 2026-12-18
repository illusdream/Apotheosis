#nullable enable

using System;
using System.Collections.Generic;
using Apotheosis.Runtime.Foundation.Transform;
using Apotheosis.Runtime.Utils;
using Microsoft.Xna.Framework;

namespace Apotheosis.Runtime.Animation.Skeleton
{
    /// <summary>骨骼的层级、长度与静止局部变换。</summary>
    public readonly struct BoneDefinition
    {
        public string Name { get; }
        /// <summary>父骨索引，根骨为 -1。</summary>
        public int ParentIndex { get; }
        /// <summary>沿局部 +X 轴到骨末端的距离。</summary>
        public float Length { get; }
        public Transform3D RestLocal { get; }

        internal BoneDefinition(string name, int parentIndex, float length, Transform3D restLocal)
        {
            Name = name;
            ParentIndex = parentIndex;
            Length = length;
            RestLocal = restLocal;
        }
    }

    /// <summary>挂点相对所属骨骼的局部变换。</summary>
    public readonly struct SocketDefinition
    {
        public string Name { get; }
        public int BoneIndex { get; }
        public Transform3D LocalOffset { get; }

        internal SocketDefinition(string name, int boneIndex, Transform3D localOffset)
        {
            Name = name;
            BoneIndex = boneIndex;
            LocalOffset = localOffset;
        }
    }

    /// <summary>可由多个姿态共享的不可变骨架。</summary>
    public sealed class SkeletonAsset
    {
        private readonly BoneDefinition[] _bones;
        private readonly SocketDefinition[] _sockets;
        private readonly Dictionary<string, int> _boneIndices;
        private readonly Dictionary<string, int> _socketIndices;

        public string Name { get; }
        public int BoneCount => _bones.Length;
        public int SocketCount => _sockets.Length;
        public IReadOnlyList<BoneDefinition> Bones { get; }
        public IReadOnlyList<SocketDefinition> Sockets { get; }
        public ReadOnlySpan<BoneDefinition> BonesSpan => _bones;
        public ReadOnlySpan<SocketDefinition> SocketsSpan => _sockets;

        private SkeletonAsset(string name, BoneDefinition[] bones, SocketDefinition[] sockets, Dictionary<string, int> boneIndices, Dictionary<string, int> socketIndices)
        {
            Name = name;
            _bones = bones;
            _sockets = sockets;
            _boneIndices = boneIndices;
            _socketIndices = socketIndices;
            Bones = Array.AsReadOnly(_bones);
            Sockets = Array.AsReadOnly(_sockets);
        }

        public BoneDefinition GetBone(int index) => _bones[index];
        public SocketDefinition GetSocket(int index) => _sockets[index];
        public bool TryGetBoneIndex(string name, out int index) => _boneIndices.TryGetValue(name, out index);
        public int GetBoneIndex(string name) => _boneIndices[name];
        public bool TryGetSocketIndex(string name, out int index) => _socketIndices.TryGetValue(name, out index);
        public int GetSocketIndex(string name) => _socketIndices[name];

        /// <summary>按父骨在前的顺序构建骨架。</summary>
        public sealed class Builder
        {
            private readonly string _name;
            private readonly List<BoneDefinition> _bones = new();
            private readonly List<SocketDefinition> _sockets = new();
            private readonly Dictionary<string, int> _boneIndices = new(StringComparer.Ordinal);
            private readonly Dictionary<string, int> _socketIndices = new(StringComparer.Ordinal);

            public Builder(string name = "") => _name = name ?? string.Empty;

            /// <summary>添加根骨或已存在父骨的子骨。</summary>
            public Builder AddBone(string name, string? parentName = null, float length = 0f, Transform3D? restLocal = null)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(name);
                if (!float.IsFinite(length) || length < 0f)
                    throw new ArgumentOutOfRangeException(nameof(length));

                // 只允许引用已加入的父骨，保证正向遍历时父骨已经求值。
                int parentIndex = parentName is null ? -1 : _boneIndices[parentName];
                Transform3D rest = restLocal ?? Transform3D.Identity;
                rest.Rotation = MathUtils.NormalizeSafe(rest.Rotation);
                _boneIndices.Add(name, _bones.Count);
                _bones.Add(new BoneDefinition(name, parentIndex, length, rest));
                return this;
            }

            /// <summary>用平面变换添加骨骼。</summary>
            public Builder AddBone2D(string name, string? parentName = null, float length = 0f, Vector2 position = default, float rotationZ = 0f, Vector2? scale = null)
                => AddBone(name, parentName, length, Transform3D.From2D(position, rotationZ, scale));

            /// <summary>在指定骨骼上添加挂点。</summary>
            public Builder AddSocket(string name, string boneName, Transform3D? localOffset = null)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(name);
                int boneIndex = _boneIndices[boneName];
                Transform3D offset = localOffset ?? Transform3D.Identity;
                offset.Rotation = MathUtils.NormalizeSafe(offset.Rotation);
                _socketIndices.Add(name, _sockets.Count);
                _sockets.Add(new SocketDefinition(name, boneIndex, offset));
                return this;
            }

            /// <summary>用平面变换添加挂点。</summary>
            public Builder AddSocket2D(string name, string boneName, Vector2 position = default, float rotationZ = 0f, Vector2? scale = null)
                => AddSocket(name, boneName, Transform3D.From2D(position, rotationZ, scale));

            /// <summary>生成独立的骨架快照。</summary>
            public SkeletonAsset Build() => new(_name, _bones.ToArray(), _sockets.ToArray(), new(_boneIndices, StringComparer.Ordinal), new(_socketIndices, StringComparer.Ordinal));
        }
    }
}
