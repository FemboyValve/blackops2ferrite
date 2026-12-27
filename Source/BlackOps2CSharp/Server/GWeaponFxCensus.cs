using System.Text.Json;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Data inspection only: this does not simulate, draw or accept any effect.
    [HudSuite("weapon-fx-census")]
    static void DumpWeaponFxCensus(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.G_SetupWeaponDef();
        var memory = game.Database.Memory;
        string Name(uint pointer) => pointer == 0 ? "" : memory.CString(memory.U32(pointer));
        var effects = new List<object>();
        var visited = new HashSet<uint>();
        void Effect(uint header)
        {
            if (header == 0 || !visited.Add(header)) return;
            int looping = memory.I16(header + L.FxEffectDef.elemDefCountLooping);
            int oneShot = memory.I16(header + L.FxEffectDef.elemDefCountOneShot);
            int emission = memory.I16(header + L.FxEffectDef.elemDefCountEmission);
            int count = checked(looping + oneShot + emission);
            if (looping < 0 || oneShot < 0 || emission < 0 || count > 4096)
                throw new InvalidDataException("Invalid authored effect element count.");
            uint first = memory.U32(header + L.FxEffectDef.field9_0x1c);
            if (count != 0 && first == 0) throw new InvalidDataException("Authored effect has no element definitions.");
            var elements = new List<object>();
            for (int index = 0; index < count; ++index)
            {
                uint elem = first + checked((uint)(index * L.FxElemDef.Size));
                int type = memory.U8(elem + L.FxElemDef.elemType);
                int visualCount = memory.U8(elem + L.FxElemDef.visualCount);
                var references = new Dictionary<string, string>();
                foreach (var (label, offset) in new (string, int)[]
                {
                    ("impact", L.FxElemDef.effectOnImpact), ("death", L.FxElemDef.effectOnDeath),
                    ("emitted", L.FxElemDef.effectEmitted), ("attached", L.FxElemDef.effectAttached)
                })
                {
                    uint child = memory.U32(elem + (uint)offset);
                    references.Add(label, Name(child));
                    Effect(child);
                }
                var visuals = new List<string>();
                uint visualBase = type != 11 && visualCount < 2 ? elem + L.FxElemDef.visuals : memory.U32(elem + L.FxElemDef.visuals);
                for (int visual = 0; visual < visualCount; ++visual)
                {
                    // Marks contain two material handles, not one FxElemVisuals pointer.
                    uint entry = visualBase + (uint)(visual * (type == 11 ? 8 : 4));
                    if (type == 8) { visuals.Add("omni-light-inline"); continue; }
                    uint handle = memory.U32(entry);
                    visuals.Add(type == 10 ? (handle == 0 ? "" : memory.CString(handle)) : Name(handle));
                    if (type == 12) Effect(handle);
                    if (type == 11) visuals.Add(Name(memory.U32(entry + 4)));
                }
                uint spawnSound = memory.U32(elem + L.FxElemDef.spawnSound);
                elements.Add(new
                {
                    Index = index, Group = index < looping ? "looping" : index < looping + oneShot ? "one-shot" : "emission",
                    Type = type, Flags = memory.U32(elem + L.FxElemDef.flags), Visuals = visuals,
                    VelocityIntervals = memory.U8(elem + L.FxElemDef.velIntervalCount),
                    VisualIntervals = memory.U8(elem + L.FxElemDef.visStateIntervalCount),
                    SpawnDelayBase = memory.I32(elem + L.FxElemDef.spawnDelayMsec),
                    SpawnDelayAmplitude = memory.I32(elem + L.FxElemDef.spawnDelayMsec + 4),
                    LifespanBase = memory.I32(elem + L.FxElemDef.lifeSpanMsec),
                    LifespanAmplitude = memory.I32(elem + L.FxElemDef.lifeSpanMsec + 4),
                    PivotX = memory.F32(elem + L.FxElemDef.billboardPivot),
                    PivotY = memory.F32(elem + L.FxElemDef.billboardPivot + 4),
                    SpawnSound = spawnSound == 0 ? "" : memory.CString(spawnSound), References = references
                });
            }
            effects.Add(new { Name = Name(header), Looping = looping, OneShot = oneShot, Emission = emission, Elements = elements });
        }
        var weapons = new List<object>();
        foreach (string name in new[] { "frag_grenade_mp", "mk48_mp", "mp7_mp", "hamr_mp" })
        {
            uint weapon = game.G_GetWeaponForFullName(name);
            var def = game.WeaponDefs.Def(weapon);
            var roots = new Dictionary<string, uint>
            {
                ["view-flash"] = def.viewFlashEffect, ["world-flash"] = def.worldFlashEffect,
                ["trail"] = def.projTrailEffect, ["ignition"] = def.projIgnitionEffect,
                ["explosion"] = def.projExplosionEffect, ["explosion-2"] = def.projExplosionEffect2,
                ["explosion-3"] = def.projExplosionEffect3, ["explosion-4"] = def.projExplosionEffect4,
                ["explosion-5"] = def.projExplosionEffect5, ["dud"] = def.projDudEffect
            };
            weapons.Add(new { Name = name, Roots = roots.ToDictionary(pair => pair.Key, pair => Name(pair.Value)) });
            foreach (uint root in roots.Values) Effect(root);
        }
        string json = JsonSerializer.Serialize(new { Weapons = weapons, Effects = effects },
            new JsonSerializerOptions { WriteIndented = true });
        string? output = Environment.GetEnvironmentVariable("T6_FX_CENSUS_OUTPUT");
        if (output is not null) File.WriteAllText(output, json);
        else Console.WriteLine(json);
        Console.WriteLine($"Authored FX census: {weapons.Count} weapons, {effects.Count} unique effects; no effect runtime acceptance.");
    }
}
