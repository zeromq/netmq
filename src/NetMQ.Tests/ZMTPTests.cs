using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NetMQ.Monitoring;
using NetMQ.Sockets;
using Xunit;

#if NETFRAMEWORK
using ZeroMQ;
#endif

// ReSharper disable AccessToDisposedClosure
// ReSharper disable ExceptionNotDocumented

namespace NetMQ.Tests
{
    public class ZMTPTests : IClassFixture<CleanupAfterFixture>
    {
        public ZMTPTests() => NetMQConfig.Cleanup();

        private byte[] ReadRawXBytes(Socket raw, int toRead)
        {
            var bytes = new byte[toRead];
            int read = raw.Receive(bytes);

            while (read < toRead)
                read += raw.Receive(bytes, read, toRead - read, SocketFlags.None);

            return bytes;
        }
        
        [Fact]
        public void V2Test()
        {
            using var raw = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            using var socket = new DealerSocket();

            int port = socket.BindRandomPort("tcp://*");
            raw.Connect("127.0.0.1", port);

            // preamble
            ReadRawXBytes(raw, 10);

            raw.Send(new byte[] { 0xff, 0, 0, 0, 0, 0, 0, 0, 0, 0x7f, 1, 5 }); // Signature
            raw.Send(new byte[] { 0, 0 }); // Empty Identity
            raw.Send(new byte[] { 0, 1, 5 }); // One byte message

            // Receive rest of the greeting
            var signature = ReadRawXBytes(raw, 2);
            Assert.Equal(new byte[] { 3, 5 }, signature);

            // Receive the identity
            var identity = ReadRawXBytes(raw, 2);
            Assert.Equal(new byte[] { 0, 0 }, identity);

            // Receiving msg send by the raw
            var msg = socket.ReceiveFrameBytes();
            Assert.Equal(new byte[] { 5 }, msg);

            // Sending msg from socket to raw
            socket.SendFrame(new byte[] { 6 });
            msg = ReadRawXBytes(raw, 3);
            Assert.Equal(new byte[] { 0, 1, 6 }, msg);
        }

        [Fact]
        public void HeartbeatEnabled()
        {
            using (var sub = new SubscriberSocket())
            using (var pub = new PublisherSocket())
            {
                sub.Options.HeartbeatInterval = TimeSpan.FromMilliseconds(10);
                sub.Options.HeartbeatTimeout = TimeSpan.FromMilliseconds(1);

                int port = pub.BindRandomPort("tcp://*");
                sub.Connect($"tcp://localhost:{port}");

                Thread.Sleep(3000);
            }
        }

        [Fact]
        public void V3Test()
        {
            using (var raw = new StreamSocket())
            using (var socket = new DealerSocket())
            {
                int port = raw.BindRandomPort("tcp://*");
                socket.Options.HeartbeatInterval = TimeSpan.FromMilliseconds(100);
                socket.Connect($"tcp://localhost:{port}");

                var routingId = raw.ReceiveFrameBytes();
                var preamble = raw.ReceiveFrameBytes();
                Assert.Equal(10, preamble.Length);

                raw.SendMoreFrame(routingId).SendFrame(
                    new byte[64]
                    {
                        0xff, 0, 0, 0, 0, 0, 0, 0, 0, 0x7f, 3, 0, (byte) 'N', (byte) 'U', (byte) 'L', (byte) 'L',
                        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
                        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0
                    }); // V3 Greeting
                raw.SendMoreFrame(routingId).SendFrame(
                    new byte[43]
                    {
                        4, 41,
                        5, (byte) 'R', (byte) 'E', (byte) 'A', (byte) 'D', (byte) 'Y',
                        11, (byte) 'S', (byte) 'o', (byte) 'c', (byte) 'k', (byte) 'e', (byte) 't', (byte) '-',
                        (byte) 'T', (byte) 'y', (byte) 'p', (byte) 'e',
                        0, 0, 0, 6, (byte) 'D', (byte) 'E', (byte) 'A', (byte) 'L', (byte) 'E', (byte) 'R',
                        8, (byte) 'I', (byte) 'd', (byte) 'e', (byte) 'n', (byte) 't', (byte) 'i', (byte) 't',
                        (byte) 'y',
                        0, 0, 0, 0
                    }); // Ready Command

                int read = 0;
                while (read < 64 + 43 - 10)
                {
                    raw.SkipFrame(); // RoutingId
                    var bytes = raw.ReceiveFrameBytes();
                    read += bytes.Length;
                }

                raw.SendMoreFrame(routingId).SendFrame(new byte[] { 0, 1, 5 }); // One byte message

                // Receiving msg send by the raw
                var msg = socket.ReceiveFrameBytes();
                Assert.Equal(new byte[] { 5 }, msg);

                // Sending msg from socket to raw
                socket.SendFrame(new byte[] { 6 });
                raw.SkipFrame(); // RoutingId
                msg = raw.ReceiveFrameBytes();
                Assert.Equal(new byte[] { 0, 1, 6 }, msg);

                // Sending ping message
                raw.SendMoreFrame(routingId).SendFrame(new byte[11]
                    { 4, 9, 4, (byte) 'P', (byte) 'I', (byte) 'N', (byte) 'G', 0, 0, (byte) 'H', (byte) 'I' });

                // Receive pong
                raw.SkipFrame(); // RoutingId
                var ping = raw.ReceiveFrameBytes();
                Assert.Equal(
                    new byte[9] { 4, 7, 4, (byte) 'P', (byte) 'O', (byte) 'N', (byte) 'G', (byte) 'H', (byte) 'I' },
                    ping);

                // We should receive ping now
                raw.SkipFrame();
                ping = raw.ReceiveFrameBytes();
                Assert.Equal(new byte[9] { 4, 7, 4, (byte) 'P', (byte) 'I', (byte) 'N', (byte) 'G', 0, 0 }, ping);
            }
        }

        /// <summary>
        /// Connect to the port and complete a ZMTP 3.0 handshake with the NULL mechanism.
        /// </summary>
        private Socket ConnectV3(int port, string socketType)
        {
            var raw = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { ReceiveTimeout = 5000 };
            raw.Connect("127.0.0.1", port);

            var greeting = new byte[64];
            greeting[0] = 0xff;
            greeting[9] = 0x7f;
            greeting[10] = 3;
            Encoding.ASCII.GetBytes("NULL").CopyTo(greeting, 12);
            raw.Send(greeting);
            ReadRawXBytes(raw, 64);

            var ready = new List<byte> { 5 };
            ready.AddRange(Encoding.ASCII.GetBytes("READY"));
            ready.Add(11);
            ready.AddRange(Encoding.ASCII.GetBytes("Socket-Type"));
            ready.AddRange(new byte[] { 0, 0, 0, (byte) socketType.Length });
            ready.AddRange(Encoding.ASCII.GetBytes(socketType));
            raw.Send(new byte[] { 4, (byte) ready.Count });
            raw.Send(ready.ToArray());

            var header = ReadRawXBytes(raw, 2);
            Assert.Equal(4, header[0]);
            ReadRawXBytes(raw, header[1]);

            return raw;
        }

        [Fact]
        public void EmptyCommandIsIgnored()
        {
            using var socket = new DealerSocket();
            using var raw = ConnectV3(socket.BindRandomPort("tcp://*"), "DEALER");

            raw.Send(new byte[] { 4, 0 }); // Command with an empty body
            raw.Send(new byte[] { 0, 1, 5 }); // One byte message

            Assert.True(socket.TryReceiveFrameBytes(TimeSpan.FromSeconds(5), out var msg));
            Assert.Equal(new byte[] { 5 }, msg);
        }

        [Fact]
        public void EmptyCommandIsIgnoredByRadio()
        {
            using var radio = new RadioSocket();
            using var raw = ConnectV3(radio.BindRandomPort("tcp://*"), "DISH");

            raw.Send(new byte[] { 4, 0 }); // Command with an empty body
            raw.Send(new byte[] { 4, 6, 4, (byte) 'J', (byte) 'O', (byte) 'I', (byte) 'N', (byte) '2' }); // Join group 2

            // The join is processed on another thread, so send until something arrives
            Assert.True(SpinWait.SpinUntil(() =>
            {
                radio.Send("2", "HI");
                return raw.Poll(50000, SelectMode.SelectRead);
            }, TimeSpan.FromSeconds(5)));
            Assert.Equal(new byte[] { 1, 1, (byte) '2', 0, 2, (byte) 'H', (byte) 'I' }, ReadRawXBytes(raw, 7));
        }

#if NETFRAMEWORK
        [Fact]
        public void WithLibzmq()
        {
            using (var socket = new DealerSocket())
            using (var ctx = new ZContext())
            using (var zmq = ZSocket.Create(ctx, ZSocketType.DEALER))
            {
                // Find a free port dynamically to avoid AddressAlreadyInUseException
                int port;
                using (var temp = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
                {
                    temp.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                    port = ((IPEndPoint)temp.LocalEndPoint).Port;
                }

                zmq.Bind($"tcp://127.0.0.1:{port}");
                socket.Connect($"tcp://127.0.0.1:{port}");

                zmq.SendBytes(Encoding.ASCII.GetBytes("Hello"), 0, 5);
                var hello = socket.ReceiveFrameString();
                Assert.Equal("Hello", hello);

                socket.SendFrame("Hello");
                var frame = zmq.ReceiveFrame();
                Assert.Equal("Hello", frame.ReadString());
            }
        }

#endif
    }
}