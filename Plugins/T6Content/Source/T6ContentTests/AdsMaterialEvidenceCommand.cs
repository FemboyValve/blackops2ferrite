using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using T6.Content.Gsc;
using T6.Content.Loader;
using T6.Content.Ui;

// Authored CLIENT evidence only. Does not execute scripts or invent material-map defaults.
internal static class AdsMaterialEvidenceCommand
{
    public static int Run(string[] args)
    {
        if (args.Length != 3) throw new ArgumentException("ads-material-evidence <install> <map> <dump-dir>");
        using var db = new XAssetDatabase(args[0], TestInstall.Language(args[0]));
        db.LoadMpResidentZones();
        db.LoadMpLevel(args[1]);
        Directory.CreateDirectory(args[2]);
        var options = new JsonSerializerOptions { WriteIndented = true };
        var assets = new T6UiAssets(db);
        var scripts = new List<object>();
        var clientScripts = new List<object>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in db.AssetsOfType(XAssetType.ScriptParseTree).Where(e => e.Name.EndsWith(".csc", StringComparison.OrdinalIgnoreCase)))
        {
            uint buffer = db.Memory.U32(entry.Header + L.ScriptParseTree.buffer);
            int length = db.Memory.I32(entry.Header + L.ScriptParseTree.len);
            if (buffer == 0 || length <= 0) continue;
            byte[] bytes = db.Memory.Span(buffer, length).ToArray();
            var obj = GscObj.Parse(bytes);
            string key = Key(entry.Name);
            File.WriteAllBytes(Path.Combine(args[2], key + ".csc"), bytes);
            clientScripts.Add(new { entry.Name, File = key + ".csc", Sha256 = Hash(bytes), obj.Header,
                obj.Includes, obj.Exports, obj.Imports });
            var calls = obj.Imports.Where(i => i.Name == "map_material").ToArray();
            if (calls.Length == 0) continue;
            // Preserve all literal strings and their reference positions. Call argument decoding is a separate gate.
            var strings = new List<object>();
            uint table = obj.Header.StringTableFixupOffset;
            for (int i = 0; i < obj.Header.StringTableFixupCount; ++i)
            {
                int pos = checked((int)table);
                ushort offset = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(pos, 2));
                int count = bytes[pos + 2];
                int end = Array.IndexOf(bytes, (byte)0, offset);
                if (end < 0) throw new InvalidDataException("unterminated script string");
                string value = Encoding.Latin1.GetString(bytes, offset, end - offset);
                names.Add(value);
                var references = new uint[count];
                for (int r = 0; r < count; ++r) references[r] = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(pos + 4 + r * 4, 4));
                strings.Add(new { offset, value, references });
                table += (uint)(4 + count * 4);
            }
            scripts.Add(new { entry.Name, File = key + ".csc", Sha256 = Hash(bytes), obj.Header, obj.Includes, obj.Exports,
                Calls = calls.Select(c => new { c.Name, c.Namespace, c.ParamCount, c.Flags, Sites = c.Addresses.Select(a => new {
                    Address = a, Export = obj.Exports.Where(e => e.Address <= a).OrderByDescending(e => e.Address).FirstOrDefault().Name,
                    ContextStart = Math.Max(0, (int)a - 48), Context = Convert.ToHexString(bytes.AsSpan(Math.Max(0, (int)a - 48), Math.Min(80, bytes.Length - Math.Max(0, (int)a - 48)))) }) }), Strings = strings });
        }
        File.WriteAllText(Path.Combine(args[2], "client-map-material.json"), JsonSerializer.Serialize(scripts, options));
        File.WriteAllText(Path.Combine(args[2], "client-script-closure.json"), JsonSerializer.Serialize(clientScripts, options));
        int materials = 0;
        foreach (var entry in db.AssetsOfType(XAssetType.Material).OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            var material = assets.MaterialAt(entry.Header);
            if (!material.HasTechnique(2)) continue;
            // Include every material literally named by a genuine map_material caller as well as scope/ADS candidates.
            if (!names.Contains(material.Name) && !new[] { "scope", "ads", "reticle", "overlay" }.Any(s => material.Name.Contains(s, StringComparison.OrdinalIgnoreCase))) continue;
            var technique = material.Technique(2)!;
            string key = Key(material.Name);
            var passes = new List<object>();
            foreach (var pass in technique.Passes)
            {
                byte[] vs = material.VertexShaderProgram(2, pass.Index) ?? throw new InvalidDataException($"{material.Name}: missing VS");
                byte[] ps = material.PixelShaderProgram(2, pass.Index) ?? throw new InvalidDataException($"{material.Name}: missing PS");
                string stem = key + "." + pass.Index;
                File.WriteAllBytes(Path.Combine(args[2], stem + ".vs.dxbc"), vs);
                File.WriteAllBytes(Path.Combine(args[2], stem + ".ps.dxbc"), ps);
                passes.Add(new { pass.Index, pass.VertexShader, pass.PixelShader, pass.LoadBits0, pass.LoadBits1,
                    VertexFile = stem + ".vs.dxbc", PixelFile = stem + ".ps.dxbc", VertexSha256 = Hash(vs), PixelSha256 = Hash(ps),
                    pass.DynamicArguments, pass.StableArguments, Arguments = material.RawArguments(2, pass.Index)!.Select(a => new { Type = a.Type.ToString(), a.Location, a.Size, a.Buffer, a.Value, a.Literal }) });
            }
            File.WriteAllText(Path.Combine(args[2], key + ".json"), JsonSerializer.Serialize(new { entry.Name, material.TechniqueSetName,
                Technique = 2, TechniqueName = technique.Name, material.Textures, material.Constants, Passes = passes }, options));
            Console.WriteLine($"{key} {material.Name} {technique.Passes.Count} passes");
            ++materials;
        }
        Console.WriteLine($"{scripts.Count} client scripts with map_material; {materials} authored UI materials");
        return materials > 0 ? 0 : 1;
    }
    static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    static string Key(string name) => Hash(Encoding.UTF8.GetBytes(name))[..16];
}
