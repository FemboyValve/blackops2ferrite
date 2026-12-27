using System.Buffers.Binary;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("weapon-max-ammo-fraction")]
    static void WeaponMaxAmmoFraction(T6HudRig rig)
    {
        using var isolate = rig.Isolate();
        var g = rig.Game;
        g.G_SetupWeaponDef();
        uint ent = T6GameMemory.Ent(0);
        const string name = "fiveseven_mp";
        uint weapon = g.G_GetWeaponForFullName(name);
        var def = g.WeaponDefs.Def(weapon);
        var variant = g.WeaponDefs.Variant(weapon);
        bool originalClipOnly = def.bClipOnly, originalRelative = def.ammoCountClipRelative;
        int originalMax = def.iMaxAmmo, originalClip = variant.iClipSize;
        var ps = g.LoadPlayerState(ent);
        for (int i = 0; i < T6PlayerState.MaxHeldWeapons; ++i)
        {
            ps.HeldWeapons[i].Weapon = 0;
            ps.AmmoInClip[i] = ps.AmmoNotInClip[i] = 0;
        }
        void Check(bool held, bool clipOnly, bool relative, int max, int clip, int reserve, float expected, string label)
        {
            def.bClipOnly = clipOnly;
            def.ammoCountClipRelative = relative;
            def.iMaxAmmo = max;
            ps.HeldWeapons[0].Weapon = held ? weapon : 0;
            ps.AmmoInClip[0] = clip;
            ps.AmmoNotInClip[0] = reserve;
            g.StorePlayerState(ent, ps);
            uint client = g.mem.U32(ent + GE.client);
            byte[] before = g.mem.Bytes(client, GL.gclient_t.Size).ToArray();
            rig.CheckResult(rig.CallMethod(0x00440440, new T6HudRig.EntityArg(0), name),
                "float:" + expected.ToString("R", System.Globalization.CultureInfo.InvariantCulture), label);
            rig.Check(g.mem.Bytes(client, GL.gclient_t.Size).SequenceEqual(before), label + " leaves complete client image unchanged");
        }
        try
        {
            Check(false, false, false, 100, 0, 0, 1, "unheld weapon returns one");
            Check(true, false, false, 100, 80, 25, 0.25f, "ordinary weapon reads reserve rather than clip");
            Check(true, false, false, 100, 80, 0, 0, "empty reserve returns zero despite loaded clip");
            Check(true, false, false, 100, 0, -2, 0, "negative reserve returns zero");
            Check(true, false, false, 100, 0, 125, 1.25f, "overfilled reserve fraction is not clamped");
            Check(true, false, false, 0, 0, 50, 1, "zero reserve capacity returns one");
            Check(true, false, false, -1, 0, 50, 1, "negative reserve capacity returns one");
            int capacity = T6BgWeaponsAmmo.GetClipSize(g.WeaponDefs, g.WeaponDvarsLive(), weapon);
            rig.Check(capacity > 0, "fixture uses real parsed weapon clip-size dependencies");
            Check(true, false, true, 4, 0, capacity, 0.25f, "clip-relative max scales authored clip size");
            Check(true, true, false, 100, capacity, 0, 1, "clip-only weapon reads clip rather than empty reserve");
            Check(true, true, false, 100, 0, 50, 0, "empty clip-only weapon ignores reserve");
            Check(true, true, true, 100, -1, 50, 0, "negative clip-only count returns zero");
            Check(true, true, false, 100, capacity * 2, 0, 2, "clip-only fraction is not clamped");
            variant.iClipSize = 0;
            Check(true, true, false, 100, 0, 0, 1, "zero clip-only capacity returns one");
            rig.CheckResult(rig.CallMethod(0x00440440, new T6HudRig.EntityArg(100), name),
                "error:entity 100 is not a player", "non-player receiver rejected");
            rig.CheckResult(rig.CallMethod(0x00440440, new T6HudRig.EntityArg(0, 1), name),
                "error:not an entity", "non-entity receiver rejected");
        }
        finally
        {
            def.bClipOnly = originalClipOnly;
            def.ammoCountClipRelative = originalRelative;
            def.iMaxAmmo = originalMax;
            variant.iClipSize = originalClip;
        }
    }

    [HudSuite("item-weapon-ammo")]
    static void ItemWeaponAmmoSourceImages(T6HudRig rig)
    {
        using var isolate=rig.Isolate();
        var g=rig.Game;g.G_SetupWeaponDef();
        uint item=g.G_Spawn();int number=g.mem.I32(item+GE.s_number);
        g.mem.I16(item+GL.entityState_s.eType)=3;
        uint weapon=g.G_GetWeaponForFullName("fiveseven_mp");
        int cap=T6BgWeaponsAmmo.GetClipSize(g.WeaponDefs,g.WeaponDvarsLive(),weapon);
        rig.Check(cap>0,"source item fixture resolves actual parsed weapon clip limit");
        foreach(int index in new[]{0,1})
        {
            g.mem.U32(item+ItemStorage+(uint)index*12+8)=weapon;
            foreach(int requested in new[]{0,2,int.MaxValue})
            {
                byte[] expected=g.mem.Bytes(item,T6GameMemory.GENTITY_SIZE).ToArray();
                int cell=(int)ItemStorage+index*12;
                BinaryPrimitives.WriteInt32LittleEndian(expected.AsSpan(cell),123456);
                BinaryPrimitives.WriteInt32LittleEndian(expected.AsSpan(cell+4),Math.Min(requested,cap));
                var result=index==0?rig.CallMethod(0x00855db0,new T6HudRig.EntityArg(number),requested,123456):
                    rig.CallMethod(0x00855db0,new T6HudRig.EntityArg(number),requested,123456,index);
                rig.Check(!result.Failed && result.Value=="none" &&
                    g.mem.Bytes(item,T6GameMemory.GENTITY_SIZE).SequenceEqual(expected),
                    $"source item ammo complete image cell{index} requested{requested}: capped clip, uncapped pool, exact write ownership");
            }
        }
        foreach(uint noWeapon in new uint[]{0,0x100})
        {
            g.mem.U32(item+ItemStorage+8)=noWeapon;
            byte[] expected=g.mem.Bytes(item,T6GameMemory.GENTITY_SIZE).ToArray();
            var result=rig.CallMethod(0x00855db0,new T6HudRig.EntityArg(number),99,123);
            rig.Check(!result.Failed && g.mem.Bytes(item,T6GameMemory.GENTITY_SIZE).SequenceEqual(expected),
                $"source item ammo preserves full image for empty weapon{noWeapon}");
        }
        foreach(object[] arguments in new object[][]{[-1,123],[99,-1],[1,2,-1],[1,2,2]})
        {
            byte[] expected=g.mem.Bytes(item,T6GameMemory.GENTITY_SIZE).ToArray();
            var result=rig.CallMethod(0x00855db0,new T6HudRig.EntityArg(number),arguments);
            rig.Check(result.Failed && g.mem.Bytes(item,T6GameMemory.GENTITY_SIZE).SequenceEqual(expected),
                "source item ammo rejects negative counts and index outside two cells without item writes");
        }
        g.mem.I16(item+GL.entityState_s.eType)=0;
        byte[] invalid=g.mem.Bytes(item,T6GameMemory.GENTITY_SIZE).ToArray();
        var invalidType=rig.CallMethod(0x00855db0,new T6HudRig.EntityArg(number),1,2);
        rig.Check(invalidType.Failed && g.mem.Bytes(item,T6GameMemory.GENTITY_SIZE).SequenceEqual(invalid),
            "source item ammo rejects non-item entity without writes");
        g.G_FreeEntity(item);
    }
}
