using System.Numerics;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("weapon-bolt-pose")]
    static void CheckWeaponBoltPose(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var g = rig.Game;
        g.G_SetupWeaponDef();
        uint weapon = g.G_GetWeaponForFullName("mp7_mp");
        var def = g.WeaponDefs.Def(weapon);
        uint gun = g.Database.Memory.U32(def.gunXModel);
        uint world = g.Database.Memory.U32(def.worldModel);
        var gunNames = g.PoseSampler.Model(gun).Bones.Select(bone => bone.Name).ToArray();
        var worldNames = g.PoseSampler.Model(world).Bones.Select(bone => bone.Name).ToArray();
        rig.Check(T6WeaponBoltPose.FindBone([gunNames], "tag_flash", out int model, out int bone, out int flat) &&
            model == 0 && bone == flat && gunNames[bone] == "tag_flash",
            "actual loaded MP7 view model resolves its authored muzzle bone");
        rig.Check(T6WeaponBoltPose.FindBone([worldNames], "tag_flash", out model, out bone, out flat) &&
            model == 0 && bone == flat && worldNames[bone] == "tag_flash",
            "actual loaded MP7 world model resolves its authored muzzle bone");
        rig.Check(!T6WeaponBoltPose.FindBone([gunNames], "__absent_weapon_bolt__", out model, out bone, out flat) &&
            model == -1 && bone == -1 && flat == 0x1ff,
            "absent authored tag keeps the source root-orientation sentinel");
        rig.Check(T6WeaponBoltPose.FindBone([["tag_origin", "tag_flash"], ["tag_flash", "tag_flash1"]],
            "tag_flash", out model, out bone, out flat) && model == 0 && bone == 1 && flat == 1,
            "DObj duplicate tag lookup selects the first authored model");
        rig.Check(T6WeaponBoltPose.FindBone([["tag_origin", "tag_flash"], ["tag_flash", "tag_flash1"]],
            "tag_flash1", out model, out bone, out flat) && model == 1 && bone == 1 && flat == 3,
            "DObj left-hand tag retains the preceding model bone count");
        var cached = Enumerable.Repeat("other_bone", 255).ToArray();
        cached[0] = cached[254] = "tag_flash";
        rig.Check(T6WeaponBoltPose.FindBone([cached], "tag_flash", out model, out bone, out flat) &&
            model == 0 && bone == 254 && flat == 254,
            "isolated DObjGetBoneIndex utility checks cached0xfe first; this255-bone composition is not admitted for production");
        string[] first = Enumerable.Repeat("duplicate_bone", 80).ToArray();
        string[] second = Enumerable.Repeat("duplicate_bone", 80).ToArray();
        bool admitted = true;
        try { T6WeaponBoltPose.ValidateComposition([first, second]); }
        catch (InvalidDataException) { admitted = false; }
        rig.Check(admitted, "source DObj admission accepts exactly160 authored bones including duplicate names");
        bool rejected = false;
        try { T6WeaponBoltPose.ValidateComposition([first, second, ["tag_flash"]]); }
        catch (InvalidDataException) { rejected = true; }
        rig.Check(rejected, "source DObj admission rejects161 authored bones before tag lookup and duplicate melding");
        Matrix4x4 posed = new(0, 1, 0, 0, -1, 0, 0, 0, 0, 0, 1, 0, 10, 20, 30, 1);
        var composed = T6WeaponBoltPose.Compose(posed, new(2, 3, 4));
        rig.Check(composed.Origin == new Vector3(7, 22, 34) && composed.Forward == Vector3.UnitY &&
            composed.Right == -Vector3.UnitX && composed.Up == Vector3.UnitZ,
            "authored offset follows evaluated bone axes and preserves the source identity offset axis");
        object owner = new();
        var binding = new T6WeaponBoltPose.Binding(owner, 7, 13, 19, 0, 1, 1, new(2, 3, 4));
        rig.Check(binding.Matches(owner, 7, 13, 19), "captured bolt retains its owner and entity generation");
        rig.Check(!binding.Matches(new object(), 7, 13, 19) && !binding.Matches(owner, 8, 13, 19) &&
            !binding.Matches(owner, 7, 13, 20) && !binding.Matches(owner, 7, 14, 19),
            "owner replacement, model rebuild, slot generation and entity change invalidate a retained bolt");
        rig.Check(T6WeaponBoltPose.PlayerFlashTag(false, false, true) == "tag_flash_alt" &&
            T6WeaponBoltPose.PlayerFlashTag(true, false, true) == "tag_flash" &&
            T6WeaponBoltPose.PlayerFlashTag(false, true, true) == "tag_flash1",
            "source alternate muzzle tag applies only to the right world flash");
    }
}
