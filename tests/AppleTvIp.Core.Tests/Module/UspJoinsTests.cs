using System.Reflection;
using System.Text.RegularExpressions;
using AppleTvIp.Core.Module;
using Xunit;

namespace AppleTvIp.Core.Tests.Module;

/// <summary>
/// The SIMPL+ module (simplplus/AppleTV-IP.usp) and the bridge must agree on every join id. The
/// .usp declares each id as <c>#DEFINE_CONSTANT J_&lt;Joins name&gt; &lt;value&gt;</c> and uses only
/// those names; this checks the names and values match <see cref="Joins"/>, that each kind of
/// join is used in the right place (digital outputs in OnD, string inputs in atv.Text, ...), and
/// that no join is left unwired.
/// </summary>
public class UspJoinsTests
{
    [Fact]
    public void Usp_declares_every_join_id()
    {
        string root = RepoRoot();
        string usp = File.ReadAllText(Path.Combine(root, "simplplus", "AppleTV-IP.usp"));
        string joinsSource = File.ReadAllText(Path.Combine(root, "src", "AppleTvIp.Core", "Module", "Joins.cs"));

        Assert.Empty(Problems(usp, joinsSource));
    }

    [Fact]
    public void A_join_wired_to_the_wrong_kind_is_reported()
    {
        string root = RepoRoot();
        string usp = File.ReadAllText(Path.Combine(root, "simplplus", "AppleTV-IP.usp"));
        string joinsSource = File.ReadAllText(Path.Combine(root, "src", "AppleTvIp.Core", "Module", "Joins.cs"));

        // A string output id used in the digital output callback compiles in SIMPL+ but is wrong.
        string swapped = usp.Replace("case (J_Connected): { Connected = v; }", "case (J_Status): { Connected = v; }");
        Assert.NotEqual(usp, swapped);
        Assert.Contains(Problems(swapped, joinsSource), p => p.Contains("OnD"));
    }

    [Fact]
    public void A_drifted_value_or_a_bare_number_is_reported()
    {
        string root = RepoRoot();
        string usp = File.ReadAllText(Path.Combine(root, "simplplus", "AppleTV-IP.usp"));
        string joinsSource = File.ReadAllText(Path.Combine(root, "src", "AppleTvIp.Core", "Module", "Joins.cs"));

        string drifted = Regex.Replace(usp, @"#DEFINE_CONSTANT J_InNpNext \d+", "#DEFINE_CONSTANT J_InNpNext 99");
        Assert.NotEqual(usp, drifted);
        Assert.Contains(Problems(drifted, joinsSource), p => p.Contains("J_InNpNext"));

        string bare = usp.Replace("atv.Digital(J_InPair, 1);", "atv.Digital(1, 1);");
        Assert.NotEqual(usp, bare);
        Assert.Contains(Problems(bare, joinsSource), p => p.Contains("bare number"));
    }

    [Fact]
    public void Every_held_key_has_both_a_press_and_a_release_handler()
    {
        string usp = File.ReadAllText(Path.Combine(RepoRoot(), "simplplus", "AppleTV-IP.usp"));
        string[] held =
        {
            "InKeyUp", "InKeyDown", "InKeyLeft", "InKeyRight", "InKeySelect", "InKeyMenu", "InKeyHome",
            "InKeyPlayPause", "InKeyVolumeUp", "InKeyVolumeDown", "InKeyRewind", "InKeyFastForward",
        };
        foreach (string j in held)
        {
            var push = Regex.Match(usp, @"PUSH (\w+) \{ atv\.Digital\(J_" + j + @", 1\); \}");
            Assert.True(push.Success, "no PUSH sends J_" + j);
            string signal = push.Groups[1].Value;
            Assert.Contains("RELEASE " + signal + " { atv.Digital(J_" + j + ", 0); }", usp);
        }
        // Edge inputs send only the rising edge.
        Assert.Equal(held.Length, Regex.Matches(usp, @"RELEASE \w+ \{").Count);
    }

    [Fact]
    public void The_shipped_usp_is_the_source_usp()
    {
        string root = RepoRoot();
        Assert.Equal(
            File.ReadAllBytes(Path.Combine(root, "simplplus", "AppleTV-IP.usp")),
            File.ReadAllBytes(Path.Combine(root, "dist", "AppleTV-IP.usp")));
    }

    // ------------------------------------------------------------------ checks

    private static List<string> Problems(string usp, string joinsSource)
    {
        var problems = new List<string>();

        // 1. #DEFINE_CONSTANT J_* names and values equal the Joins constants.
        var defined = Regex.Matches(usp, @"#DEFINE_CONSTANT\s+J_(\w+)\s+(\d+)")
            .Cast<Match>().ToDictionary(m => m.Groups[1].Value, m => int.Parse(m.Groups[2].Value));
        var joins = typeof(Joins).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral)
            .ToDictionary(f => f.Name, f => Convert.ToInt32(f.GetRawConstantValue()));
        foreach (var kv in joins)
        {
            if (!defined.TryGetValue(kv.Key, out int v)) problems.Add("missing #DEFINE_CONSTANT J_" + kv.Key);
            else if (v != kv.Value) problems.Add("J_" + kv.Key + " is " + v + " in the .usp but " + kv.Value + " in Joins");
        }
        foreach (string name in defined.Keys.Where(n => !joins.ContainsKey(n)))
            problems.Add("J_" + name + " is not a Joins constant");

        // 2. No bare numbers where a join id belongs.
        string body = usp.Substring(usp.IndexOf("AppleTvModule atv;", StringComparison.Ordinal));
        if (Regex.IsMatch(body, @"atv\.(Digital|Analog|Text)\(\s*\d")) problems.Add("a bare number is passed as a join id");
        if (Regex.IsMatch(body, @"case\s*\(\s*\d")) problems.Add("a bare number is used as a case label");

        // 3. Each kind of join is used where that kind belongs, and every join is used.
        var kinds = Kinds(joinsSource);
        string onD = Between(usp, "callback function OnD", "callback function OnA");
        string onA = Between(usp, "callback function OnA", "callback function OnT");
        string onT = Between(usp, "callback function OnT", "// ------------------------------------------------------------------ inputs");
        string inputs = usp.Substring(usp.IndexOf("// ------------------------------------------------------------------ inputs", StringComparison.Ordinal));

        Expect(problems, "OnD", Names(onD, @"case\s*\(\s*J_(\w+)\s*\)"), kinds["digital outputs"]);
        Expect(problems, "OnA", Names(onA, @"case\s*\(\s*J_(\w+)\s*\)"), kinds["analog outputs"]);
        Expect(problems, "OnT", Names(onT, @"J_(\w+)").Where(n => n != "AppSlotCount"), kinds["string outputs"]);
        Expect(problems, "atv.Digital", Names(inputs, @"atv\.Digital\(\s*J_(\w+)"), kinds["digital inputs"]);
        Expect(problems, "atv.Analog", Names(inputs, @"atv\.Analog\(\s*J_(\w+)"), kinds["analog inputs"]);
        Expect(problems, "atv.Text", Names(inputs, @"atv\.Text\(\s*J_(\w+)"), kinds["string inputs"]);
        return problems;
    }

    private static void Expect(List<string> problems, string where, IEnumerable<string> used, ISet<string> expected)
    {
        var set = new HashSet<string>(used);
        foreach (string n in set.Where(n => !expected.Contains(n)))
            problems.Add(where + " uses J_" + n + ", which is not one of its kind");
        foreach (string n in expected.Where(n => !set.Contains(n)))
            problems.Add(where + " never uses J_" + n);
    }

    /// <summary>The Joins constant names in each "// ---- &lt;kind&gt;" section of Joins.cs.</summary>
    private static Dictionary<string, ISet<string>> Kinds(string joinsSource)
    {
        var result = new Dictionary<string, ISet<string>>();
        ISet<string> current = null;
        foreach (string line in joinsSource.Split('\n'))
        {
            var header = Regex.Match(line, @"//\s*-+\s*(digital|analog|string) (inputs|outputs)");
            if (header.Success)
            {
                current = new HashSet<string>();
                result[header.Groups[1].Value + " " + header.Groups[2].Value] = current;
                continue;
            }
            var constant = Regex.Match(line, @"public const \w+ (\w+) =");
            if (constant.Success && current != null) current.Add(constant.Groups[1].Value);
        }
        return result;
    }

    private static IEnumerable<string> Names(string text, string pattern) =>
        Regex.Matches(text, pattern).Cast<Match>().Select(m => m.Groups[1].Value);

    private static string Between(string text, string start, string end)
    {
        int a = text.IndexOf(start, StringComparison.Ordinal);
        int b = text.IndexOf(end, a + 1, StringComparison.Ordinal);
        Assert.True(a >= 0 && b > a, "section not found: " + start);
        return text.Substring(a, b - a);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AppleTvIp.sln"))) dir = dir.Parent;
        Assert.True(dir != null, "AppleTvIp.sln not found above " + AppContext.BaseDirectory);
        return dir.FullName;
    }
}
