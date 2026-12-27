using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Content.FerriteUi;

/// <summary>One ScriptParseTree object of a loaded zone set: its asset name, the zone that defines it and its pristine bytes.</summary>
/// <param name="AssetName">The asset name (<c>maps/mp/gametypes/_globallogic.gsc</c>).</param>
/// <param name="DefiningZone">The zone that owns the live entry.</param>
/// <param name="Bytes">The <c>GSC_OBJ</c> bytes exactly as the zone carries them (<c>buffer[len]</c>).</param>
public sealed record GscInstallScript(string AssetName, string DefiningZone, byte[] Bytes);

/// <summary>
/// Reads the ScriptParseTree objects out of a loaded <see cref="XAssetDatabase"/> for tools outside this assembly (the
/// editor's script import). The database's memory and the Layout tables are internal to T6Content, so this is the one
/// public door; it needs no Ferrite runtime.
/// </summary>
public static class GscInstallScripts
{
    /// <summary>Every live ScriptParseTree of <paramref name="database"/> with a buffer, in ordinal name order.</summary>
    /// <param name="database">A database with the wanted zones loaded.</param>
    public static IReadOnlyList<GscInstallScript> Read(XAssetDatabase database)
    {
        ArgumentNullException.ThrowIfNull(database);
        var scripts = new List<GscInstallScript>();
        foreach (XAssetEntry entry in database.AssetsOfType(XAssetType.ScriptParseTree).OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            int len = database.Memory.I32(entry.Header + L.ScriptParseTree.len);
            uint buffer = database.Memory.U32(entry.Header + L.ScriptParseTree.buffer);
            if (buffer == 0 || len <= 0)
                continue;
            scripts.Add(new GscInstallScript(entry.Name, entry.DefiningZone ?? "", database.Memory.Span(buffer, len).ToArray()));
        }
        return scripts;
    }
}

/// <summary>
/// The pinned NOT RETAIL stand-in objects (the reconstructed multiplayer and zombies <c>_globallogic</c>). GscScriptMemory is
/// internal to this assembly, so this is the one public door to its pinned hashes for the editor's importers.
/// </summary>
public static class GscStandinScripts
{
    /// <summary>The hex SHA-256 of the multiplayer stand-in <c>_globallogic</c> object.</summary>
    public static string MultiplayerSha256 => GscScriptMemory.StandinSha256;
    /// <summary>The hex SHA-256 of the zombies stand-in <c>_globallogic</c> object.</summary>
    public static string ZombiesSha256 => GscScriptMemory.ZombiesStandinSha256;

    /// <summary>True when <paramref name="sha256Hex"/> is one of the pinned stand-ins (case-insensitive).</summary>
    /// <param name="sha256Hex">The hex SHA-256 of a GSC_OBJ.</param>
    public static bool IsStandin(string sha256Hex) =>
        string.Equals(sha256Hex, MultiplayerSha256, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(sha256Hex, ZombiesSha256, StringComparison.OrdinalIgnoreCase);
}
