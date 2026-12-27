namespace T6.Game;

internal static class GWeaponHideTagsTests
{
    [HudSuite("weapon-hide-tags")]
    static void RetailMerge(T6HudRig rig)
    {
        ushort[] baseTags = [10, 20, 30, 40];
        ushort[][] uniqueTags = [[10, 20, 50], [10, 30, 60, 70], [10, 40, 70, 80]];
        foreach (var sample in T6WeaponHideOracle.Cases)
        {
            uint[] selected = T6ServerGame.SelectWeaponHideUniques(sample.Weapon, 100,
                i => i < 3 ? (uint)(100 + i) : 0);
            rig.Check(selected.Select(p => p == 0 ? -1 : (int)p - 100).SequenceEqual(sample.Selected),
                $"retail unique selection {sample.Weapon:x8} including leading defaults and trailing NULL");
            var active = new List<ushort[]>();
            foreach (uint p in selected) { if (p == 0) break; active.Add(uniqueTags[(int)p - 100]); }
            rig.Check(T6ServerGame.MergeWeaponHideTags(baseTags, active.ToArray()).SequenceEqual(sample.Tags),
                $"retail ordered base intersection and unique union {sample.Weapon:x8}");
        }
        rig.Check(T6ServerGame.MergeWeaponHideTags(baseTags, []).SequenceEqual(baseTags),
            "no selected uniques preserves every base hide tag");
        rig.Check(T6ServerGame.MergeWeaponHideTags([10, 10, 20], [[10]]).SequenceEqual(new ushort[] { 10 }),
            "duplicate base entries retain native first-match marking semantics");
        var g = rig.Game;
        const int number = 72;
        uint ent = T6GameMemory.Ent(number);
        byte[] saved = g.mem.Bytes(ent, T6GameMemory.GENTITY_SIZE).ToArray();
        try
        {
            g.mem.Clear(ent, T6GameMemory.GENTITY_SIZE);
            g.mem.I32(ent + GE.s_number) = number;
            g.mem.U32(ent + 0xa4) = 0xabcdef01;
            var unknown = rig.CallMethod(0x0084ee80, new T6HudRig.EntityArg(number), "__unknown_weapon_hide_tags__");
            rig.Check(unknown.Failed && unknown.Error ==
                "useweaponhidetags called with unknown weapon name __unknown_weapon_hide_tags__\n" &&
                g.mem.U32(ent + 0xa4) == 0xabcdef01,
                "unknown weapon gives exact error before clearing entity part bits");
        }
        finally { saved.CopyTo(g.mem.Bytes(ent, T6GameMemory.GENTITY_SIZE)); }
    }

    // t6zm 00859dc0 GScr_UseWeaponModel: the unknown-weapon error comes before any entity write; a known weapon without a
    // model parameter takes worldModel[0] and renderOptions 0; with them, the named model and parameter 2. Either way
    // s.weapon is the weapon, the DObj is built and the part bits are rebuilt from the weapon's hide tags.
    [HudSuite("weapon-model")]
    static void UseWeaponModel(T6HudRig rig)
    {
        var g = rig.Game;
        uint ent = g.G_Spawn();
        int number = g.mem.I32(ent + GE.s_number);
        try
        {
            g.mem.U32(ent + 0xa4) = 0xabcdef01;
            var unknown = rig.CallMethod(0x0085aff0, new T6HudRig.EntityArg(number), "__unknown_weapon_model__");
            rig.Check(unknown.Failed && unknown.Error ==
                "useweaponhidetags called with unknown weapon name __unknown_weapon_model__\n" &&
                g.mem.U32(ent + 0xa4) == 0xabcdef01 && g.mem.U32(ent + GL.entityState_s.weapon) == 0,
                "unknown weapon: the retail useweaponhidetags text, nothing written");
            uint weapon = g.G_GetWeaponForFullName("fiveseven_mp");
            var standard = rig.CallMethod(0x0085aff0, new T6HudRig.EntityArg(number), "fiveseven_mp");
            ushort model = g.mem.U16(ent + GE.model);
            rig.Check(!standard.Failed && model != 0 && g.mem.U32(ent + GL.entityState_s.weapon) == weapon &&
                g.mem.U32(ent + GL.entityState_s.renderOptions) == 0 && g.Com_GetServerDObj(number) != null &&
                g.mem.U32(ent + 0xa4) != 0xabcdef01,
                "no model parameter: worldModel[0], s.weapon, renderOptions 0, a server DObj, part bits rebuilt " + standard.Error);
            string modelName = g.TestScriptString(g.sv_configstrings[0x436 + model]);
            g.mem.U16(ent + GE.model) = 0;
            var named = rig.CallMethod(0x0085aff0, new T6HudRig.EntityArg(number), "fiveseven_mp", modelName, 7);
            rig.Check(!named.Failed && g.mem.U16(ent + GE.model) == model && g.mem.U32(ent + GL.entityState_s.renderOptions) == 7,
                "model parameter " + modelName + " and renderOptions parameter 7 " + named.Error);
        }
        finally { g.G_FreeEntity(ent); }
    }
}
