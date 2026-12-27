using System.Buffers.Binary;
using System.Security.Cryptography;
using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("script-asset-discovery")]
    static void ScriptAssetDiscovery(T6HudRig rig)
    {
        string? source = T6ScriptAssetDiscovery.StandinRoot(null, null,
            typeof(T6ServerGame).Assembly.Location, AppContext.BaseDirectory);
        if (source is null) throw new FileNotFoundException("Pinned project-local _globallogic fixture is required.");
        string Asset(string root) => Path.Combine(root, GscScriptMemory.StandinAssetName.Replace('/', Path.DirectorySeparatorChar));
        byte[] bytes = File.ReadAllBytes(Asset(source));
        GscScriptMemory.ValidateStandinIdentity(bytes);
        rig.Check(Convert.ToHexStringLower(SHA256.HashData(bytes)) == GscScriptMemory.StandinSha256,
            "actual project-local _globallogic retains the declared pinned provenance");
        string temporary = Path.Combine(Path.GetTempPath(), "t6-script-discovery-" + Guid.NewGuid().ToString("N"));
        try
        {
            string project = Path.Combine(temporary, "project");
            string assembly = Path.Combine(project, "Binaries", "Modules", "Runtime.dll");
            string engine = Path.Combine(temporary, "engine", "bin");
            string root = Path.Combine(project, "main", "standin");
            Directory.CreateDirectory(Path.GetDirectoryName(Asset(root))!);
            File.WriteAllBytes(Asset(root), bytes);
            Directory.CreateDirectory(engine);
            var printed = new List<string>();
            rig.Check(T6ScriptAssetDiscovery.StandinRoot(null, null, assembly, engine, printed.Add) == root,
                "native engine base directory resolves content from the loaded gameplay assembly");
            rig.Check(printed.Single().Contains("NOT RETAIL") && printed.Single().Contains(Asset(root)),
                "selected fallback reports provenance and the exact script asset path");
            string mounted = Path.Combine(temporary, "mounted");
            string mountedRoot = Path.Combine(mounted, "standin");
            Directory.CreateDirectory(Path.GetDirectoryName(Asset(mountedRoot))!);
            File.WriteAllBytes(Asset(mountedRoot), bytes);
            rig.Check(T6ScriptAssetDiscovery.StandinRoot(null, mounted, assembly, engine) == mountedRoot,
                "mounted GAME asset wins over gameplay assembly fallback");
            string incomplete = Path.Combine(temporary, "incomplete");
            Directory.CreateDirectory(Path.Combine(incomplete, "standin"));
            rig.Check(T6ScriptAssetDiscovery.StandinRoot(null, incomplete, assembly, engine) == root,
                "an empty automatically discovered directory does not mask a real asset");
            string missingExplicit = Path.Combine(temporary, "explicit-missing");
            rig.Check(T6ScriptAssetDiscovery.StandinRoot(missingExplicit, mounted, assembly, engine) == missingExplicit,
                "explicit configuration remains authoritative even when missing");
            bool missingRejected = false;
            try { File.ReadAllBytes(Asset(missingExplicit)); }
            catch (DirectoryNotFoundException) { missingRejected = true; }
            catch (FileNotFoundException) { missingRejected = true; }
            rig.Check(missingRejected, "missing explicit script remains a real file error, with no synthetic substitute");
            rig.Check(T6ScriptAssetDiscovery.StandinRoot(null, null, "", engine) == null,
                "no mounted or gameplay-owned asset returns no override");
            // A package is relocated outside the authoring checkout, with native-hosted
            // AppContext still pointing at the engine. Do not accept the original checkout
            // as evidence that the packaged runtime owns its required script object.
            string stage = Path.Combine(temporary, "relocated-stage");
            string stagedRoot = Path.Combine(stage, "main", "standin");
            string stagedAssembly = Path.Combine(stage, "Binaries", "Modules", "Runtime.dll");
            Directory.CreateDirectory(Path.GetDirectoryName(Asset(stagedRoot))!);
            File.WriteAllBytes(Asset(stagedRoot), bytes);
            rig.Check(T6ScriptAssetDiscovery.StandinRoot(null, Path.Combine(stage, "main"), stagedAssembly, engine) == stagedRoot,
                "relocated package selects its actual deployed script through the GAME mount");
            rig.Check(T6ScriptAssetDiscovery.StandinRoot(null, mounted, stagedAssembly, engine) == mountedRoot,
                "redirected GAME root remains authoritative when it actually owns the script");
            rig.Check(T6ScriptAssetDiscovery.StandinRoot(null, incomplete, stagedAssembly, engine) == stagedRoot,
                "a redirected GAME root without the object uses only the relocated gameplay ancestry");
            File.Delete(Asset(stagedRoot));
            rig.Check(T6ScriptAssetDiscovery.StandinRoot(null, incomplete, stagedAssembly, engine) == null,
                "an incomplete relocated package cannot borrow content from an unrelated authoring checkout");
            byte[] wrongIdentity = (byte[])bytes.Clone();
            int name = BinaryPrimitives.ReadUInt16LittleEndian(wrongIdentity.AsSpan(0x30, 2));
            wrongIdentity[name] = (byte)'x';
            bool identityRejected = false;
            try { GscScriptMemory.ValidateStandinIdentity(wrongIdentity); }
            catch (InvalidDataException) { identityRejected = true; }
            rig.Check(identityRejected, "a misplaced script cannot be published as _globallogic");
            bool truncatedRejected = false;
            try { GscScriptMemory.ValidateStandinIdentity(bytes[..8]); }
            catch (InvalidDataException) { truncatedRejected = true; }
            rig.Check(truncatedRejected, "truncated object rejected before header publication");
        }
        finally
        {
            if (Directory.Exists(temporary)) Directory.Delete(temporary, recursive: true);
        }
    }
}
