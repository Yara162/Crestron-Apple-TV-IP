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
                Check("4 SRP srptools transcripts", SrpCheck);
                Check("4b HKDF-SHA512 pyatv hkdf_expand", HkdfCheck);
                Check("4c SRP ModPow System vs BouncyCastle", SrpModPowCheck);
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

        // tests/vectors/srp.json: pin, a, salt, B, M1 (includes leading-zero A and S cases)
        private static readonly string[][] SrpTranscripts =
        {
            new[] { "1234", "82974631a052c792df32f259a9a9642110c393fc7873528c26b3371cd9b17a3b", "7c6728f60f38999dd87fd04f6c524716", "bff20e9d9d51805053716a9feb8f1ff25c31bcc5e2942f00451606c4501620368996af6548d34b14b86bb8b699ef13334d33f614bf07d7f22f63e25f8321d750d15218c58c04513323f9865470b80bb6007540b58730e1cbb3ea067eb8e482d0315a6d706108de6ff1d38cdb9f70702e1f567697a4710ddb15e3f945b67646c66eb99e9fda9c60f84f97776c01a4657707a52516635deca300bece478be649135ca19a13fe06c6f58cb7e2aa0bab2149c5455582f1c1942c23d1b949a20f4997e7756b2da8c05bf50baea9b474c9d498c92e22f10788f69fed87a494be884e35ae78cf8a8bc936d514facc444acc67a1af7249279c9957b4ae60f4383b622863fe0f3f280d7c6863d4e9bcb5aac78f1a0365b8d42019e47b3c1857c497993b6c8662d86da6d605a8e25b6b93663bc2b1de64ae119d06f8618d8cc22197c66961598d9e92a1c94374ea3f09b0deb5c2e1cf23d84d2141b2b807d7c794b221f01ca61153096a3f70693c26d64a9747f6c0bda0ee569480af77d4189f526cc18ef9", "b1c2f7d5caaedf608bd7096e7ffaef6d9563f6e586567e799d55c419e84d9c52a4c60e966d2d5e47d9fc4c42998eb03b7baee3584f10f0bb25716c1f19bf1ece" },
            new[] { "1234", "3a9cee89066d896519c0e6bbf30ce8439b50398df345828fc05a09e58ebf45e3", "2a84703b5cfd6f3e7de577ccd051f4d2", "694ad4a3f2bd613b1fbdc6cb533a646922d9aaa0218c3c075ab3770e17d2ba35c87389935656b034ac534d40f95e3da274e254ac631154aebbeb3cd220ac7f541a3bfa5bf6841e637ddc59331aa047a4255cc4e286c1fbb7434d71f2d82058f641afd74589f86f828a21199e98988c943f3d1a0973f5181ac22ff4a2160156cf086a5da3d8ab18baa76a77c52709a981b004b986bad5290355d5c1a649f9a8b101f2409932590e7d9f6bb05a2b800843da5ef001b63c1f802bc6a4a0f330ff6e94e72d5964972c9938f61b3035fd02af8066601e3dedfeec78ccb7b8158527e7577f6eb2ebcacb3b18683826beeb9ef73527c114873519c98ee5229b5accaac189d674e9dd4d6bc84bb7af17a6e86dbff06ab038999bf8cf2b50620e1f64109d420da23dafd3ec9841f38de0e6fb7d55f5649bb5aa619ae66cbfc6da46d8f45865f8209f78b762b16897068a2a9c295f5fd457af83ef52f7010d13ef2031bb1c109c37876397bfeb76c741a1e9bbd1b5aff079735eca4b0d4526d7c4ec67bda4", "3c2b91f1c5a2fdf48d43540dcd5e4244c67e272902817fbb345dacc15812a4400ccf6c3168f03a4e41046af2d8ac5b84bfbc315c6a8b0adb400113102fee02d9" },
            new[] { "1234", "70989f37e08db32ba2ef333fb424d92fc1b57a62d5eaf8a033413e8fdde03439", "61b16fed9839d3f4f56ffe99f98b3b85", "3334531c92df77440a8e1702fcfc5bce2b1358e6642ad380a6f55e625945b74065f0e17da00803a0085260547666886942c937106d8c59c809c59ba408517652b95d344a76d1a0eeee4393ae3f086eae8a30c82681b7126ffa5371604fc38b23448af6f0a220bd514f57a2e2a34118493aa4e1320166fcdb7e95529434004f23ca121fb03f38843e6278e88a30de9fc9f06d6cd385c5a078137d18d9c90599ebd7e0cd03adc5edea9105f2ebc1a33957e3f1308d70bd614035729ec44f0139698b535ce98fdfa02e36794ec07d96c168cf6d7cbcfb10334c71f94c74bb1a8880837de20c2931a09a9d1772a84c5b425801876d206097d899b6a23a0cf4ca52c0256805c662a4405be80c403be5f0d953845ae685a012daa979b18adf922c37b8c9813eb3a43c726cb8cf8a108a5863229948b71bd89910f066e0bb256de2e0d0b90f3fb81da0d8233a8b1ce4ab6bc4b649a40c071b91e294ced03426d9849d77a3942c99751a7e82fb8098e92a36db7139bb35477572be6c22d9ff987c9d916e", "8c3b5b534ffe28cca82da3c86da1334c0a64f620d6cc9417926e7c04a5b9e6b92257876f7fd476dab2b1b327e7ac7d674611869a15935e1126d65c8744c7c6b6" },
            new[] { "9876", "358a725080cff0dd581f5b81c36d83dc46adea614b9b7739c2dcff72fe15c834", "89a29eed97ec365fa0a98828335ca9b8", "9f62d950b5c6905a857e82461137704228bb03f1a2d26b33027406f7554a63fd2bfd9bf9e1a2a6a5e6636ed20d9924fe6ccc31738d86c4894ed181aa2dedbf6c0036bb386339c2df61f73b904298f71e7f4f7fb4c3aa00a2223831c00e49afecdf4632814b6c9e47e22919cfb8ec7a42acc65350db2858b8bee0636c7581d739aa95c05413686263d0728faa88a25f2960e63ac08f8275715888df03ec1536fc1aeb718e650bdcd1ff617d363916e551bff253a2da535ab893866bc65e5f08134826223bf03a9b09b8024c842256adefa320567d75fd4ded2133a4ddad5ce46d7e692c7098225e18ddf22ae1ec319acee737b98169170cd5469f8c4b89036494ddcd72869ead1cd300563a127afc61c8072a546943f5cc997c4da9286e8363f571807c5b17c578dc22c9b385d7386468e955c1f5f46b8b3a8be6b39748cf5fb7fdf5848273ce99e426d58b508531c092b43f0e23675bfe5966ecfdcf694c798e7caf35832dbd923f04d0ed41bd8a3d80ddb2f0d5154aba535c1cbbfe5422aab5", "9060aeb32f12b73303604cca90ff5fb7147b638b7836ea94321d57d6a9be8999c1ae7b7ede1c3ab514b962cab72e1224d331a31e611d4cc2b4ce0a192b2a0a2a" },
            new[] { "1234", "034cba4f0b419f9365cb32dea3f856c85a5c7aa88fb710e462f67eb0c3fb3fc8", "5dbcccc0bd310a4723d1aa018c2abc11", "96993dcca16d84577644f60a622ade8a490fb5e11467fd75d17b815f0a6fdfbdb55a8fb56970585ab50788073a037f1370020e3e5ccb496ce500db1bdf33ee6c4ab8e633c15f205222918f4cfb51d69985e96657e9114fce14552f5166d2120ac662c61c812e28332398fff97f2c23863661fa0e5b92e218a4e7424f7e276039a47f6fe80bb7ae8eb4415b75a9f5a55f16c0388e3178710804e6ed62be0f09657bcfde5690e70aeafd6cd437793622d28b07260b9c6ecd7f038cbecb18236ff4c2dfe2d20aaecea081789f9425b0f11c013a2da6b24de85394027d488f4865a23af932ae6d9968ae8857f462f760adf24b635265ff66320f926ae83c8546d79670ad4f37f4672cc4cbafb6430adaf64bd63ad3fe974627db4271702f07edb29841cceead98a26c9177178e160a484f492a011aa087e0e57838f97762a2403a57f71fe5863012e5e093a947fb7aa2ced6aee5740b514f4f9d52bb62c6623d3f3f0447a8f0c8ff3dfc45c5658f3f06ed29fbd6a3789cc01342d6c6f8253e66966c", "2fe1a12a4941ca986a90c52963e702011bb1e70187511379af98f5b6328c89e731a8e057db1f24c194ad48e666df001a28fbd70b314495d9a9b725839fa0c8fd" },
            new[] { "1234", "9aba9335264d45bfb88b5f5349e3ee3463aa816092a6cec44b547abff671e96e", "53e2d07ef0d0c6fed46f741a957511c6", "78f1c0a26da92bd6c34121664bd6a24f2a968e59f664a5f8c4e0e7f4c5f46228b3ac672fa80426a79000296932229954bb634111a0e709c27194c3698af0eb84f97117098baef1c7c28346ebaa3663eeb51fc9ed47e07fea7c8bb0da4663b541c0ff1a16667fb9318d69afc02989b2bc07e880f6a88e857d459ca8342a444b148ff37b9409dfb07ba3d56a96b8d591634568ba001471ae5bf3a4b6fedfd9d5ea49e48713cf43804bde59f8ee8124bee5bb970da3ad5f83f6cce1af94bc619518ab88f3d95a6522e092abf5a78411759476fbb6df0b2738fce56feb67101eb1ca685733c239793c4f9c4fcacd26e92ea3570df45fda95268ff7224d50d5fcd0663aa4909a223be9f2110dd98b9d1c5c78ee70f7252bd8062d8f7c732ea39ea72998354e4ea549f4ee698b59012d02c4a3de2016ecb47383bab9457f570073c541a9b4f38a40c50ae61f1116b4fd4967c91eaa176b708719edac63ccf19aa847daa4eb34fd8970841b78a57bf331aea2b272e7b3a6b2fe426aaedba342766c2a6f", "634cb58211768f0b8b5d2abc27a5a89cc05727f8345dc74f80fdc940b70ca7877590a724fe0cb3f55b7dc79ad8fd281e61ec76cdd5c92b5fda57d004e1bcac38" }
        };

        private static string SrpCheck()
        {
            long slowest = 0;
            foreach (var t in SrpTranscripts)
            {
                var sw = Stopwatch.StartNew();
                var c = new SrpClient("Pair-Setup", t[0], Hex.Decode(t[1]));
                Expect(Hex.Decode(t[4]), c.Process(Hex.Decode(t[3]), Hex.Decode(t[2])));
                slowest = Math.Max(slowest, sw.ElapsedMilliseconds);
            }
            return SrpTranscripts.Length + " transcripts, slowest " + slowest + " ms";
        }

        // One transcript under each ModPowKind; the same M1 is required from both.
        private static string SrpModPowCheck()
        {
            var t = SrpTranscripts[0];
            long system = 0, bouncy = 0;
            foreach (var kind in new[] { ModPowKind.System, ModPowKind.BouncyCastle })
            {
                var sw = Stopwatch.StartNew();
                var c = new SrpClient("Pair-Setup", t[0], Hex.Decode(t[1]), kind);
                Expect(Hex.Decode(t[4]), c.Process(Hex.Decode(t[3]), Hex.Decode(t[2])));
                if (kind == ModPowKind.System) system = sw.ElapsedMilliseconds; else bouncy = sw.ElapsedMilliseconds;
            }
            return "System " + system + " ms, BouncyCastle " + bouncy + " ms";
        }

        // tests/vectors/hkdf.json, first pyatv hkdf_expand vector: runs on the platform's HMACSHA512.
        private static string HkdfCheck()
        {
            Expect(Hex.Decode("f4bebf1f7df4858a195437b2d801be8bb8660792c1fae9970f06eb23c0d2da2a"),
                Hkdf.Key(Hex.Decode("506169722d53657475702d456e63727970742d53616c74"), Hex.Decode("506169722d53657475702d456e63727970742d496e666f"), Hex.Decode("27afb02d670b4faa2957c71c4d7a8e45fe04b438d9e0d0095aebcbbf032bd69b")));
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
                    TimeSpan left = until - DateTime.UtcNow;
                    if (left <= TimeSpan.Zero || !receive.Wait(left)) break;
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
