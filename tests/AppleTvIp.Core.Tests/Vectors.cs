using System.Text.Json;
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
}
