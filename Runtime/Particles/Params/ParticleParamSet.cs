#nullable enable

using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Apotheosis.Runtime.Particles.Params
{
    /// <summary>粒子动态参数 4 字节 TLV 编解码工具（布局：2B KeyId + 2B ValueSize + 未对齐值字节）。</summary>
    internal static class ParticleParamCodec
    {
        public const int HeaderSize = 4;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryFindValueOffset(ReadOnlySpan<byte> buffer, ushort keyId, out int valueOffset, out ushort valueSize)
        {
            int offset = 0;
            int length = buffer.Length;
            ref byte baseRef = ref MemoryMarshal.GetReference(buffer);

            while (offset + HeaderSize <= length)
            {
                ushort entryKey = Unsafe.ReadUnaligned<ushort>(ref Unsafe.Add(ref baseRef, offset));
                ushort entrySize = Unsafe.ReadUnaligned<ushort>(ref Unsafe.Add(ref baseRef, offset + 2));
                int payloadOffset = offset + HeaderSize;
                if (entrySize > length - payloadOffset)
                    break;

                if (entryKey == keyId)
                {
                    valueOffset = payloadOffset;
                    valueSize = entrySize;
                    return true;
                }

                offset = payloadOffset + entrySize;
            }

            valueOffset = 0;
            valueSize = 0;
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryRead<T>(ReadOnlySpan<byte> buffer, ushort keyId, out T value) where T : unmanaged
        {
            if (TryFindValueOffset(buffer, keyId, out int valueOffset, out ushort valueSize) && valueSize == Unsafe.SizeOf<T>())
            {
                value = Unsafe.ReadUnaligned<T>(ref Unsafe.Add(ref MemoryMarshal.GetReference(buffer), valueOffset));
                return true;
            }

            value = default;
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void WriteHeader(Span<byte> dst, ushort keyId, ushort valueSize)
        {
            ref byte dstRef = ref MemoryMarshal.GetReference(dst);
            Unsafe.WriteUnaligned(ref dstRef, keyId);
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref dstRef, 2), valueSize);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void WriteEntry<T>(Span<byte> dst, ushort keyId, in T value) where T : unmanaged
        {
            int valueSize = Unsafe.SizeOf<T>();
            ref byte dstRef = ref MemoryMarshal.GetReference(dst);
            Unsafe.WriteUnaligned(ref dstRef, keyId);
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref dstRef, 2), (ushort)valueSize);
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref dstRef, HeaderSize), value);
        }
    }

    /// <summary>主线程零 GC 粒子动态参数包构建器（256B 内纯栈存储，超限时自动溢出至托管数组）。</summary>
    public struct ParticleParamSet
    {
        /// <summary>内联栈上缓冲容量（字节）。</summary>
        public const int InlineCapacityBytes = 256;

        [InlineArray(InlineCapacityBytes)]
        private struct InlineParamBuffer
        {
            private byte _element0;
        }

        private InlineParamBuffer _inline;
        private byte[]? _overflow;
        private int _length;

        /// <summary>当前参数包是否为空。</summary>
        public readonly bool IsEmpty => _length == 0;

        /// <summary>当前已写入的 TLV 字节长度。</summary>
        public readonly int ByteLength => _length;

        /// <summary>设置或覆写指定键的参数值（同键幂等原位覆写，无效键静默忽略）。</summary>
        public void Set<T>(ParticleParamKey<T> key, in T value) where T : unmanaged
        {
            if (!key.IsValid)
                return;

            int valueSize = Unsafe.SizeOf<T>();
            if (valueSize > ushort.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(value), $"参数类型 '{typeof(T).Name}' 尺寸 ({valueSize}B) 超过 TLV 上限 ({ushort.MaxValue}B)。");

            Span<byte> written = GetWritableSpan(_length);
            if (ParticleParamCodec.TryFindValueOffset(written, key.Id, out int valueOffset, out ushort existingSize))
            {
                if (existingSize == valueSize)
                    Unsafe.WriteUnaligned(ref Unsafe.Add(ref MemoryMarshal.GetReference(written), valueOffset), value);
                return;
            }

            int needed = ParticleParamCodec.HeaderSize + valueSize;
            int newLength = checked(_length + needed);
            EnsureCapacity(newLength);

            Span<byte> dst = GetWritableSpan(newLength).Slice(_length, needed);
            ParticleParamCodec.WriteEntry(dst, key.Id, in value);
            _length = newLength;
        }

        /// <summary>清空已写入的参数条目（保留已分配的溢出数组以便后续复用）。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Clear() => _length = 0;

        /// <summary>快捷构造仅包含单个键值对的参数包。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ParticleParamSet Of<T>(ParticleParamKey<T> key, in T value) where T : unmanaged
        {
            ParticleParamSet set = default;
            set.Set(key, in value);
            return set;
        }

        /// <summary>获取已写入 TLV 字节的只读视图。</summary>
        [UnscopedRef]
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly ReadOnlySpan<byte> AsReadOnlySpan()
        {
            if (_length <= 0)
                return ReadOnlySpan<byte>.Empty;

            if (_overflow is not null)
                return _overflow.AsSpan(0, _length);

            return ((ReadOnlySpan<byte>)_inline).Slice(0, _length);
        }

        [UnscopedRef]
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private Span<byte> GetWritableSpan(int length)
        {
            if (length <= 0)
                return Span<byte>.Empty;

            if (_overflow is not null)
                return _overflow.AsSpan(0, length);

            return ((Span<byte>)_inline).Slice(0, length);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void EnsureCapacity(int required)
        {
            if (_overflow is null)
            {
                if (required <= InlineCapacityBytes)
                    return;

                // 首次超过内联上限时迁移至 2 的幂次托管数组，最低 512B
                int newCapacity = InlineCapacityBytes * 2;
                while (newCapacity < required)
                    newCapacity = (int)Math.Min(Array.MaxLength, (long)newCapacity * 2);

                byte[] buffer = new byte[newCapacity];
                if (_length > 0)
                    ((ReadOnlySpan<byte>)_inline).Slice(0, _length).CopyTo(buffer);
                _overflow = buffer;
                return;
            }

            if (required <= _overflow.Length)
                return;

            int nextCapacity = _overflow.Length;
            while (nextCapacity < required)
                nextCapacity = (int)Math.Min(Array.MaxLength, (long)nextCapacity * 2);

            Array.Resize(ref _overflow, nextCapacity);
        }
    }
}
