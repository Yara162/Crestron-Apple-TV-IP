using System.Text.Json;
using System.Globalization;
using AppleTvIp.Core.Codec;
using AppleTvIp.Core.Util;

namespace AppleTvIp.Core.Tests;

/// <summary>Test data exported from the Q-SYS repo by tools/export_vectors.lua.</summary>
internal static class Vectors
{
    public static JsonElement[] Load(string name)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "vectors", name + ".json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.EnumerateArray().Select(e => e.Clone()).ToArray();
    }

    public static byte[] Bytes(JsonElement e, string property) => Hex.Decode(e.GetProperty(property).GetString()!);

    /// <summary>The tagged JSON form written by tools/export_vectors.lua, as an OPACK value.</summary>
    public static object OpackValue(JsonElement t)
    {
        var p = t.EnumerateObject().First();
        switch (p.Name)
        {
            case "null": return OpackNull.Value;
            case "bool": return p.Value.GetBoolean();
            case "int": return long.Parse(p.Value.GetString()!, CultureInfo.InvariantCulture);
            case "sized":
                return new OpackSized(long.Parse(p.Value.GetString()!, CultureInfo.InvariantCulture), t.GetProperty("size").GetInt32());
            case "float": return p.Value.GetDouble();
            case "str": return p.Value.GetString()!;
            case "bytes": return Hex.Decode(p.Value.GetString()!);
            case "uuid": return new OpackUuid(Hex.Decode(p.Value.GetString()!));
            case "array":
                var a = new OpackArray();
                foreach (var x in p.Value.EnumerateArray()) a.Add(OpackValue(x));
                return a;
            case "dict":
                var d = new OpackDict();
                foreach (var kv in p.Value.EnumerateArray()) d.Add(OpackValue(kv[0]), OpackValue(kv[1]));
                return d;
            default: throw new InvalidDataException("unknown tag " + p.Name);
        }
    }
}
