using System.Text;
using T6.Content;
using T6.Content.Loader;
using T6.Content.Ui;

namespace T6.Game;

// G-B14a evidence: every `vision/*.vision` rawfile of the loaded zones with its text (the files T6ClientVisionSets.TryLoad
// reads through vision/<name>.vision, falling back to vision/default.vision, t6mp 007d8660). On a zm_ map the zones are those of
// t6zm's Com_LoadLevelFastFiles batch with the gamemode group zsurvival, read into a database of the suite's own (the
// rig's Multiplayer database does not carry the Zombies group); the rig stays untouched. The naked vision name the Town
// match reaches is a server configstring (CS_VISIONSET_NAKED 0x424, set by visionsetnaked, Server/GVisionSet.cs): it needs a
// running match, so Tests/Flow/zm_town_vision.txt logs it. T6_VISION_DUMP names a directory to write each file into.
//   BlackOps2CSharpTests hud <install> zm_transit vision-dump
internal static class T6ClientVisionDumpTests
{
    [HudSuite("vision-dump")]
    static void VisionDump(T6HudRig rig)
    {
        XAssetDatabase database = rig.Game.Database;
        LoadedZone rigZone = database.LevelZone!;
        string map = Path.GetFileNameWithoutExtension(((XAssetEntry[])[.. rigZone.OfType(XAssetType.ClipMapPvs), .. rigZone.OfType(XAssetType.ClipMap)])[0].Name);
        XAssetDatabase? zombiesDatabase = null;
        T6UiAssets assets = rig.ClientEngine.Assets ?? throw new InvalidOperationException("The rig has no UI asset owner.");
        try
        {
            if (map.StartsWith("zm_", StringComparison.Ordinal))
            {
                zombiesDatabase = new XAssetDatabase(database.InstallRoot, database.Language, T6ModeProfile.Zombies);
                zombiesDatabase.ConfigureClientSoundAssetRegistration(false);
                zombiesDatabase.LoadMpResidentZones();
                zombiesDatabase.LoadZombiesLevelFastFiles(map, "zsurvival");
                database = zombiesDatabase;
                assets = new T6UiAssets(zombiesDatabase);
            }
            string? directory = Environment.GetEnvironmentVariable("T6_VISION_DUMP");
            if (directory is { Length: > 0 }) Directory.CreateDirectory(directory);
            var files = assets.RawFiles.Where(f => f.Name.StartsWith("vision/", StringComparison.OrdinalIgnoreCase) &&
                f.Name.EndsWith(".vision", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f.Name, StringComparer.Ordinal).ToList();
            Console.WriteLine($"vision-dump: map {map} ({(zombiesDatabase is null ? "multiplayer rig database" : "Zombies database, group zsurvival")}), {files.Count} vision rawfiles");
            foreach (var file in files)
            {
                byte[] bytes = file.Bytes;
                string text = Encoding.Latin1.GetString(bytes);
                Console.WriteLine($"vision file {file.Name} ({bytes.Length} bytes):");
                foreach (string line in text.Split('\n'))
                    if (line.TrimEnd('\r', '\0').Length != 0) Console.WriteLine("  " + line.TrimEnd('\r', '\0'));
                if (directory is { Length: > 0 })
                    File.WriteAllBytes(Path.Combine(directory, file.Name["vision/".Length..]), bytes);
            }
            // The default file is what an absent named set falls back to (TryLoad).
            rig.Check(files.Count > 0, $"{map}: the loaded zones carry vision/*.vision rawfiles");
            rig.Check(files.Any(f => f.Name.Equals("vision/default.vision", StringComparison.OrdinalIgnoreCase)),
                $"{map}: vision/default.vision (the fallback of an absent set) is in the loaded zones");
        }
        finally { zombiesDatabase?.Dispose(); }
    }
}
