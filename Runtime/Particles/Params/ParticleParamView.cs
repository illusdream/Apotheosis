#nullable enable

using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Apotheosis.Runtime.Foundation.Collections;

namespace Apotheosis.Runtime.Particles.Params
{
    /// <summary>工作线程侧只读动态参数视图，支持「单次爆发覆盖 &gt; 持续实例常驻」两级零分配查询。</summary>
    public readonly ref struct ParticleParamView
    {
        private readonly ReadOnlySpan<byte> _overrideBytes;
        private readonly ReadOnlySpan<byte> _instanceBytes;

        /// <summary>当前视图是否不包含任何动态参数。</summary>
        public bool IsEmpty => _overrideBytes.IsEmpty && _instanceBytes.IsEmpty;

        public ParticleParamView(ReadOnlySpan<byte> overrideBytes, ReadOnlySpan<byte> instanceBytes = default)
        {
            _overrideBytes = overrideBytes;
            _instanceBytes = instanceBytes;
        }

        /// <summary>按单次覆盖优先、实例常驻回退的顺序读取指定键的参数值。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGet<T>(ParticleParamKey<T> key, out T value) where T : unmanaged
        {
            if (!key.IsValid || (_overrideBytes.IsEmpty && _instanceBytes.IsEmpty))
            {
                value = default;
                return false;
            }

            if (!_overrideBytes.IsEmpty && ParticleParamCodec.TryRead(_overrideBytes, key.Id, out value))
                return true;

            if (!_instanceBytes.IsEmpty && ParticleParamCodec.TryRead(_instanceBytes, key.Id, out value))
                return true;

            value = default;
            return false;
        }

        /// <summary>检查视图中是否包含指定键的参数。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Has<T>(ParticleParamKey<T> key) where T : unmanaged
        {
            if (!key.IsValid || (_overrideBytes.IsEmpty && _instanceBytes.IsEmpty))
                return false;

            int expectedSize = Unsafe.SizeOf<T>();
            if (!_overrideBytes.IsEmpty && ParticleParamCodec.TryFindValueOffset(_overrideBytes, key.Id, out _, out ushort overrideSize) && overrideSize == expectedSize)
                return true;

            return !_instanceBytes.IsEmpty && ParticleParamCodec.TryFindValueOffset(_instanceBytes, key.Id, out _, out ushort instanceSize) && instanceSize == expectedSize;
        }
    }

    /// <summary>工作线程独占、池化复用的持续粒子实例常驻参数表。</summary>
    internal sealed class ParticleParamStore
    {
        private ValueBuffer<byte> _bytes = new(64, 64);

        public bool IsEmpty => _bytes.Count == 0;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ReadOnlySpan<byte> AsReadOnlySpan() => _bytes.AsReadOnlySpan();

        /// <summary>按 4B TLV 增量合并输入参数流（同键原位覆写，新键末尾追加）。</summary>
        public void Apply(ReadOnlySpan<byte> incomingBytes)
        {
            if (incomingBytes.IsEmpty)
                return;

            int offset = 0;
            int length = incomingBytes.Length;
            ref byte srcRef = ref MemoryMarshal.GetReference(incomingBytes);

            while (offset + ParticleParamCodec.HeaderSize <= length)
            {
                ushort keyId = Unsafe.ReadUnaligned<ushort>(ref Unsafe.Add(ref srcRef, offset));
                ushort valueSize = Unsafe.ReadUnaligned<ushort>(ref Unsafe.Add(ref srcRef, offset + 2));
                int payloadOffset = offset + ParticleParamCodec.HeaderSize;
                if (valueSize > length - payloadOffset)
                    break;

                ReadOnlySpan<byte> valueSpan = incomingBytes.Slice(payloadOffset, valueSize);
                Span<byte> current = _bytes.AsSpan();
                if (ParticleParamCodec.TryFindValueOffset(current, keyId, out int existingOffset, out ushort existingSize))
                {
                    if (existingSize == valueSize)
                        valueSpan.CopyTo(current.Slice(existingOffset, valueSize));
                }
                else
                {
                    Span<byte> dst = _bytes.AllocateSpan(ParticleParamCodec.HeaderSize + valueSize);
                    ParticleParamCodec.WriteHeader(dst, keyId, valueSize);
                    valueSpan.CopyTo(dst.Slice(ParticleParamCodec.HeaderSize, valueSize));
                }

                offset = payloadOffset + valueSize;
            }
        }

        public void Clear() => _bytes.Clear(clearReferences: false);
    }
}
