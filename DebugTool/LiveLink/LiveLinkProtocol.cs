#if DEBUG
#nullable enable

using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Apotheosis.DebugTool.LiveLink
{
    /// <summary>Live Link 命名管道长度前缀帧编解码工具。</summary>
    public static class LiveLinkProtocol
    {
        /// <summary>默认命名管道名称。</summary>
        public const string DefaultPipeName = "Apotheosis.LiveLink";

        /// <summary>单帧 JSON 载荷最大允许字节数（4 MB）。</summary>
        public const int MaxFrameBytes = 4 * 1024 * 1024;

        /// <summary>从流中异步读取一帧（4 字节小端长度前缀 + UTF-8 JSON）；对端正常关闭返回 <see langword="null"/>。</summary>
        public static async ValueTask<byte[]?> ReadFrameAsync(Stream stream, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(stream);

            byte[] header = new byte[4];
            int headerRead = 0;
            while (headerRead < header.Length)
            {
                int bytes = await stream.ReadAsync(header.AsMemory(headerRead, header.Length - headerRead), ct).ConfigureAwait(false);
                if (bytes == 0)
                {
                    if (headerRead == 0)
                        return null;
                    throw new EndOfStreamException("Unexpected end of stream while reading LiveLink frame header.");
                }

                headerRead += bytes;
            }

            int payloadLength = BinaryPrimitives.ReadInt32LittleEndian(header);
            if (payloadLength <= 0 || payloadLength > MaxFrameBytes)
                throw new InvalidDataException($"Invalid LiveLink frame length {payloadLength} (allowed 1..{MaxFrameBytes}).");

            byte[] payload = new byte[payloadLength];
            await stream.ReadExactlyAsync(payload, ct).ConfigureAwait(false);
            return payload;
        }

        /// <summary>向流中异步写入一帧（4 字节小端长度前缀 + UTF-8 JSON）。</summary>
        public static async ValueTask WriteFrameAsync(Stream stream, ReadOnlyMemory<byte> payload, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(stream);
            if (payload.Length <= 0 || payload.Length > MaxFrameBytes)
                throw new InvalidDataException($"Invalid LiveLink frame length {payload.Length} (allowed 1..{MaxFrameBytes}).");

            byte[] header = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(header, payload.Length);
            await stream.WriteAsync(header, ct).ConfigureAwait(false);
            await stream.WriteAsync(payload, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }
    }
}
#endif
