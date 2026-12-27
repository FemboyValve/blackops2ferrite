using System.Text;
using T6.Content.Loader;

namespace T6.Content;

/// <summary>Selected inspection-only addon source, owned by the current loaded database generation.</summary>
internal sealed record T6WorldSourceComposition(string AddonName, string DefiningZone, string EntityText)
{
    public static T6WorldSourceComposition? ResolveInspection(LoadedZone zone, string mapName)
    {
        if (!zone.IsLoaded)
            throw new InvalidOperationException($"zone '{zone.Name}' has been unloaded");
        if (!zone.Database.ModeProfile.IsZombies)
            return null;

        string suffix = "_" + mapName;
        var overlays = zone.Database.Zones.Where(z => (z.Flags & 0x40000) != 0 &&
            z.Name.StartsWith("so_", StringComparison.Ordinal) && z.Name.EndsWith(suffix, StringComparison.Ordinal)).ToArray();
        if (overlays.Length > 1)
            throw new InvalidDataException($"Multiple selected overlays for '{mapName}'");
        if (overlays.Length == 0)
            return null;

        var overlay = overlays[0];
        if (!overlay.IsLoaded || !overlay.Complete)
            throw new InvalidDataException($"Selected overlay '{overlay.Name}' is not completely loaded");
        string name = $"maps/mp/{overlay.Name}.mapents";
        // CM_LoadAddonMapEnts_FastFile (t6zm 00880630): type52, allowDefault=false.
        var addon = zone.Database.Find(XAssetType.AddonMapEnts, name);
        if (addon is null)
            return null;
        if (addon.IsDefault || addon.DefiningZone != overlay.Name)
            throw new InvalidDataException($"Addon '{name}' has an unexpected source owner '{addon.DefiningZone}'");

        // t6zm 0088064c/0074a513: zero addon submodels preserves both base arrays/counts.
        // The mounted zsurvival addon has exactly this arm. Nonzero addon brush-model/entity
        // collision composition needs its own validated derived array view before extraction.
        int subModels = zone.I32(addon.Header + L.AddonMapEnts.numSubModels);
        if (subModels != 0)
            throw new NotImplementedException($"Addon '{name}' has {subModels} brush submodels; their composition is unsupported");
        uint triggers = addon.Header + L.AddonMapEnts.trigger;
        if (zone.I32(triggers + L.MapTriggers.count) != 0 || zone.I32(triggers + L.MapTriggers.hullCount) != 0 ||
            zone.I32(triggers + L.MapTriggers.slabCount) != 0)
            throw new NotImplementedException($"Addon '{name}' has trigger geometry; its composition is unsupported");

        uint text = zone.U32(addon.Header + L.AddonMapEnts.entityString);
        int characters = zone.I32(addon.Header + L.AddonMapEnts.numEntityChars);
        if (text == 0)
        {
            if (characters != 0)
                throw new InvalidDataException($"Addon '{name}' has a null entity string with {characters} declared bytes");
            return new(name, addon.DefiningZone, "");
        }
        if (characters <= 0)
            throw new InvalidDataException($"Addon '{name}' has invalid entity text length {characters}");
        var bytes = zone.Bytes(text, characters);
        int terminator = bytes.IndexOf((byte)0);
        if (terminator < 0)
            throw new InvalidDataException($"Addon '{name}' entity text is not terminated within its declared bytes");
        return new(name, addon.DefiningZone, Encoding.Latin1.GetString(bytes[..terminator]));
    }
}
