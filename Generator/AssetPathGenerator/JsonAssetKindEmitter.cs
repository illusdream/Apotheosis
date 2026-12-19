using System;
using System.Text;

namespace Apotheosis.Generator.AssetPathGenerator;

/// <summary>
/// 针对 JSON 资产（<c>.anim</c> / <c>.skel</c> / <c>.timeline</c>）的可插拔资源发射器，
/// 生成强类型 <c>JsonAsset&lt;T&gt;</c> 懒加载属性及 <c>__Unload()</c> 清理语句。
/// </summary>
internal sealed class JsonAssetKindEmitter : IAssetKindEmitter
{
    private const string JsonAssetGenericPrefix = "global::Apotheosis.Runtime.Foundation.Serialization.JsonAsset<";
    private const string JsonAssetManagerType = "global::Apotheosis.Runtime.Foundation.Serialization.Hosting.JsonAssetManager";

    private const string AnimationClipType = "global::Apotheosis.Runtime.Animation.AnimationClip";
    private const string SkeletonAssetType = "global::Apotheosis.Runtime.Animation.Skeleton.SkeletonAsset";
    private const string TimelineDataType = "global::Apotheosis.Runtime.Animation.Serialization.TimelineData";

    public static readonly JsonAssetKindEmitter Instance = new();

    public void EmitMembers(StringBuilder sb, string indent, AssetRecord asset, string propName, string pathConstName, string fieldName, string xmlSafePath)
    {
        string valueType;
        string kindDesc;

        switch (asset.Kind)
        {
            case AssetKind.Animation:
                valueType = AnimationClipType;
                kindDesc = "动画";
                break;

            case AssetKind.Skeleton:
                valueType = SkeletonAssetType;
                kindDesc = "骨架";
                break;

            case AssetKind.Timeline:
                valueType = TimelineDataType;
                kindDesc = "时间轴";
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(asset), asset.Kind, "Unsupported JSON asset kind.");
        }

        string propType = JsonAssetGenericPrefix + valueType + ">";
        sb.Append(indent).Append("private static ").Append(propType).Append("? ").Append(fieldName).AppendLine(";");
        sb.Append(indent).Append("/// <summary>懒加载").Append(kindDesc).Append("资源：<c>").Append(xmlSafePath).AppendLine("</c></summary>");
        sb.Append(indent).Append("public static ").Append(propType).Append(' ').Append(propName)
          .Append(" => ").Append(fieldName).Append(" ??= ")
          .Append(JsonAssetManagerType).Append(".Get<").Append(valueType).Append(">(").Append(pathConstName).AppendLine(");");
    }

    public void EmitUnload(StringBuilder sb, string indent, AssetRecord asset, string fieldName)
    {
        sb.Append(indent).Append(fieldName).AppendLine(" = null;");
    }
}
