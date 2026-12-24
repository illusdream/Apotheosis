#nullable enable

using System.Runtime.CompilerServices;

namespace Apotheosis.Runtime.Particles.Params
{
#if DEBUG
    /// <summary>调试面板专用的非泛型参数值桥接接口（仅 Debug 构建存在）。</summary>
    internal interface IParamValueBox
    {
        bool IsBound { get; }
        ushort KeyId { get; }
        object BoxDefaultValue();
        object WithDefaultValue(object newDefault);
    }
#endif

    /// <summary>支持静态字面量与动态参数键双模式的参数值包装结构。</summary>
#if DEBUG
    public readonly struct ParamValue<T> : IParamValueBox where T : unmanaged
#else
    public readonly struct ParamValue<T> where T : unmanaged
#endif
    {
        /// <summary>未绑定动态键或本次发射未提供覆盖时使用的默认值。</summary>
        public readonly T DefaultValue;

        /// <summary>绑定的动态参数键（<c>default</c> 表示固定字面量）。</summary>
        public readonly ParticleParamKey<T> Key;

        /// <summary>是否绑定了有效的动态参数键。</summary>
        public bool IsBound => Key.IsValid;

        public ParamValue(T defaultValue)
        {
            DefaultValue = defaultValue;
            Key = default;
        }

        public ParamValue(ParticleParamKey<T> key, T fallbackValue = default)
        {
            DefaultValue = fallbackValue;
            Key = key;
        }

        /// <summary>优先从发射参数视图读取动态覆盖值，未命中时回退至 <see cref="DefaultValue"/>。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public T Resolve(in ParticleParamView paramsView) => Key.IsValid && paramsView.TryGet(Key, out T value) ? value : DefaultValue;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static implicit operator ParamValue<T>(T value) => new(value);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static implicit operator ParamValue<T>(ParticleParamKey<T> key) => new(key);

#if DEBUG
        ushort IParamValueBox.KeyId => Key.Id;

        object IParamValueBox.BoxDefaultValue() => DefaultValue;

        object IParamValueBox.WithDefaultValue(object newDefault) => new ParamValue<T>(Key, (T)newDefault);
#endif
    }
}
