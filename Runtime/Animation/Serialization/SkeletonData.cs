#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using Apotheosis.Runtime.Animation.Skeleton;
using Apotheosis.Runtime.Foundation.Serialization;
using Apotheosis.Runtime.Foundation.Transform;

namespace Apotheosis.Runtime.Animation.Serialization
{
    /// <summary>骨架资源的 JSON 配置数据。</summary>
    [JsonModel(Version = 1, IncludeAllPublic = true)]
    public sealed partial class SkeletonData
    {
        /// <summary>骨架名称。</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>按父骨在前顺序排列的骨骼定义列表。</summary>
        public List<SkeletonBoneData> Bones { get; set; } = new();

        /// <summary>挂点定义列表。</summary>
        public List<SkeletonSocketData> Sockets { get; set; } = new();

        /// <summary>从运行时不可变骨架资源提取可序列化配置。</summary>
        public static SkeletonData FromAsset(SkeletonAsset asset)
        {
            ArgumentNullException.ThrowIfNull(asset);

            SkeletonData data = new()
            {
                Name = asset.Name,
                Bones = new List<SkeletonBoneData>(asset.BoneCount),
                Sockets = new List<SkeletonSocketData>(asset.SocketCount),
            };

            for (int i = 0; i < asset.BoneCount; i++)
            {
                BoneDefinition bone = asset.GetBone(i);
                string? parentName = bone.ParentIndex >= 0 ? asset.GetBone(bone.ParentIndex).Name : null;
                data.Bones.Add(new SkeletonBoneData
                {
                    Name = bone.Name,
                    Parent = parentName,
                    Length = bone.Length,
                    Rest = bone.RestLocal,
                });
            }

            for (int i = 0; i < asset.SocketCount; i++)
            {
                SocketDefinition socket = asset.GetSocket(i);
                data.Sockets.Add(new SkeletonSocketData
                {
                    Name = socket.Name,
                    Bone = asset.GetBone(socket.BoneIndex).Name,
                    Offset = socket.LocalOffset,
                });
            }

            return data;
        }

        /// <summary>通过构建器校验并重建运行时不可变骨架资源。</summary>
        public SkeletonAsset ToAsset()
        {
            if (Bones is null)
                throw new InvalidDataException($"Skeleton '{Name}' has null Bones collection.");
            if (Sockets is null)
                throw new InvalidDataException($"Skeleton '{Name}' has null Sockets collection.");

            SkeletonAsset.Builder builder = new(Name ?? string.Empty);

            for (int i = 0; i < Bones.Count; i++)
            {
                SkeletonBoneData? bone = Bones[i];
                if (bone is null)
                    throw new InvalidDataException($"Skeleton '{Name}' contains a null bone at index {i}.");

                try
                {
                    builder.AddBone(bone.Name, bone.Parent, bone.Length, bone.Rest);
                }
                catch (Exception ex) when (ex is KeyNotFoundException or ArgumentException)
                {
                    // 将构建器的查表/参数异常统一转为带骨名上下文的格式错误。
                    throw new InvalidDataException(
                        $"Invalid bone '{bone.Name}' (parent: '{bone.Parent ?? "<root>"}') in skeleton '{Name}': {ex.Message}", ex);
                }
            }

            for (int i = 0; i < Sockets.Count; i++)
            {
                SkeletonSocketData? socket = Sockets[i];
                if (socket is null)
                    throw new InvalidDataException($"Skeleton '{Name}' contains a null socket at index {i}.");

                try
                {
                    builder.AddSocket(socket.Name, socket.Bone, socket.Offset);
                }
                catch (Exception ex) when (ex is KeyNotFoundException or ArgumentException)
                {
                    throw new InvalidDataException($"Invalid socket '{socket.Name}' (bone: '{socket.Bone}') in skeleton '{Name}': {ex.Message}", ex);
                }
            }

            return builder.Build();
        }
    }

    /// <summary>单根骨骼的 JSON 配置数据。</summary>
    [JsonModel(IncludeAllPublic = true)]
    public sealed partial class SkeletonBoneData
    {
        /// <summary>骨骼名称。</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>父骨名称，根骨为 null。</summary>
        public string? Parent { get; set; }

        /// <summary>沿局部 +X 轴的骨骼长度。</summary>
        public float Length { get; set; }

        /// <summary>静止局部变换。</summary>
        public Transform3D Rest { get; set; } = Transform3D.Identity;
    }

    /// <summary>单个挂点的 JSON 配置数据。</summary>
    [JsonModel(IncludeAllPublic = true)]
    public sealed partial class SkeletonSocketData
    {
        /// <summary>挂点名称。</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>所属骨骼名称。</summary>
        public string Bone { get; set; } = string.Empty;

        /// <summary>相对所属骨骼的局部偏移变换。</summary>
        public Transform3D Offset { get; set; } = Transform3D.Identity;
    }
}
