using System.Collections.Generic;
using NetMQ.Core;
using NetMQ.Core.Transports;
using Xunit;

namespace NetMQ.Tests
{
    public class DecoderTests
    {
        [Theory]
        [InlineData(new byte[] { 0x04, 5, 4, (byte)'P', (byte)'O', (byte)'N', (byte)'G' })]
        [InlineData(new byte[] { 0x06, 0, 0, 0, 0, 0, 0, 0, 5, 4, (byte)'P', (byte)'O', (byte)'N', (byte)'G' })]
        public void V2DecoderReturnsTheBufferOfAnIgnoredCommand(byte[] command)
        {
            var pool = new RecordingBufferPool();
            BufferPool.SetCustomBufferPool(pool);
            try
            {
                var decoder = new V2Decoder(64, -1, Endianness.Big);

                // A session ignores a command: it returns Ok and leaves the message as it is
                for (int i = 0; i < 3; i++)
                {
                    Assert.Equal(DecodeResult.MessageReady, decoder.Decode(new ByteArraySegment(command), command.Length, out _));
                    Assert.Equal(PushMsgResult.Ok, decoder.PushMsg((ref Msg msg) => PushMsgResult.Ok));
                }

                // The last one stays in the decoder until the next message
                Assert.Equal(3, pool.Taken.Count);
                Assert.Equal(pool.Taken.GetRange(0, 2), pool.Returned);
            }
            finally
            {
                BufferPool.SetGCBufferPool();
            }
        }

        private sealed class RecordingBufferPool : IBufferPool
        {
            public List<byte[]> Taken { get; } = new List<byte[]>();
            public List<byte[]> Returned { get; } = new List<byte[]>();

            public byte[] Take(int size)
            {
                var buffer = new byte[size];
                Taken.Add(buffer);
                return buffer;
            }

            public void Return(byte[] buffer) => Returned.Add(buffer);

            public void Dispose()
            {
            }
        }
    }
}
