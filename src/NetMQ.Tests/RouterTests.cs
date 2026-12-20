using System;
using Xunit;
using System.Text;
using System.Threading;
using NetMQ.Sockets;

// ReSharper disable AccessToDisposedClosure

namespace NetMQ.Tests
{
    public class RouterTests : IClassFixture<CleanupAfterFixture>
    {
        public RouterTests() => NetMQConfig.Cleanup();

        [Fact]
        public void Mandatory()
        {
            using (var router = new RouterSocket())
            {
                router.Options.RouterMandatory = true;
                int port = router.BindRandomPort("tcp://127.0.0.1");

                using (var dealer = new DealerSocket())
                {
                    dealer.Options.Identity = Encoding.ASCII.GetBytes("1");
                    dealer.Connect($"tcp://127.0.0.1:{port}");

                    dealer.SendFrame("Hello");

                    Assert.Equal("1", router.ReceiveFrameString());
                    Assert.Equal("Hello", router.ReceiveFrameString());
                }

                Thread.Sleep(100);

                Assert.Throws<HostUnreachableException>(() => router.SendMoreFrame("1").SendFrame("Hello"));
            }
        }

        [Fact]
        public void ReceiveReadyDot35Bug()
        {
            // In .NET 3.5, we saw an issue where ReceiveReady would be raised every second despite nothing being received
            using (var server = new RouterSocket())
            {
                server.BindRandomPort("tcp://127.0.0.1");
                server.ReceiveReady += (s, e) => Assert.Fail( "Should not receive");

                Assert.False(server.Poll(TimeSpan.FromMilliseconds(1500)));
            }
        }

        [Fact]
        public void TwoMessagesFromRouterToDealer()
        {
            using (var server = new RouterSocket())
            using (var client = new DealerSocket())
            using (var poller = new NetMQPoller { client })
            {
                var port = server.BindRandomPort("tcp://*");
                client.Connect("tcp://127.0.0.1:" + port);
                var cnt = 0;
                client.ReceiveReady += (sender, e) =>
                {
                    e.Socket.ReceiveMultipartStrings();
                    cnt++;
                    if (cnt == 2)
                    {
                        poller.Stop();
                    }
                };
                byte[] clientId = Encoding.Unicode.GetBytes("ClientId");
                client.Options.Identity = clientId;

                const string request = "GET /\r\n";

                const string response = "HTTP/1.0 200 OK\r\n" +
                        "Content-Type: text/plain\r\n" +
                        "\r\n" +
                        "Hello, World!";

                client.SendFrame(request);

                byte[] serverId = server.ReceiveFrameBytes();
                Assert.Equal(request, server.ReceiveFrameString());

                // two messages in a row, not frames
                server.SendMoreFrame(serverId).SendFrame(response);
                server.SendMoreFrame(serverId).SendFrame(response);

                poller.Run();
            }
        }

        [Fact]
        public void Handover()
        {
            using (var router = new RouterSocket())
            using (var dealer1 = new DealerSocket())
            {
                router.Options.RouterHandover = true;
                router.Bind("inproc://127.0.0.1:5555");
                dealer1.Options.Identity = Encoding.ASCII.GetBytes("ID");
                dealer1.Connect("inproc://127.0.0.1:5555");
                dealer1.SendMoreFrame("Hello").SendFrame("World");

                var identity = router.ReceiveFrameString();
                Assert.Equal("ID", identity);

                using (var dealer2 = new DealerSocket())
                {
                    dealer2.Options.Identity = Encoding.ASCII.GetBytes("ID");
                    dealer2.Connect("inproc://127.0.0.1:5555");

                    // We have new peer which should take over, however we are still reading a message
                    var message = router.ReceiveFrameString();
                    Assert.Equal("Hello", message);
                    message = router.ReceiveFrameString();
                    Assert.Equal("World", message);

                    dealer2.SendMoreFrame("Hello").SendFrame("World");
                    identity = router.ReceiveFrameString();
                    Assert.Equal("ID", identity);

                    message = router.ReceiveFrameString();
                    Assert.Equal("Hello", message);

                    message = router.ReceiveFrameString();
                    Assert.Equal("World", message);
                }
            }
        }

        [Fact]
        public void RoutingKeys() 
        {
            using var router = new RouterSocket("inproc://routing-keys");
            using var dealer = new DealerSocket("inproc://routing-keys");

            dealer.SendRoutingKeys(new RoutingKey(1)).SendFrame("Hello");
            
            var keys = router.ReceiveRoutingKeys();
            var message = router.ReceiveFrameString();

            Assert.Equal("Hello", message);

            router.SendRoutingKeys(keys).SendFrame("World");

            dealer.ReceiveRoutingKeys();
            var reply = dealer.ReceiveFrameString();

            Assert.Equal("World", reply);
        }

        [Fact]
        public void IdlePeersAreReadAgain()
        {
            using (var router = new RouterSocket())
            {
                router.Bind("inproc://idle");
                var dealers = new System.Collections.Generic.List<DealerSocket>();
                for (int i = 0; i < 6; i++)
                {
                    var dealer = new DealerSocket();
                    dealer.Options.Identity = Encoding.ASCII.GetBytes("d" + i);
                    dealer.Connect("inproc://idle");
                    dealers.Add(dealer);
                }

                for (int round = 0; round < 3; round++)
                {
                    // every peer sends, the router reads all, then finds nothing more, which leaves the peers idle
                    foreach (var dealer in dealers)
                        dealer.SendFrame("r" + round);
                    var seen = new System.Collections.Generic.HashSet<string>();
                    for (int i = 0; i < dealers.Count; i++)
                    {
                        string identity = router.ReceiveFrameString();
                        Assert.Equal("r" + round, router.ReceiveFrameString());
                        Assert.True(seen.Add(identity));
                    }
                    Assert.False(router.TryReceiveFrameString(TimeSpan.FromMilliseconds(50), out _));

                    // a peer that leaves must not disturb the others
                    if (round == 1)
                    {
                        dealers[2].Dispose();
                        dealers.RemoveAt(2);
                        Thread.Sleep(100);
                    }
                }

                foreach (var dealer in dealers)
                    dealer.Dispose();
            }
        }
    }
}
