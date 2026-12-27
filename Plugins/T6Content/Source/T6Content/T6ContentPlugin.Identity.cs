using System.Text;

namespace T6.Content;

// Neutral identities. Worlds are addressed by their map name. Materials and images are addressed by canonical
// (lowercase, '/'-separated) StablePaths derived injectively from their T6 asset names:
//   materials/t6content/materials/<name>   one T6 Material asset
//   materials/t6content/images/<name>      one T6 GfxImage asset (TJ01); under materials/ so the legacy
//                                          material manager's texture_request() spelling is the identity itself
//   materials/t6content/tools/collision    the synthetic material of every player-solid collision triangle
//   models/t6content/xmodels/<name>        one T6 XModel's LOD 0 as a static mesh (SJ01 -> MDL0); the encoding
//                                          escapes '.', so the last segment never has one (a prop's model key is
//                                          matched to its Model dependency after stripping an extension)
//   models/t6content/skeletal/<name>[/<set>]  one T6 XModel as a skinned, animated Model: KJ01 -> MDL0 (every LOD)
//                                          and AJ01 -> ANM0 (skeleton, hit boxes, the set's animations);
//                                          T6ContentPlugin.Skeletal.cs
// T6 asset names are case-insensitive, so names are ASCII-lowercased; every other character outside
// [a-z0-9_~$-] (including '/', '.', ':' and '%') becomes %xx. The result therefore has no extension (the legacy
// material manager appends ".vmt" to it, material_resource_manager.cpp material_compatibility_request), never ends
// in "_vmt" (which that function would reinterpret), and satisfies the WJ01 converter's asset_identity rules.
public sealed partial class T6ContentPlugin
{
    internal const string MaterialPrefix = "materials/t6content/materials/";
    internal const string TexturePrefix = "materials/t6content/images/";
    internal const string CollisionMaterialIdentity = "materials/t6content/tools/collision";
    internal const string StaticMeshPrefix = "models/t6content/xmodels/";
    internal const string LegacyMaterialSuffix = ".vmt";
    internal const int MaximumCandidates = 16384;

    /// <summary>Representation FourCCs (little-endian ASCII).</summary>
    internal static class FourCC
    {
        public static readonly uint WJ01 = Make("WJ01");
        public static readonly uint MJ01 = Make("MJ01");
        public static readonly uint TJ01 = Make("TJ01");
        public static readonly uint WNP1 = Make("WNP1");
        public static readonly uint MAT0 = Make("MAT0");
        public static readonly uint TEX0 = Make("TEX0");
        public static readonly uint SJ01 = Make("SJ01");
        public static readonly uint KJ01 = Make("KJ01");
        public static readonly uint AJ01 = Make("AJ01");
        public static readonly uint MDL0 = Make("MDL0");
        public static readonly uint ANM0 = Make("ANM0");
        // The neutral skeletal physics document (FerriteEngine ferrite_neutral_asset_converter.hpp) and its native form.
        public static readonly uint PJ01 = Make("PJ01");
        public static readonly uint PHY0 = Make("PHY0");

        public static uint Make(string text)
        {
            if (text.Length != 4 || text.Any(c => c > 127))
                throw new ArgumentException("A FourCC is four ASCII characters.", nameof(text));
            return text[0] | ((uint)text[1] << 8) | ((uint)text[2] << 16) | ((uint)text[3] << 24);
        }
    }

    internal static string MaterialIdentity(string t6Name) => MaterialPrefix + EncodeName(t6Name);

    /// <summary>The neutral texture identity published for an authored T6 image name.</summary>
    public static string TextureIdentity(string imageName) => TexturePrefix + EncodeName(imageName);

    internal static string StaticMeshIdentity(string xmodelName) => StaticMeshPrefix + EncodeName(xmodelName);

    internal static string EncodeName(string name)
    {
        if (string.IsNullOrEmpty(name))
            throw new InvalidDataException("a T6 asset name is empty");
        var builder = new StringBuilder(name.Length + 8);
        foreach (char c in name)
        {
            char lower = c is >= 'A' and <= 'Z' ? (char)(c + ('a' - 'A')) : c;
            if (lower is >= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '~' or '$' or '-')
                builder.Append(lower);
            else if (lower <= 0xFF) // zone strings are Latin-1: one byte per char
                builder.Append('%').Append(((int)lower).ToString("x2"));
            else
                throw new InvalidDataException($"T6 asset name '{name}' is not a Latin-1 zone string");
        }
        string encoded = builder.ToString();
        return encoded.EndsWith("_vmt", StringComparison.Ordinal) ? encoded[..^4] + "%5fvmt" : encoded;
    }

    /// <summary>Ferrite's canonical asset path spelling (ferrite_asset_id.hpp canonical_asset_path_character).</summary>
    internal static string CanonicalIdentity(string identity) => string.Create(identity.Length, identity,
        static (chars, source) =>
        {
            for (int i = 0; i < chars.Length; ++i)
            {
                char c = source[i];
                chars[i] = c == '\\' ? '/' : c is >= 'A' and <= 'Z' ? (char)(c + ('a' - 'A')) : c;
            }
        });

    /// <summary>The map a world identity names ("mp_x" or the legacy "maps/mp_x"), or null.</summary>
    string? MapName(string identity)
    {
        string name = CanonicalIdentity(identity);
        if (name.StartsWith("maps/", StringComparison.Ordinal))
            name = name["maps/".Length..];
        return maps_.ContainsKey(name) || (ZombiesWorldsAdmitted && zombiesMaps_.ContainsKey(name)) ? name : null;
    }

    /// <summary>The canonical material identity of a material request, accepting the legacy ".vmt" spelling.</summary>
    static string? MaterialKey(string identity)
    {
        string canonical = CanonicalIdentity(identity);
        if (canonical.EndsWith(LegacyMaterialSuffix, StringComparison.Ordinal))
            canonical = canonical[..^LegacyMaterialSuffix.Length];
        return canonical.StartsWith(MaterialPrefix, StringComparison.Ordinal) ||
               canonical == CollisionMaterialIdentity ? canonical : null;
    }

    internal static bool IsMapName(string name) => name.StartsWith("mp_", StringComparison.Ordinal) &&
        !name.EndsWith("_load", StringComparison.Ordinal) &&
        name.All(ch => ch is >= 'a' and <= 'z' or >= '0' and <= '9' or '_');

    /// <summary>runtime_external_content_asset_identity_v2: FNV-1a 64 over the UTF-8 identity, 0 normalized to 1.</summary>
    internal static ulong AssetIdentity(string identity)
    {
        // Contract V2: the public asset id (standard FNV-1a 64 offset basis) of the identity bytes.
        ulong value = Ferrite.Managed.AssetIdHasher.OfIdentity(identity);
        return value == 0 ? 1 : value;
    }

    /// <summary>FNV-1a 32, the world provenance checksum (captured_raw_world_source.cpp fnv1a32).</summary>
    internal static uint SourceChecksum(ReadOnlySpan<byte> bytes)
    {
        uint value = 2166136261;
        foreach (byte b in bytes)
            value = unchecked((value ^ b) * 16777619);
        return value;
    }
}
