using System.Runtime.CompilerServices;
using Apotheosis.Runtime.Foundation.Serialization;

namespace ApotheosisEditor.Backend;

/// <summary>与原版 <c>Player.CompositeArmStretchAmount</c> 同名同值的编辑器镜像枚举，用于零 Terraria 依赖下读写手臂伸展轨道。</summary>
public enum EditorCompositeArmStretchAmount : byte
{
    /// <summary>完全伸展。</summary>
    Full = 0,

    /// <summary>不伸展。</summary>
    None = 1,

    /// <summary>四分之一伸展。</summary>
    Quarter = 2,

    /// <summary>四分之三伸展。</summary>
    ThreeQuarters = 3,
}

/// <summary>注册编辑器所需的自定义 JSON 值编解码器，与运行时 <c>VanillaPlayerRig</c> 保持格式互通。</summary>
public static class EditorCodecs
{
    /// <summary>原版手臂伸展枚举在 JSON 中使用的稳定类型标识。</summary>
    public const string CompositeArmStretchTypeId = "CompositeArmStretchAmount";

    /// <summary>确保编辑器自定义值编解码器已注册到全局注册表。</summary>
    public static void EnsureRegistered()
        => ValueCodecRegistry.RegisterEnum<EditorCompositeArmStretchAmount>(CompositeArmStretchTypeId);

#pragma warning disable CA2255
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void RegisterOnModuleInit() => EnsureRegistered();
}
