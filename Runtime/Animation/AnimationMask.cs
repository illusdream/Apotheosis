#nullable enable

using System;
using System.Collections.Generic;
using Apotheosis.Runtime.Foundation.Binding;

namespace Apotheosis.Runtime.Animation
{
    /// <summary>属性遮罩的筛选方式。</summary>
    public enum AnimationMaskMode : byte
    {
        /// <summary>仅放行列表内的属性。</summary>
        Include = 0,
        /// <summary>屏蔽列表内的属性。</summary>
        Exclude = 1,
    }

    /// <summary>按属性标识筛选动画层的输出。</summary>
    public sealed class AnimationMask(AnimationMaskMode mode = AnimationMaskMode.Include)
    {
        private readonly List<string> _properties = new();

        /// <summary>筛选方式。</summary>
        public AnimationMaskMode Mode { get; set; } = mode;

        /// <summary>参与筛选的属性标识。</summary>
        public IReadOnlyList<string> Properties => _properties;

        /// <summary>添加不重复的属性标识。</summary>
        public AnimationMask Add(string propertyId)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(propertyId);
            if (IndexOf(propertyId) < 0)
                _properties.Add(propertyId);
            return this;
        }

        /// <summary>添加绑定对应的属性标识。</summary>
        public AnimationMask Add(IPropertyBinding binding)
        {
            ArgumentNullException.ThrowIfNull(binding);
            return Add(binding.PropertyId);
        }

        /// <summary>移除指定属性标识。</summary>
        public bool Remove(string propertyId)
        {
            int index = IndexOf(propertyId);
            if (index < 0)
                return false;
            _properties.RemoveAt(index);
            return true;
        }

        /// <summary>清空属性列表。</summary>
        public void Clear() => _properties.Clear();

        /// <summary>判断是否放行指定属性。</summary>
        public bool Allows(string propertyId) => (IndexOf(propertyId) >= 0) == (Mode == AnimationMaskMode.Include);

        private int IndexOf(string propertyId)
        {
            for (int i = 0; i < _properties.Count; i++)
            {
                if (string.Equals(_properties[i], propertyId, StringComparison.Ordinal))
                    return i;
            }
            return -1;
        }
    }
}
