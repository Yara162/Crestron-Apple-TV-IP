using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using AppleTvIp.Core.Crypto;
using AppleTvIp.Core.Util;
using Crestron.SimplSharp;
using Crestron.SimplSharpPro;
using IPAddress = System.Net.IPAddress;
using IPEndPoint = System.Net.IPEndPoint;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace AppleTvIp.Spike
{
    /// <summary>
    /// Throwaway RMC4 check (Phase 0). Console command "atvspike &lt;apple-tv-ip&gt;" runs seven
    /// checks on a worker thread and prints one PASS/FAIL line each, with milliseconds.
    /// </summary>
    public class ControlSystem : CrestronControlSystem
    {
        public ControlSystem() : base() { }

        public override void InitializeSystem()
        {
            CrestronConsole.AddNewConsoleCommand(Run, "atvspike", "Apple TV IP spike: atvspike <apple-tv-ip>",
                ConsoleAccessLevelEnum.AccessOperator);
        }

        private static void Print(string line) => CrestronConsole.PrintLine("atvspike: " + line);

        private static void Run(string args)
        {
            string ip = (args ?? "").Trim();
            Task.Run(() =>
            {
                Print("start, Apple TV " + (ip.Length > 0 ? ip : "(none given)"));
                Check("1 ChaCha20-Poly1305 RFC 8439", ChaCha);
                Check("2 X25519 RFC 7748 6.1", X25519Check);
                Check("3 Ed25519 RFC 8032 test 1", Ed25519Check);
                Check("4 SRP srptools transcript 1", SrpCheck);
                int mdnsPort = 0;
                Check("6 mDNS _companion-link._tcp", () => Mdns(out mdnsPort));
                Check("5 TCP connect " + ip + ":49153", () => Tcp(ip, 49153));
                if (mdnsPort != 0 && mdnsPort != 49153) Check("5b TCP connect " + ip + ":" + mdnsPort, () => Tcp(ip, mdnsPort));
                Check("7 file under /user/", Files);
                Print("done");
            });
        }

        private static void Check(string name, Func<string> check)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                string detail = check();
                Print("PASS " + name + " (" + sw.ElapsedMilliseconds + " ms) " + detail);
            }
            catch (Exception e)
            {
                Print("FAIL " + name + " (" + sw.ElapsedMilliseconds + " ms) " + e.GetType().Name + ": " + e.Message);
            }
        }

        private static void Expect(byte[] expected, byte[] actual)
        {
            if (!expected.SequenceEqual(actual)) throw new Exception("got " + Hex.Encode(actual));
        }

        private static string ChaCha()
        {
            var key = Hex.Decode("808182838485868788898a8b8c8d8e8f909192939495969798999a9b9c9d9e9f");
            var nonce = Hex.Decode("070000004041424344454647");
            var aad = Hex.Decode("50515253c0c1c2c3c4c5c6c7");
            var plain = Encoding.ASCII.GetBytes("Ladies and Gentlemen of the class of '99: If I could offer you only one tip for the future, sunscreen would be it.");
            Expect(Hex.Decode(
                "d31a8d34648e60db7b86afbc53ef7ec2a4aded51296e08fea9e2b5a736ee62d6" +
                "3dbea45e8ca9671282fafb69da92728b1a71de0a9e060b2905d6a5b67ecd3b36" +
                "92ddbd7f2d778b8c9803aee328091b58fab324e4fad675945585808b4831d7bc" +
                "3ff4def08e4b7a9de576d26586cec64b61161ae10b594f09e26a7e902ecbd0600691"),
                Aead.Seal(key, nonce, plain, aad));
            return "";
        }

        private static string X25519Check()
        {
            Expect(Hex.Decode("4a5d9d5ba4ce2de1728e3bf480350f25e07e21c947d19e3376f09b3c1e161742"),
                X25519.SharedSecret(Hex.Decode("77076d0a7318a57d3c16c17251b26645df4c2f87ebc0992ab177fba51db92c2a"),
                    Hex.Decode("de9edb7d7b7dc1b4d35b61c2ece435373f8343c85b78674dadfc7e146f882b4f")));
            return "";
        }

        private static string Ed25519Check()
        {
            var seed = Hex.Decode("9d61b19deffd5a60ba844af492ec2cc44449c5697b326919703bac031cae7f60");
            var pub = Hex.Decode("d75a980182b10ab7d54bfed3c964073a0ee172f3daa62325af021a68f707511a");
            var sig = Ed25519.Sign(seed, new byte[0]);
            Expect(Hex.Decode("e5564300c360ac729086e2cc806e828a84877f1eb8e5d974d873e065224901555fb8821590a33bacc61e39701cf9b46bd25bf5f0595bbe24655141438e7a100b"), sig);
            if (!Ed25519.Verify(pub, new byte[0], sig)) throw new Exception("verify failed");
            return "";
        }

        private static string SrpCheck()
        {
            var c = new SrpClient("Pair-Setup", "1234", Hex.Decode("82974631a052c792df32f259a9a9642110c393fc7873528c26b3371cd9b17a3b"));
            var m1 = c.Process(Hex.Decode(
            "bff20e9d9d51805053716a9feb8f1ff25c31bcc5e2942f00451606c4501620368996af6548d34b14b86bb8b699ef1333" +
            "4d33f614bf07d7f22f63e25f8321d750d15218c58c04513323f9865470b80bb6007540b58730e1cbb3ea067eb8e482d0" +
            "315a6d706108de6ff1d38cdb9f70702e1f567697a4710ddb15e3f945b67646c66eb99e9fda9c60f84f97776c01a46577" +
            "07a52516635deca300bece478be649135ca19a13fe06c6f58cb7e2aa0bab2149c5455582f1c1942c23d1b949a20f4997" +
            "e7756b2da8c05bf50baea9b474c9d498c92e22f10788f69fed87a494be884e35ae78cf8a8bc936d514facc444acc67a1" +
            "af7249279c9957b4ae60f4383b622863fe0f3f280d7c6863d4e9bcb5aac78f1a0365b8d42019e47b3c1857c497993b6c" +
            "8662d86da6d605a8e25b6b93663bc2b1de64ae119d06f8618d8cc22197c66961598d9e92a1c94374ea3f09b0deb5c2e1" +
            "cf23d84d2141b2b807d7c794b221f01ca61153096a3f70693c26d64a9747f6c0bda0ee569480af77d4189f526cc18ef9"), Hex.Decode("7c6728f60f38999dd87fd04f6c524716"));
            Expect(Hex.Decode("b1c2f7d5caaedf608bd7096e7ffaef6d9563f6e586567e799d55c419e84d9c52a4c60e966d2d5e47d9fc4c42998eb03b7baee3584f10f0bb25716c1f19bf1ece"), m1);
            return "";
        }

        private static string Tcp(string ip, int port)
        {
            if (ip.Length == 0) throw new Exception("no Apple TV IP given");
            using (var client = new TcpClient())
            {
                var connect = client.ConnectAsync(IPAddress.Parse(ip), port);
                if (!connect.Wait(3000)) throw new Exception("timed out");
                return "connected";
            }
        }

        private static string Mdns(out int companionPort)
        {
            companionPort = 0;
            // tests/vectors/mdns.json "query", with the QU (unicast response) bit set on the class.
            var query = Hex.Decode("1234000000010000000000000f5f636f6d70616e696f6e2d6c696e6b045f746370056c6f63616c00000c8001");
            int replies = 0;
            bool named = false;
            using (var udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0)))
            {
                udp.Send(query, query.Length, new IPEndPoint(IPAddress.Parse("224.0.0.251"), 5353));
                var until = DateTime.UtcNow.AddSeconds(3);
                while (DateTime.UtcNow < until)
                {
                    var receive = udp.ReceiveAsync();
                    if (!receive.Wait(until - DateTime.UtcNow)) break;
                    replies++;
                    var text = Encoding.ASCII.GetString(receive.Result.Buffer);
                    if (text.Contains("_companion-link")) named = true;
                    int port = SrvPort(receive.Result.Buffer);
                    if (port != 0) companionPort = port;
                }
            }
            if (replies == 0) throw new Exception("no replies in 3 s");
            return replies + " replies, companion named: " + named + ", SRV port: " + companionPort;
        }

        // First SRV record's port, found by scanning for type 33 class 1 (good enough for a spike).
        private static int SrvPort(byte[] b)
        {
            for (int i = 0; i + 16 < b.Length; i++)
                if (b[i] == 0 && b[i + 1] == 33 && b[i + 2] == 0 && (b[i + 3] & 0x7F) == 1)
                    return (b[i + 14] << 8) | b[i + 15];
            return 0;
        }

        private static string Files()
        {
            string root = Crestron.SimplSharp.CrestronIO.Directory.GetApplicationRootDirectory();
            string dir = Path.Combine(root, "user", "AppleTV-IP");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "spike.txt");
            string text = "spike " + DateTime.UtcNow.ToString("o");
            File.WriteAllText(path, text);
            if (File.ReadAllText(path) != text) throw new Exception("read back differs");
            return path;
        }
    }
}
