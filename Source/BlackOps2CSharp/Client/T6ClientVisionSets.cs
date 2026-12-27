using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using T6.Content;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

// Paired t6mp007d8940 owns eight preloaded480-byte vision records. A named
// infrared set is prepared here; it is selected by CG_VisionSetApplyToRefdef,
// independently of this script method. This is not an exposure approximation.
internal sealed partial class T6ClientVisionSets(Func<string, byte[]?> loadText)
{
    internal const int RecordSize = 480;
    internal sealed record Field(string Name, int Offset, int Type);
    // Authenticated client00d48628, 42 records of12 bytes.
    internal static readonly Field[] Fields =
    [
        new("r_filmEnable", 0, 0),
        new("vc_LIB", 4, 3),
        new("vc_LIG", 20, 3),
        new("vc_LIW", 36, 3),
        new("vc_LOB", 52, 3),
        new("vc_LOW", 68, 3),
        new("vc_RGBH", 84, 3),
        new("vc_RGBL", 100, 3),
        new("vc_YH", 116, 3),
        new("vc_YL", 132, 3),
        new("vc_RS", 148, 3),
        new("vc_RE", 164, 3),
        new("vc_SMR", 180, 3),
        new("vc_SMG", 196, 3),
        new("vc_SMB", 212, 3),
        new("vc_MMR", 228, 3),
        new("vc_MMG", 244, 3),
        new("vc_MMB", 260, 3),
        new("vc_HMR", 276, 3),
        new("vc_HMG", 292, 3),
        new("vc_HMB", 308, 3),
        new("vc_FGM", 324, 3),
        new("vc_FSM", 340, 3),
        new("vc_FBM", 356, 3),
        new("r_primaryLightUseTweaks", 432, 0),
        new("r_primaryLightTweakDiffuseStrength", 436, 1),
        new("r_primaryLightTweakSpecularStrength", 440, 1),
        new("r_filmLut", 372, 4),
        new("r_reviveFX_enable", 376, 0),
        new("r_reviveFX_edgeColorTemp", 380, 1),
        new("r_reviveFX_edgeSaturation", 384, 1),
        new("r_reviveFX_edgeScale", 388, 2),
        new("r_reviveFX_edgeContrast", 400, 2),
        new("r_reviveFX_edgeOffset", 412, 2),
        new("r_reviveFX_edgeMaskAdjust", 424, 1),
        new("r_reviveFX_edgeAmount", 428, 1),
        new("snd_masterRingmod", 444, 1),
        new("snd_reverbRingmod", 448, 1),
        new("snd_hiFilter", 452, 1),
        new("snd_lowFilter", 456, 1),
        new("r_sunFlareTint", 460, 3),
        new("r_postEmissiveBrightening", 476, 1),
    ];
    readonly string[] names = new string[8];
    readonly byte[][] preloaded = Enumerable.Range(0, 8).Select(_ => new byte[RecordSize]).ToArray();
    // Mode 4 of the machine (T6ClientVisionSetMachine.cs): cg.visionNameInfrared, visionSetCurrent[4], lerp style.
    byte[] infrared => current[ModeInfrared];
    internal string InfraredName { get; private set; } = "";
    internal int InfraredStyle => lerp[ModeInfrared].Style;
    internal ReadOnlySpan<byte> InfraredSettings => infrared;

    internal static T6ClientVisionSets FromDatabase(XAssetDatabase database) => new(path =>
    {
        var entry = database.Find(XAssetType.RawFile, path);
        if (entry == null || database.IsDefault(XAssetType.RawFile, path)) return null;
        var memory = database.Memory;
        int length = memory.I32(entry.Header + L.RawFile.len);
        return memory.Span(memory.U32(entry.Header + L.RawFile.buffer), length).ToArray();
    });

    // 007c7550 copies the name before attempting the immediate mode4 load.
    // 00592180 duration0 writes style1 only if the load succeeded.
    internal bool SetInfrared(string name)
    {
        InfraredName = name;
        if (!TryLoad(name, infrared)) return false;
        lerp[ModeInfrared].Style = StyleNone;
        return true;
    }

    internal bool TryLoad(string name, Span<byte> destination)
    {
        if (destination.Length != RecordSize) throw new ArgumentException("Vision record must have480 bytes.", nameof(destination));
        if (name.Length == 0) return false;
        int slot = Array.FindIndex(names, n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
        if (slot < 0)
        {
            slot = Array.FindIndex(names, string.IsNullOrEmpty);
            if (slot < 0) slot = 0;
            // Client's Com_sprintf64 includes the final NUL.
            string path = Truncate($"vision/{name}.vision", 63);
            byte[]? text = loadText(path) ?? loadText("vision/default.vision");
            if (text == null) return false;
            Parse(text, preloaded[slot]);
            names[slot] = Truncate(name, 63);
        }
        preloaded[slot].CopyTo(destination);
        return true;
    }

    static string Truncate(string text, int count) => text.Length <= count ? text : text[..count];

    // 007d8660: each field may successfully occur once. Unknown, duplicate or
    // malformed entries skip the rest of their physical line; omitted fields
    // retain the cache slot's bytes, including on slot-zero replacement.
    internal static void Parse(byte[] source, Span<byte> destination)
    {
        var text = BgCharPtr.Of(source);
        var seen = new bool[Fields.Length];
        BgParse.Com_BeginParseSession("vision"u8.ToArray());
        try
        {
            while (true)
            {
                string name = Encoding.Latin1.GetString(BgParse.Com_Parse(ref text).Token);
                if (name.Length == 0) return;
                int field = Array.FindIndex(Fields, f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));
                if (field >= 0 && !seen[field])
                {
                    string value = Encoding.Latin1.GetString(BgParse.Com_ParseOnLine(ref text).Token);
                    seen[field] = Apply(Fields[field], value, destination);
                }
                while (!text.IsNull && text[0] != 0)
                {
                    byte c = text[0]; text = text.Add(1);
                    if (c == (byte)'\n') break;
                }
            }
        }
        finally { BgParse.Com_EndParseSession(); }
    }

    static readonly Regex number = new(@"^[\t\r\n ]*([+-]?(?:(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)(?:[eE][+-]?[0-9]+)?|inf(?:inity)?|nan))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static bool Apply(Field field, string value, Span<byte> destination)
    {
        if (field.Type == 0)
        {
            var integer = Regex.Match(value, @"^[\t\r\n ]*([+-]?[0-9]+)");
            if (!integer.Success || !int.TryParse(integer.Groups[1].Value, NumberStyles.Integer,
                CultureInfo.InvariantCulture, out int flag)) return false;
            destination[field.Offset] = flag != 0 ? (byte)1 : (byte)0;
            return true;
        }
        int components = field.Type switch { 2 => 3, 3 => 4, _ => 1 };
        Span<float> parsed = stackalloc float[4];
        for (int i = 0; i < components; i++)
        {
            var match = number.Match(value);
            if (!match.Success) return false;
            string token = match.Groups[1].Value;
            if (!float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed[i]))
            {
                parsed[i] = token.ToLowerInvariant() switch
                { "inf" or "+inf" => float.PositiveInfinity, "-inf" => float.NegativeInfinity,
                    "nan" => float.NaN, _ => float.NaN };
            }
            value = value[match.Length..];
        }
        for (int i = 0; i < components; i++)
            BinaryPrimitives.WriteSingleLittleEndian(destination[(field.Offset + i * 4)..], parsed[i]);
        return true;
    }

    internal void Clear()
    {
        Array.Clear(names); foreach (var record in preloaded) Array.Clear(record);
        InfraredName = "";
        ClearMachine();
    }
}
