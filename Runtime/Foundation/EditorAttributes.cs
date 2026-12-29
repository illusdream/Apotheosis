#nullable enable

using System;

namespace Apotheosis.Runtime.Foundation
{
    /// <summary>声明 <see cref="Microsoft.Xna.Framework.Vector2"/> 成员表示二维单位方向向量，外置编辑器将以方向圆盘/角度控件编辑并输出归一化向量。</summary>
    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
    public sealed class Direction2DAttribute : Attribute;
}
