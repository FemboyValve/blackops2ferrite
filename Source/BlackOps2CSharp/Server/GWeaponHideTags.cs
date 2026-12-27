using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Canonical MP0084ee80, authenticated ZM0084d9b0. The ZM symbol
    // BG_GetWeaponDef at 0064e3b0 returns the variant, NOT variant->weapDef.
    void ScriptEnt_UseWeaponHideTags(scr_entref_t entref)
    {
        string name = ParamString(0);
        uint weapon = G_GetWeaponForFullName(name);
        if (weapon == 0 || (weapon & 255) == 0)
            GscVm.Scr_Error(inst, $"useweaponhidetags called with unknown weapon name {name}\n", false);
        uint ent = EntityOfEntref(entref);
        mem.Clear(ent + 0xa4, 20);
        var dobj = Com_GetServerDObj(mem.I32(ent + GE.s_number))
            ?? throw Trap(0x0084da03, "useweaponhidetags: entity has no server DObj (retail dereferences NULL)");
        uint[] bits = EntityPartBits(ent);
        foreach (ushort tag in WeaponHideTags(weapon))
        {
            ushort vmTag = (ushort)sl.SL_GetString(Z(Database.ScriptString(tag)), 0, 6);
            try
            {
                int bone = DObjGetBoneIndex(dobj, vmTag);
                if (bone >= 0)
                {
                    if (bone >= 160) throw Trap(0x0084da72, "useweaponhidetags: bone exceeds five part-bit words");
                    bits[bone >> 5] |= 0x80000000u >> (bone & 31);
                }
            }
            finally { sl.SL_RemoveRefToString(vmTag); }
        }
        for (uint i = 0; i < 5; ++i) mem.U32(ent + 0xa4 + i * 4) = bits[i];
        DObjSetHidePartBits(dobj, bits);
    }

    // ===== t6zm 00859dc0 GScr_UseWeaponModel (canonical t6mp 0085aff0; recovered server 005db1b0) =====
    // <ent> useweaponmodel(weapon [, model [, renderOptions]]): the weapon (G_GetWeaponForFullName 005dda90) must be known
    // (weapon word or its low byte zero: the non-terminal "useweaponhidetags called with unknown weapon name" -- retail's
    // text names the other method). The model is parameter 1, else worldModel[0]'s name (BG_GetWeaponDef 004efcd0 +0x394,
    // XModelGetName 00b058e0); parameter 2 is the entity state's renderOptions (0 without it). The partBits are cleared,
    // s.weapon and s.renderOptions set, SetModelInternal (006d7f30) and G_DObjUpdate (00684b50) run, then the weapon's hide
    // tags (BG_GetHideTags 004d85f0) hide their bones in the new DObj (DObjGetBoneIndex 0049c9b0 into the entity state's
    // partBits, at most 32 tags) and the DObj takes the partBits (DObjSetHidePartBits 004e1a00).
    void ScriptEnt_UseWeaponModel(scr_entref_t entref)
    {
        string name = ParamString(0);                                                           // 00859dd3 0050b160
        uint weapon = G_GetWeaponForFullName(name);                                             // 00859ddb 005dda90
        if (weapon == 0 || (weapon & 255) == 0)
            GscVm.Scr_Error(inst, $"useweaponhidetags called with unknown weapon name {name}\n", false);   // 00859e00 006a09c0
        string model;
        if (GscVm.Scr_GetNumParam(inst) >= 2)
            model = ParamString(1);                                                             // 00859e1b
        else
        {
            var def = WeaponDefs.Def(weapon);                                                   // 00859e23 004efcd0
            if (def.worldModel == 0 || Database.Memory.U32(def.worldModel) == 0)
                throw Trap(0x00859e2e, "useweaponmodel: the weapon has no worldModel[0] (retail dereferences NULL)");
            model = ZoneString(Database.Memory.U32(Database.Memory.U32(def.worldModel)));       // 00859e31 00b058e0
        }
        uint renderOptions = GscVm.Scr_GetNumParam(inst) > 2 ? (uint)GscVm.Scr_GetInt(inst, 2) : 0;   // 00859e4e 005beef0
        uint ent = EntityOfEntref(entref);                                                      // 00859e6a 0061ed00
        mem.Clear(ent + 0xa4, 20);                                                              // 00859e7f..00859e88
        mem.U32(ent + GL.entityState_s.weapon) = weapon;                                        // 00859e91 (+0xe4)
        mem.U32(ent + GL.entityState_s.renderOptions) = renderOptions;                          // 00859e97 (+0x8c)
        SetModelInternal(ent, model);                                                           // 00859e9d 006d7f30
        G_DObjUpdate(ent);                                                                      // 00859ea3 00684b50
        var dobj = Com_GetServerDObj(mem.I32(ent + GE.s_number))                                // 00859eab 0053fab0
            ?? throw Trap(0x00859eda, "useweaponmodel: entity has no server DObj (retail dereferences NULL)");
        uint[] bits = EntityPartBits(ent);
        foreach (ushort tag in WeaponHideTags(weapon))                                          // 00859eb8 004d85f0
        {
            ushort vmTag = (ushort)sl.SL_GetString(Z(Database.ScriptString(tag)), 0, 6);
            try
            {
                int bone = DObjGetBoneIndex(dobj, vmTag);                                       // 00859eda 0049c9b0
                if (bone >= 0)
                {
                    if (bone >= 160) throw Trap(0x00859f01, "useweaponmodel: bone exceeds five part-bit words");
                    bits[bone >> 5] |= 0x80000000u >> (bone & 31);                              // 00859ee6..00859f01
                }
            }
            finally { sl.SL_RemoveRefToString(vmTag); }
        }
        for (uint i = 0; i < 5; ++i) mem.U32(ent + 0xa4 + i * 4) = bits[i];
        DObjSetHidePartBits(dobj, bits);                                                        // 00859f0b 004e1a00
    }

    // ===== t6zm 006d7f30 SetModelInternal(ent, name) =====
    // G_SetModel (0061b4e0), G_DObjUpdate (00684b50); a script mover / eType 0xd with a server DObj adds the DObj's contents
    // (006fb220) and bounds (004f1ff0); SV_LinkEntity (005b8300).
    void SetModelInternal(uint ent, string name)
    {
        G_SetModel(ent, name);
        G_DObjUpdate(ent);
        ushort eType = mem.U16(ent + GE.s_eType);
        if (eType == 6 || eType == 0xd)
            G_AddDObjContentsAndBounds(ent);
        SV_LinkEntity(ent);
    }

    internal ushort[] WeaponHideTags(uint weapon) =>
        T6BgWeaponsAttach.GetHideTags((T6ZoneWeaponDefs)WeaponDefs, weapon);

    internal static uint[] SelectWeaponHideUniques(uint weapon, uint first, Func<int, uint> read) =>
        T6BgWeaponsAttach.SelectWeaponHideUniques(weapon, first, read);

    internal static ushort[] MergeWeaponHideTags(ushort[] baseTags, ushort[][] selected) =>
        T6BgWeaponsAttach.MergeWeaponHideTags(baseTags, selected);
}
