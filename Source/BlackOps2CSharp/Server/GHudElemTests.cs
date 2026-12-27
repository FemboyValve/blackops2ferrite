using T6.Content.Gsc;
using static T6.Content.Gsc.VarType;

namespace T6.Game;

// ============================================================================
// Rig suite "hudelem" (BlackOps2CSharpTests hud <install> hudelem): the hud elem builtins, fields and per-client update
// against the values derived from the t6mp instructions (Docs/T6HudPort.md "Evidence": D = disassembly read). The
// expected numbers are worked by hand from the retail sequences (x87 fistp of (float)(t * 1000) + 2^-30 / 0.49999999,
// the 255 scale + clamp of colour bytes, the sound id wrap ...), never taken from the code under test.
// ============================================================================

internal static class HudElemSuite
{
    static int Field(string name) => Array.FindIndex(GameFields.HudElemFields, f => f.Name == name);

    static T6HudRig.EntityArg Elem(int index) => new(index, 1);

    static string Err(string text) => "error:" + text;

    [HudSuite("hudelem")]
    static void Run(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        g.level_time = 5000;
        rig.ConnectPlayer(0, 1);
        rig.ConnectPlayer(1, 2);
        rig.ConnectPlayer(2, 9);

        Constructors(rig);
        g.HudElem_DestroyAll();
        Fields(rig);
        g.HudElem_DestroyAll();
        Methods(rig);
        g.HudElem_DestroyAll();
        Update(rig);
        g.HudElem_DestroyAll();
        Lifetime(rig);
    }

    // The slot a constructor allocated: the first slot whose type is non-zero after the call (slots fill in order).
    static uint Slot(T6HudRig rig, int index) => rig.Game.HudElem(index);

    static T Mem<T>(T6HudRig rig, int index, int offset) where T : unmanaged => rig.Game.HudMember<T>(Slot(rig, index), offset);

    static void Constructors(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        // newhudelem 00495cf0: slot 0, HudElem_Alloc defaults (0061a970).
        var r = rig.CallFn(0x00495cf0);
        rig.Check(r.Value.StartsWith("object", StringComparison.Ordinal) && !r.Failed, "newhudelem returns an object");
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.type), (byte)1, "alloc: type text");
        rig.CheckEqual(Mem<uint>(rig, 0, GL.hudelem_s.color), 0xffffffffu, "alloc: colour white");
        rig.CheckEqual(Mem<float>(rig, 0, GL.hudelem_s.fontScale), 1.0f, "alloc: font scale 1");
        rig.CheckEqual(Mem<int>(rig, 0, GL.game_hudelem_s.archived), 1, "alloc: archived");
        rig.CheckEqual(Mem<int>(rig, 0, GL.game_hudelem_s.clientNum), 0x3ff, "newhudelem: clientNum 0x3ff");
        rig.CheckEqual(Mem<int>(rig, 0, GL.game_hudelem_s.team), 0, "newhudelem: team 0");
        rig.CheckEqual(Mem<short>(rig, 0, GL.hudelem_s.targetEntNum), (short)0x3ff, "alloc: no target");
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.ui3dWindow), (byte)0xff, "alloc: ui3dWindow 0xff");

        // newclienthudelem 005328b0 (newdamageindicatorhudelem shares it): a client.
        r = rig.CallFn(0x005328b0, new T6HudRig.EntityArg(1));
        rig.Check(!r.Failed, "newclienthudelem(client)");
        rig.CheckEqual(Mem<int>(rig, 1, GL.game_hudelem_s.clientNum), 1, "newclienthudelem: clientNum");
        r = rig.CallFn(0x005328b0, new T6HudRig.EntityArg(100));
        rig.CheckResult(r, Err("not a client"), "newclienthudelem(non-client)");
        r = rig.CallFn(0x005328b0, 5);
        rig.CheckResult(r, Err("type int is not an entity"), "newclienthudelem(int)");

        // newteamhudelem 004e2f40
        r = rig.CallFn(0x004e2f40, "allies");
        rig.Check(!r.Failed, "newteamhudelem(allies)");
        rig.CheckEqual(Mem<int>(rig, 2, GL.game_hudelem_s.team), 1, "newteamhudelem: allies team 1");
        rig.CallFn(0x004e2f40, "axis");
        rig.CheckEqual(Mem<int>(rig, 3, GL.game_hudelem_s.team), 2, "newteamhudelem: axis team 2");
        rig.CheckEqual(Mem<int>(rig, 3, GL.game_hudelem_s.clientNum), 0x3ff, "newteamhudelem: clientNum 0x3ff");
        r = rig.CallFn(0x004e2f40, "bogus");
        rig.CheckResult(r, Err("'bogus' is an illegal team string. Must be allies, axis, team3, team4, team5, team6, team7, team8, none, or spectator."),
            "newteamhudelem(bogus)");

        // newscorehudelem 005aaea0: type 7 for a client.
        r = rig.CallFn(0x005aaea0, new T6HudRig.EntityArg(0));
        rig.Check(!r.Failed, "newscorehudelem(client)");
        rig.CheckEqual(Mem<byte>(rig, 4, GL.hudelem_s.type), (byte)7, "newscorehudelem: type 7");
        rig.CheckResult(rig.CallFn(0x005aaea0, new T6HudRig.EntityArg(100)), Err("not a client"), "newscorehudelem(non-client)");

        // newdebughudelem 0042fe20
        rig.CheckResult(rig.CallFn(0x0042fe20), Err("Debug hudelems are not built into this exe"), "newdebughudelem");

        // out of hudelems: slots 0..4 are in use, fill the rest.
        int allocated = 5;
        while (allocated < T6ServerGame.MAX_HUDELEMS)
        {
            rig.CallFn(0x00495cf0);
            ++allocated;
        }
        rig.CheckResult(rig.CallFn(0x00495cf0), Err("out of hudelems"), "newhudelem with every slot in use");
        rig.CheckResult(rig.CallFn(0x004e2f40, "allies"), Err("out of hudelems"), "newteamhudelem with every slot in use");
        rig.CheckResult(rig.CallFn(0x005328b0, new T6HudRig.EntityArg(0)), Err("out of hudelems"), "newclienthudelem with every slot in use");
        try
        {
            rig.CallFn(0x005aaea0, new T6HudRig.EntityArg(0));
            rig.Check(false, "newscorehudelem with every slot in use traps");
        }
        catch (T6GameTrap trap)
        {
            rig.CheckEqual(trap.Address, 0x005aaed2u, "newscorehudelem with every slot in use: retail's NULL store is a loud trap");
        }
        g.HudElem_DestroyAll();
        for (int i = 0; i < T6ServerGame.MAX_HUDELEMS; ++i)
        {
            if (Mem<byte>(rig, i, GL.hudelem_s.type) != 0)
            {
                rig.Check(false, "DestroyAll leaves slot " + i);
                break;
            }
        }
    }

    // A fresh text elem at slot 0 of an emptied array.
    static T6HudRig.EntityArg NewElem(T6HudRig rig, int expectedSlot = 0)
    {
        rig.CallFn(0x00495cf0);
        return Elem(expectedSlot);
    }

    static void Fields(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        var e = NewElem(rig);
        // floats (generic F_FLOAT)
        foreach (string name in new[] { "x", "y", "z", "sort" })
        {
            rig.Check(!rig.SetField(e, Field(name), 1.5f).Failed, $"set {name}");
            rig.CheckResult(rig.GetField(e, Field(name)), "float:1.5", $"get {name}");
        }
        rig.CheckEqual(Mem<float>(rig, 0, GL.hudelem_s.sort), 1.5f, "sort stored at +0x40");

        // alpha (0082da10 / 0082da90): 0.5 * 255 = 127.5 + 2^-30 rounds up -> 128; clamps; the getter byte / 255 in float.
        rig.SetField(e, Field("alpha"), 0.5f);
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.color + 3), (byte)128, "alpha 0.5 -> 128");
        rig.CheckResult(rig.GetField(e, Field("alpha")), "float:0.5019608", "alpha getter");
        rig.SetField(e, Field("alpha"), 7.0f);
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.color + 3), (byte)255, "alpha 7 -> 255");
        rig.SetField(e, Field("alpha"), -3.0f);
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.color + 3), (byte)0, "alpha -3 -> 0");
        rig.SetField(e, Field("alpha"), 0.0005f);
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.color + 3), (byte)0, "alpha 0.0005 -> 0");
        rig.SetField(e, Field("alpha"), 0.998f);   // 254.49 -> 254
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.color + 3), (byte)254, "alpha 0.998 -> 254");
        rig.SetField(e, Field("alpha"), 1);        // an int parameter (fild)
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.color + 3), (byte)255, "alpha int 1 -> 255");
        rig.SetField(e, Field("alpha"), 0);
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.color + 3), (byte)0, "alpha int 0 -> 0");

        // color (0082d8a0 / 0082d9b0): r, g, b bytes; alpha untouched.
        rig.SetField(e, Field("alpha"), 1.0f);
        rig.SetField(e, Field("color"), new T6HudRig.VectorArg(1.0f, 0.5f, 0.0f));
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.color), (byte)255, "color r");
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.color + 1), (byte)128, "color g 0.5 -> 128");
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.color + 2), (byte)0, "color b");
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.color + 3), (byte)255, "color leaves alpha");
        rig.CheckResult(rig.GetField(e, Field("color")), "vector:(1, 0.5019608, 0)", "color getter");
        rig.SetField(e, Field("color"), new T6HudRig.VectorArg(2.0f, -1.0f, 0.25f));   // 63.75 -> 64
        rig.CheckEqual(Mem<uint>(rig, 0, GL.hudelem_s.color) & 0xffffff, 0x4000ffu, "color clamps 2 / -1 / 0.25 -> 255 / 0 / 64");

        // glowcolor / glowalpha (0082dac0 / 0082dbd0 / 0082dc30 / 0082dcb0)
        rig.SetField(e, Field("glowcolor"), new T6HudRig.VectorArg(0.0f, 1.0f, 0.5f));
        rig.SetField(e, Field("glowalpha"), 0.5f);
        rig.CheckEqual(Mem<uint>(rig, 0, GL.hudelem_s.glowColor), 0x8080ff00u, "glow colour bytes 0 / 255 / 128, alpha 128");
        rig.CheckResult(rig.GetField(e, Field("glowalpha")), "float:0.5019608", "glowalpha getter");
        rig.CheckResult(rig.GetField(e, Field("glowcolor")), "vector:(0, 1, 0.5019608)", "glowcolor getter");

        // fontscale (0082dce0): <= 0 is an error, above 4.2 stores 4.2f
        rig.SetField(e, Field("fontscale"), 2.0f);
        rig.CheckResult(rig.GetField(e, Field("fontscale")), "float:2", "fontscale 2");
        rig.CheckResult(rig.SetField(e, Field("fontscale"), 0.0f), Err("font scale was 0; should be > 0"), "fontscale 0");
        rig.CheckResult(rig.SetField(e, Field("fontscale"), -1.5f), Err("font scale was -1.5; should be > 0"), "fontscale -1.5");
        rig.SetField(e, Field("fontscale"), 9.0f);
        rig.CheckResult(rig.GetField(e, Field("fontscale")), "float:4.2", "fontscale 9 capped at 4.2");
        rig.SetField(e, Field("fontscale"), 4.2f);
        rig.CheckResult(rig.GetField(e, Field("fontscale")), "float:4.2", "fontscale 4.2 not above 4.2");

        // font (0082dd60 / 0082dd90): g_he_font
        rig.SetField(e, Field("font"), "big");
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.font), (byte)4, "font big -> 4");
        rig.CheckResult(rig.GetField(e, Field("font")), "string:big", "font getter");
        rig.SetField(e, Field("font"), "OBJECTIVE");
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.font), (byte)3, "font is case-insensitive");
        rig.CheckResult(rig.SetField(e, Field("font"), "nope"),
            Err("\"nope\" is not a valid value for hudelem field \"font\"\nShould be one of: default bigfixed smallfixed objective big small extrabig extrasmall"),
            "font invalid");

        // alignx / aligny share alignOrg (+0x72): mask 3 shift 2 / mask 3 shift 0; horzalign / vertalign share alignScreen (+0x73): mask 0xf shift 4 / 0
        rig.SetField(e, Field("alignx"), "center");
        rig.SetField(e, Field("aligny"), "bottom");
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.alignOrg), (byte)6, "alignx center + aligny bottom = 6");
        rig.CheckResult(rig.GetField(e, Field("alignx")), "string:center", "alignx getter");
        rig.CheckResult(rig.GetField(e, Field("aligny")), "string:bottom", "aligny getter");
        rig.SetField(e, Field("alignx"), "right");
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.alignOrg), (byte)10, "alignx right keeps aligny");
        rig.SetField(e, Field("horzalign"), "user_right");
        rig.SetField(e, Field("vertalign"), "middle");
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.alignScreen), (byte)0xa2, "horzalign user_right + vertalign middle = 0xa2");
        rig.CheckResult(rig.GetField(e, Field("horzalign")), "string:user_right", "horzalign getter");
        rig.CheckResult(rig.GetField(e, Field("vertalign")), "string:middle", "vertalign getter");
        rig.CheckResult(rig.SetField(e, Field("vertalign"), "left"),
            Err("\"left\" is not a valid value for hudelem field \"vertalign\"\nShould be one of: subtop top middle bottom fullscreen noscale alignto480 center_safearea user_top user_center user_bottom"),
            "vertalign invalid");

        // flags (+0x4c)
        (string name, uint bit)[] flags =
        [
            ("foreground", 0x1), ("hidewhendead", 0x2), ("hidewheninmenu", 0x4), ("hidewheninkillcam", 0x40),
            ("hidewhenindemo", 0x200), ("immunetodemogamehudsettings", 0x8000), ("immunetodemofreecamera", 0x10000),
            ("hidewhileremotecontrolling", 0x400), ("hidewheninscope", 0x2000), ("fadewhentargeted", 0x100),
            ("font3duseglowcolor", 0x20), ("showplayerteamhudelemtospectator", 0x20000),
        ];
        uint all = 0;
        foreach (var (name, bit) in flags)
        {
            rig.SetField(e, Field(name), 1);
            all |= bit;
            rig.CheckEqual(Mem<uint>(rig, 0, GL.hudelem_s.flags), all, $"flag {name} set");
            rig.CheckResult(rig.GetField(e, Field(name)), "int:1", $"flag {name} getter");
        }
        foreach (var (name, bit) in flags)
        {
            rig.SetField(e, Field(name), 0);
            all &= ~bit;
            rig.CheckEqual(Mem<uint>(rig, 0, GL.hudelem_s.flags), all, $"flag {name} cleared");
            rig.CheckResult(rig.GetField(e, Field(name)), "int:0", $"flag {name} getter cleared");
        }

        // fontstyle3d (0082cd50 / 0082cf20): bits 8 and 0x10
        rig.SetField(e, Field("fontstyle3d"), "shadowed");
        rig.CheckEqual(Mem<uint>(rig, 0, GL.hudelem_s.flags), 0x8u, "fontstyle3d shadowed");
        rig.CheckResult(rig.GetField(e, Field("fontstyle3d")), "string:shadowed", "fontstyle3d getter shadowed");
        rig.SetField(e, Field("fontstyle3d"), "shadowedmore");
        rig.CheckEqual(Mem<uint>(rig, 0, GL.hudelem_s.flags), 0x10u, "fontstyle3d shadowedmore");
        rig.CheckResult(rig.GetField(e, Field("fontstyle3d")), "string:shadowedmore", "fontstyle3d getter shadowedmore");
        rig.SetField(e, Field("fontstyle3d"), "normal");
        rig.CheckEqual(Mem<uint>(rig, 0, GL.hudelem_s.flags), 0u, "fontstyle3d normal");
        rig.CheckResult(rig.GetField(e, Field("fontstyle3d")), "string:normal", "fontstyle3d getter normal");
        rig.CheckResult(rig.SetField(e, Field("fontstyle3d"), "huge"),
            Err("unknown text style 'huge', should be normal, shadowed, or shadowedmore"), "fontstyle3d invalid");

        // archived (0082d860; generic getter int), ui3dwindow (0082e030 / 0082e050: signed byte)
        rig.SetField(e, Field("archived"), 0);
        rig.CheckEqual(Mem<int>(rig, 0, GL.game_hudelem_s.archived), 0, "archived stored");
        rig.CheckResult(rig.GetField(e, Field("archived")), "int:0", "archived getter");
        rig.SetField(e, Field("ui3dwindow"), 3);
        rig.CheckResult(rig.GetField(e, Field("ui3dwindow")), "int:3", "ui3dwindow 3");
        rig.SetField(e, Field("ui3dwindow"), 255);
        rig.CheckResult(rig.GetField(e, Field("ui3dwindow")), "int:-1", "ui3dwindow 255 reads as -1 (movsx)");

        // label (0082cc30): an istring through G_LocalizedStringIndex; the generic getter reads the word.
        string labelResult = SetIStringField(rig, 0, Field("label"), "HUDTEST_LABEL");
        rig.CheckEqual(labelResult, "ok", "label setter takes an istring");
        short label = Mem<short>(rig, 0, GL.hudelem_s.label);
        rig.Check(label > 0, "label is a configstring index");
        rig.CheckEqual(g.SV_GetConfigstring(0x1e8 + label), "HUDTEST_LABEL", "label configstring 0x1e8 + index");
        rig.CheckResult(rig.GetField(e, Field("label")), "int:" + label, "label getter");
        rig.CheckResult(rig.SetField(e, Field("label"), "plain"), Err("type string is not a localized string"), "label wants an istring");
    }

    // Scr_SetObjectField with an istring value (the rig's argument kinds have none): the value pushed as the VM would.
    static string SetIStringField(T6HudRig rig, int entnum, int fieldIndex, string text)
    {
        GscInstance inst = rig.Inst;
        scrVmPub_t vm = inst.gScrVmPub;
        int bottom = vm.top;
        inst.vmValues[++vm.top] = new VariableValue(VAR_ISTRING, inst.sl.SL_GetString([.. System.Text.Encoding.Latin1.GetBytes(text), 0], 0, 0xe));
        vm.outparamcount = 1;
        vm.inparamcount = 0;
        string result = "ok";
        try
        {
            if (!rig.Game.Scr_SetObjectField(1, entnum, fieldIndex))
                result = "no field";
        }
        catch (GscScriptErrorException)
        {
            result = "error:" + inst.gScrVarPub.error_message;
        }
        if (vm.outparamcount != 0)
            GscVm.Scr_ClearOutParams(inst);
        while (vm.top > bottom)
        {
            GscVariable.RemoveRefToValue(inst, inst.vmValues[vm.top].type, inst.vmValues[vm.top].u);
            --vm.top;
        }
        vm.inparamcount = 0;
        inst.gScrVarPub.error_message = null;
        inst.gScrVarPub.error_index = 0;
        vm.terminal_error = false;
        return result;
    }

    // ---- the unicorn oracle replay (Tools/hudelem_oracle.py -> GHudElemOracle.g.cs) ----

    internal static object ParseOracleArg(string token) => token[0] switch
    {
        'f' => BitConverter.UInt32BitsToSingle(Convert.ToUInt32(token[1..], 16)),
        'i' => int.Parse(token[1..], System.Globalization.CultureInfo.InvariantCulture),
        's' => token[1..],
        'v' => ParseVector(token[1..]),
        _ => throw new InvalidDataException("oracle argument " + token),
    };

    static T6HudRig.VectorArg ParseVector(string bits)
    {
        float[] c = [.. bits.Split(',').Select(b => BitConverter.UInt32BitsToSingle(Convert.ToUInt32(b, 16)))];
        return new T6HudRig.VectorArg(c[0], c[1], c[2]);
    }

    // The oracle prints floats / vectors as their bits; the rig prints them round-trip.
    internal static string OracleResultToRig(string result)
    {
        var c = System.Globalization.CultureInfo.InvariantCulture;
        if (result.StartsWith("float:", StringComparison.Ordinal))
            return "float:" + BitConverter.UInt32BitsToSingle(Convert.ToUInt32(result[6..], 16)).ToString("R", c);
        if (result.StartsWith("vector:", StringComparison.Ordinal))
        {
            float[] v = [.. result[7..].Split(',').Select(b => BitConverter.UInt32BitsToSingle(Convert.ToUInt32(b, 16)))];
            return $"vector:({v[0].ToString("R", c)}, {v[1].ToString("R", c)}, {v[2].ToString("R", c)})";
        }
        return result;
    }

    [HudSuite("hudelem-oracle")]
    static void OracleReplay(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        rig.ConnectPlayer(0, 1);
        rig.ConnectPlayer(1, 2);
        rig.CallFn(0x00495cf0);                       // slot 0 (the case's elem)
        uint he = g.HudElem(0);
        T6HudRig.EntityArg e = Elem(0);
        uint[] client = [T6GameMemory.Client(0), T6GameMemory.Client(1)];
        int mismatches = 0, cases = 0;
        foreach (var (kind, target, argTokens, level, blobHex, sound, expected) in HudElemOracle.Cases)
        {
            ++cases;
            byte[] blob = Convert.FromHexString(blobHex);
            blob.CopyTo(g.mem.Bytes(he, blob.Length));
            g.level_time = level;
            int clientNum = BitConverter.ToInt32(blob, 0x7c);
            for (int c = 0; c < 2; ++c)
                g.mem.U32(client[c] + (uint)GL.playerState_s.hudElemLastAssignedSoundID) = c == clientNum ? sound : 0;
            object[] args = [.. argTokens.Select(ParseOracleArg)];
            T6HudRig.Result r;
            if (kind == "method")
            {
                uint address = GscBuiltins.hudelem_methods.First(d => d.ActionString == target).ActionFunc;
                r = rig.CallMethod(address, e, args);
            }
            else
            {
                int index = Field(target);
                r = kind == "field-set" ? rig.SetField(e, index, args[0]) : rig.GetField(e, index);
            }
            string after = Convert.ToHexString(g.mem.Bytes(he, blob.Length)).ToLowerInvariant();
            uint ps = g.mem.U32(client[clientNum is 0 or 1 ? clientNum : 0] + (uint)GL.playerState_s.hudElemLastAssignedSoundID);
            string[] parts = expected.Split(" | ");
            string ourValue = r.ToString();
            string theirValue = OracleResultToRig(parts[0]);
            if (ourValue != theirValue || after != parts[1] || $"ps{ps:x8}" != parts[2])
            {
                ++mismatches;
                if (mismatches <= 12)
                    Console.WriteLine($"MISMATCH {kind} {target}({string.Join(", ", argTokens)}) level {level} sound {sound}: " +
                        $"t6mp '{theirValue}' ps {parts[2]} / port '{ourValue}' ps{ps:x8}" +
                        (after == parts[1] ? "" : Environment.NewLine + "  elem t6mp " + parts[1] + Environment.NewLine + "  elem port " + after));
            }
        }
        rig.CheckEqual(mismatches, 0, $"{cases} hud elem oracle cases ({HudElemOracle.Sha1}) equal t6mp's own callbacks");
        Console.WriteLine($"hudelem-oracle: {cases} cases, {mismatches} mismatches");
        g.HudElem_DestroyAll();
    }

    static T6HudRig.Result M(T6HudRig rig, uint address, int elem, params object[] args) =>
        rig.CallMethod(address, Elem(elem), args);

    static void Methods(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        g.level_time = 5000;
        var e0 = NewElem(rig, 0);                                   // a text elem
        rig.CallFn(0x005328b0, new T6HudRig.EntityArg(0));          // slot 1: a client elem (client 0)
        rig.CallFn(0x005aaea0, new T6HudRig.EntityArg(1));          // slot 2: a score elem (client 1)

        // class test
        rig.CheckResult(rig.CallMethod(0x0082e140, new T6HudRig.EntityArg(0), 1.0f), Err("not a hud element"), "method on a non-hudelem object");

        // settext 0082e440: type 1, text = G_LocalizedStringIndex of the 0x15-prefixed text; the resets
        Poke(rig, 0, GL.hudelem_s.width, 77);
        Poke(rig, 0, GL.hudelem_s.value, 9.0f);
        Poke(rig, 0, GL.hudelem_s.materialIndex, (byte)5);
        Poke(rig, 0, GL.hudelem_s.time, 1234);
        rig.Check(!M(rig, 0x0082e440, 0, "hello").Failed, "settext");
        short text = Mem<short>(rig, 0, GL.hudelem_s.text);
        rig.Check(text > 0, "settext: a configstring index");
        rig.CheckEqual(g.SV_GetConfigstring(0x1e8 + text), "\u0015hello", "settext: the configstring is 0x15 + text");
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.type), (byte)1, "settext: type 1");
        rig.CheckEqual(Mem<int>(rig, 0, GL.hudelem_s.width), 0, "settext: width / height reset");
        rig.CheckEqual(Mem<float>(rig, 0, GL.hudelem_s.value), 0.0f, "settext: value reset");
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.materialIndex), (byte)0, "settext: material reset");
        rig.CheckEqual(Mem<int>(rig, 0, GL.hudelem_s.time), 0, "settext: time reset");
        // clearalltextafterhudelem 0082e070: the strings after this elem's are cleared
        M(rig, 0x0082e440, 1, "after text one");
        M(rig, 0x0082e440, 2, "after text two");
        short t1 = Mem<short>(rig, 1, GL.hudelem_s.text), t2 = Mem<short>(rig, 2, GL.hudelem_s.text);
        rig.Check(t1 > text && t2 > t1, "later settext calls take later configstrings");
        rig.Check(!M(rig, 0x0082e070, 0).Failed, "clearalltextafterhudelem");
        rig.CheckEqual(g.SV_GetConfigstring(0x1e8 + text), "\u0015hello", "clearalltext keeps this elem's string");
        rig.CheckEqual(g.SV_GetConfigstring(0x1e8 + t1), "", "clearalltext clears the next string");
        rig.CheckEqual(g.SV_GetConfigstring(0x1e8 + t2), "", "clearalltext clears the following strings");
        Poke(rig, 0, GL.hudelem_s.text, (short)0);
        rig.CheckResult(M(rig, 0x0082e070, 0),
            Err("Hud elem doesn't reference any text.  Make sure to call setText before using clearAllTextAfterHudElem."), "clearalltext without text");

        // setvalue 0082e140
        M(rig, 0x0082e140, 0, 3.5f);
        rig.CheckEqual(Mem<float>(rig, 0, GL.hudelem_s.value), 3.5f, "setvalue: value");
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.type), (byte)2, "setvalue: type 2");
        rig.CallFn(0x005aaea0, new T6HudRig.EntityArg(1));          // slot 3: a score elem (slot 2 became text)
        M(rig, 0x0082e140, 3, 4);
        rig.CheckEqual(Mem<byte>(rig, 3, GL.hudelem_s.type), (byte)7, "setvalue: a score elem keeps type 7");
        rig.CheckEqual(Mem<float>(rig, 3, GL.hudelem_s.value), 4.0f, "setvalue: int parameter");

        // timers 0082e930 .. 0082e990 (SetTimer_Internal 0082e650): ms = (int)((double)(float)(t * 1000) + 0.49999999)
        M(rig, 0x0082e930, 0, 2.5f);
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.type), (byte)9, "settimer: type 9");
        rig.CheckEqual(Mem<int>(rig, 0, GL.hudelem_s.time), 7500, "settimer 2.5: level.time + 2500");
        M(rig, 0x0082e950, 0, 0.0f);
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.type), (byte)10, "settimerup: type 10 accepts 0");
        rig.CheckEqual(Mem<int>(rig, 0, GL.hudelem_s.time), 5000, "settimerup 0: level.time");
        M(rig, 0x0082e970, 0, 0.0004f);
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.type), (byte)11, "settenthstimer: type 11");
        rig.CheckEqual(Mem<int>(rig, 0, GL.hudelem_s.time), 5001, "settenthstimer 0.0004: 0.4 + 0.49999999 rounds to 1 ms");
        // 1.001f = 1.00100004673; * 1000 = 1001.00004673, stored as a float: 1001.00006104 (the nearest, 2^-14 apart); the
        // x87 add of 0.49999999 gives 1001.50006103 -> 1002 (retail's float round trip, not 1001)
        M(rig, 0x0082e990, 0, 1.001f);
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.type), (byte)12, "settenthstimerup: type 12");
        rig.CheckEqual(Mem<int>(rig, 0, GL.hudelem_s.time), 6002, "settenthstimerup 1.001: 1002 ms (the float round trip)");
        rig.CheckResult(M(rig, 0x0082e930, 0, 0.0f), Err("time 0 should be > 0"), "settimer 0");
        rig.CheckResult(M(rig, 0x0082e930, 0, -1.0f), Err("time -1 should be > 0"), "settimer -1");
        rig.CheckResult(M(rig, 0x0082e970, 0, 0.0f), Err("time 0 should be > 0"), "settenthstimer 0");
        rig.CheckResult(M(rig, 0x0082e990, 0, 0.0f), Err("time 0 should be > 0"), "settenthstimerup 0 (only type 10 accepts it)");
        rig.CheckEqual(Mem<int>(rig, 0, GL.hudelem_s.time), 6002, "a failed settimer leaves time");

        // clocks 0082e9b0 / 0082e9d0 (SetClock_Internal 0082e740)
        int white = g.G_MaterialIndex("white");
        rig.Check(!M(rig, 0x0082e9b0, 0, 5.0f, 10.0f, "white").Failed, "setclock");
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.type), (byte)13, "setclock: type 13");
        rig.CheckEqual(Mem<int>(rig, 0, GL.hudelem_s.time), 10000, "setclock: time");
        rig.CheckEqual(Mem<int>(rig, 0, GL.hudelem_s.duration), 10000, "setclock: duration");
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.materialIndex), (byte)white, "setclock: material");
        rig.CheckEqual(Mem<short>(rig, 0, GL.hudelem_s.width), (short)0, "setclock: 3 parameters leave width 0");
        rig.Check(!M(rig, 0x0082e9d0, 0, 0.0f, 5.0f, "white", 16, 32).Failed, "setclockup with width / height");
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.type), (byte)14, "setclockup: type 14");
        rig.CheckEqual(Mem<short>(rig, 0, GL.hudelem_s.width), (short)16, "setclockup: width");
        rig.CheckEqual(Mem<short>(rig, 0, GL.hudelem_s.height), (short)32, "setclockup: height");
        rig.CheckResult(M(rig, 0x0082e9b0, 0, 0.0f, 5.0f, "white"), Err("time 0 should be > 0"), "setclock 0");
        rig.CheckResult(M(rig, 0x0082e9b0, 0, 5.0f, 0.0f, "white"), Err("duration 0 should be > 0"), "setclock duration 0");
        rig.CheckResult(M(rig, 0x0082e9b0, 0, 5.0f, 5.0f, "white", -1, 2), Err("width -1 < 0"), "setclock width -1");
        rig.CheckResult(M(rig, 0x0082e9b0, 0, 5.0f, 5.0f, "white", 1, -2), Err("height -2 < 0"), "setclock height -2");

        // setshader 0082e4f0
        Poke(rig, 0, GL.hudelem_s.text, (short)9);
        rig.Check(!M(rig, 0x0082e4f0, 0, "white").Failed, "setshader(name)");
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.type), (byte)8, "setshader: type 8");
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.materialIndex), (byte)white, "setshader: material");
        rig.CheckEqual(Mem<short>(rig, 0, GL.hudelem_s.text), (short)0, "setshader: text reset");
        M(rig, 0x0082e4f0, 0, "white", 40, 20);
        rig.CheckEqual(Mem<short>(rig, 0, GL.hudelem_s.width), (short)40, "setshader: width");
        rig.CheckEqual(Mem<short>(rig, 0, GL.hudelem_s.height), (short)20, "setshader: height");
        rig.CheckResult(M(rig, 0x0082e4f0, 0, "white", 40), Err("USAGE: <hudelem> setShader(\"materialname\"[, optional_width, optional_height]);"), "setshader with 2 parameters");
        rig.CheckResult(M(rig, 0x0082e4f0, 0, "white", -4, 20), Err("width -4 < 0"), "setshader width -4");
        rig.CheckResult(M(rig, 0x0082e4f0, 0, "white", 4, -20), Err("height -20 < 0"), "setshader height -20");

        // setwaypoint 0082e9f0
        M(rig, 0x0082e9f0, 0, 7);
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.type), (byte)15, "setwaypoint: type 15");
        rig.CheckEqual(Mem<float>(rig, 0, GL.hudelem_s.value), 7.0f, "setwaypoint: value");
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.offscreenMaterialIdx), (byte)0, "setwaypoint(1): no offscreen material");
        M(rig, 0x0082e9f0, 0, 8, "white", 3, 1);
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.offscreenMaterialIdx), (byte)white, "setwaypoint: offscreen material");
        rig.CheckEqual(Mem<int>(rig, 0, GL.hudelem_s.time), 3, "setwaypoint: time");
        rig.CheckEqual(Mem<uint>(rig, 0, GL.hudelem_s.flags) & 0x1000, 0x1000u, "setwaypoint: flag 0x1000");

        // fadeovertime 0082eb00: fadeTime = (int)((double)(t * 1000f) + 2^-30) as a word; the start time; fromColor = the lerp
        Poke(rig, 0, GL.hudelem_s.color, 0xffffffffu);
        g.level_time = 5000;
        M(rig, 0x0082eb00, 0, 1.0f);
        rig.CheckEqual(Mem<short>(rig, 0, GL.hudelem_s.fadeTime), (short)1000, "fadeovertime 1");
        rig.CheckEqual(Mem<int>(rig, 0, GL.hudelem_s.fadeStartTime), 5000, "fadeovertime: start time");
        rig.CheckEqual(Mem<uint>(rig, 0, GL.hudelem_s.fromColor), 0xffffffffu, "fadeovertime: no fade running: from = colour");
        Poke(rig, 0, GL.hudelem_s.color + 3, (byte)0);            // fade the alpha to 0 ...
        g.level_time = 5500;                                       // ... half way through the 1000 ms fade
        M(rig, 0x0082eb00, 0, 2.0f);
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.fromColor + 3), (byte)127, "fadeovertime: lerped from alpha (255 + (0 - 255) * 0.5 = 127.5 -> 127)");
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.fromColor), (byte)255, "fadeovertime: lerped from r");
        rig.CheckEqual(Mem<short>(rig, 0, GL.hudelem_s.fadeTime), (short)2000, "fadeovertime 2");
        g.level_time = 5000;
        M(rig, 0x0082eb00, 0, 0.0005f);   // 0.0005f * 1000f = 0.5 in float; + 2^-30 -> rounds to 1
        rig.CheckEqual(Mem<short>(rig, 0, GL.hudelem_s.fadeTime), (short)1, "fadeovertime 0.0005: 0.5 + 2^-30 rounds to 1");
        rig.CheckResult(M(rig, 0x0082eb00, 0, 0.0f), Err("fade time 0 <= 0"), "fadeovertime 0");
        rig.CheckResult(M(rig, 0x0082eb00, 0, -2.0f), Err("fade time -2 <= 0"), "fadeovertime -2");
        rig.CheckResult(M(rig, 0x0082eb00, 0, 61.0f), Err("fade time 61 > 60"), "fadeovertime 61");
        rig.Check(!M(rig, 0x0082eb00, 0, 60.0f).Failed, "fadeovertime 60 is allowed");
        rig.CheckEqual(Mem<short>(rig, 0, GL.hudelem_s.fadeTime), unchecked((short)60000), "fadeovertime 60: the 16-bit time word wraps (60000 as a short)");

        // scaleovertime 0082ece0
        Poke(rig, 0, GL.hudelem_s.width, (short)0);
        Poke(rig, 0, GL.hudelem_s.height, (short)0);
        M(rig, 0x0082ece0, 0, 1.0f, 100, 50);
        rig.CheckEqual(Mem<short>(rig, 0, GL.hudelem_s.scaleTime), (short)1000, "scaleovertime: time");
        rig.CheckEqual(Mem<short>(rig, 0, GL.hudelem_s.width), (short)100, "scaleovertime: width");
        rig.CheckEqual(Mem<short>(rig, 0, GL.hudelem_s.height), (short)50, "scaleovertime: height");
        rig.CheckEqual(Mem<int>(rig, 0, GL.hudelem_s.scaleStartTime), 5000, "scaleovertime: start");
        M(rig, 0x0082ece0, 0, 2.0f, 200, 80);
        rig.CheckEqual(Mem<short>(rig, 0, GL.hudelem_s.fromWidth), (short)100, "scaleovertime: fromWidth is the old width");
        rig.CheckEqual(Mem<short>(rig, 0, GL.hudelem_s.fromHeight), (short)50, "scaleovertime: fromHeight is the old height");
        rig.CheckResult(M(rig, 0x0082ece0, 0, 0.0f, 1, 1), Err("scale time 0 <= 0"), "scaleovertime 0");
        rig.CheckResult(M(rig, 0x0082ece0, 0, 99.0f, 1, 1), Err("scale time 99 > 60"), "scaleovertime 99");

        // moveovertime 0082edf0
        Poke(rig, 0, GL.hudelem_s.x, 12.5f);
        Poke(rig, 0, GL.hudelem_s.y, -3.0f);
        Poke(rig, 0, GL.hudelem_s.alignOrg, (byte)6);
        Poke(rig, 0, GL.hudelem_s.alignScreen, (byte)0xa2);
        M(rig, 0x0082edf0, 0, 1.5f);
        rig.CheckEqual(Mem<float>(rig, 0, GL.hudelem_s.fromX), 12.5f, "moveovertime: fromX");
        rig.CheckEqual(Mem<float>(rig, 0, GL.hudelem_s.fromY), -3.0f, "moveovertime: fromY");
        rig.CheckEqual(Mem<short>(rig, 0, GL.hudelem_s.moveTime), (short)1500, "moveovertime: time");
        rig.CheckEqual(Mem<int>(rig, 0, GL.hudelem_s.moveStartTime), 5000, "moveovertime: start");
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.fromAlignOrg), (byte)6, "moveovertime: fromAlignOrg");
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.fromAlignScreen), (byte)0xa2, "moveovertime: fromAlignScreen");
        rig.CheckResult(M(rig, 0x0082edf0, 0, 0.0f), Err("move time 0 <= 0"), "moveovertime 0");
        rig.CheckResult(M(rig, 0x0082edf0, 0, 61.0f), Err("move time 61 > 60"), "moveovertime 61");

        // changefontscaleovertime 0082ebf0
        Poke(rig, 0, GL.hudelem_s.fontScale, 2.0f);
        Poke(rig, 0, GL.hudelem_s.fromFontScale, 1.0f);
        Poke(rig, 0, GL.hudelem_s.fontScaleTime, (short)0);
        M(rig, 0x0082ebf0, 0, 1.0f);
        rig.CheckEqual(Mem<float>(rig, 0, GL.hudelem_s.fromFontScale), 2.0f, "changefontscaleovertime: no change running: from = scale");
        rig.CheckEqual(Mem<short>(rig, 0, GL.hudelem_s.fontScaleTime), (short)1000, "changefontscaleovertime: time");
        Poke(rig, 0, GL.hudelem_s.fontScale, 4.0f);
        g.level_time = 5250;                                      // a quarter into the 1000 ms change from 2 to 4 ...
        Poke(rig, 0, GL.hudelem_s.fromFontScale, 2.0f);
        M(rig, 0x0082ebf0, 0, 1.0f);
        rig.CheckEqual(Mem<float>(rig, 0, GL.hudelem_s.fromFontScale), 2.5f, "changefontscaleovertime: from = 2 + (4 - 2) * 0.25");
        g.level_time = 5000;
        rig.CheckResult(M(rig, 0x0082ebf0, 0, 0.0f), Err("scale time 0 <= 0"), "changefontscaleovertime 0");
        rig.CheckResult(M(rig, 0x0082ebf0, 0, 61.0f), Err("scale time 61 > 60"), "changefontscaleovertime 61");

        // setpulsefx 0082eef0: the client's hudElemLastAssignedSoundID cycles 1..31
        rig.CheckResult(M(rig, 0x0082eef0, 0, 10, 20, 30), Err("SetPulseFX called on a non-client entity hud element\n"), "setpulsefx on a non-client elem");
        rig.CheckEqual(Mem<short>(rig, 0, GL.hudelem_s.fxLetterTime), (short)10, "setpulsefx: letter time stored before the client test");
        rig.CheckEqual(Mem<int>(rig, 0, GL.hudelem_s.fxBirthTime), 5000, "setpulsefx: birth time");
        for (int expected = 1; expected <= 31; ++expected)
        {
            rig.Check(!M(rig, 0x0082eef0, 1, 10, 20, 30).Failed, $"setpulsefx #{expected}");
            rig.CheckEqual(Mem<byte>(rig, 1, GL.hudelem_s.soundID), (byte)expected, $"setpulsefx sound id {expected}");
        }
        M(rig, 0x0082eef0, 1, 10, 20, 30);
        rig.CheckEqual(Mem<byte>(rig, 1, GL.hudelem_s.soundID), (byte)1, "setpulsefx: after 31 the id wraps to 1");
        rig.CheckResult(M(rig, 0x0082eef0, 1, -1, 20, 30), Err("Time (-1) must be greater than zero."), "setpulsefx negative letter time");
        rig.CheckResult(M(rig, 0x0082eef0, 1, 1, -2, 30), Err("Time (-2) must be greater than zero."), "setpulsefx negative decay start");
        rig.CheckResult(M(rig, 0x0082eef0, 1, 1, 2, -3), Err("Time (-3) must be greater than zero."), "setpulsefx negative decay duration");

        // setcod7decodefx 0082f020 / settypewriterfx 0082f210 / setredactfx 0082f100
        Poke(rig, 0, GL.hudelem_s.flags, 0u);
        M(rig, 0x0082f020, 0, 1, 2, 3);
        rig.CheckEqual(Mem<uint>(rig, 0, GL.hudelem_s.flags), 0x800u, "setcod7decodefx: flag 0x800");
        rig.CheckEqual(Mem<short>(rig, 0, GL.hudelem_s.fxLetterTime), (short)1, "setcod7decodefx: letter time");
        rig.CheckEqual(Mem<short>(rig, 0, GL.hudelem_s.fxDecayStartTime), (short)2, "setcod7decodefx: decay start");
        rig.CheckEqual(Mem<short>(rig, 0, GL.hudelem_s.fxDecayDuration), (short)3, "setcod7decodefx: decay duration");
        M(rig, 0x0082f210, 0, 4, 5, 6);
        rig.CheckEqual(Mem<uint>(rig, 0, GL.hudelem_s.flags), 0x4800u, "settypewriterfx: flag 0x4000");
        rig.CheckEqual(Mem<short>(rig, 0, GL.hudelem_s.fxLetterTime), (short)4, "settypewriterfx: letter time");
        rig.CheckResult(M(rig, 0x0082f210, 0, 1, -7, 3), Err("Time (-7) must be greater than zero."), "settypewriterfx negative");
        M(rig, 0x0082f100, 0, 1, 2, 3, 4);
        rig.CheckEqual(Mem<uint>(rig, 0, GL.hudelem_s.flags), 0x4880u, "setredactfx: flag 0x80");
        rig.CheckEqual(Mem<short>(rig, 0, GL.hudelem_s.fxDecayStartTime), (short)1, "setredactfx: decay start");
        rig.CheckEqual(Mem<short>(rig, 0, GL.hudelem_s.fxDecayDuration), (short)2, "setredactfx: decay duration");
        rig.CheckEqual(Mem<short>(rig, 0, GL.hudelem_s.fxRedactDecayStartTime), (short)3, "setredactfx: redact decay start");
        rig.CheckEqual(Mem<short>(rig, 0, GL.hudelem_s.fxRedactDecayDuration), (short)4, "setredactfx: redact decay duration");
        rig.CheckResult(M(rig, 0x0082f100, 0, 1, 2, 3, -4), Err("Time (-4) must be greater than zero."), "setredactfx negative redact duration");

        // setperks 0082eab0 / settargetent 0082e600 / cleartargetent 0082e0f0
        M(rig, 0x0082eab0, 0, new T6HudRig.EntityArg(1));
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.type), (byte)16, "setperks: type 16");
        rig.CheckEqual(Mem<short>(rig, 0, GL.hudelem_s.targetEntNum), (short)1, "setperks: target entity");
        M(rig, 0x0082e0f0, 0);
        rig.CheckEqual(Mem<short>(rig, 0, GL.hudelem_s.targetEntNum), (short)0x3ff, "cleartargetent");
        M(rig, 0x0082e600, 0, new T6HudRig.EntityArg(2));
        rig.CheckEqual(Mem<short>(rig, 0, GL.hudelem_s.targetEntNum), (short)2, "settargetent");
        rig.CheckResult(M(rig, 0x0082e600, 0, 3), Err("type int is not an entity"), "settargetent(int)");

        // setplayernamestring 0082e260: t6mp returns quietly for a non-client entity
        Poke(rig, 0, GL.hudelem_s.type, (byte)1);
        M(rig, 0x0082e260, 0, new T6HudRig.EntityArg(100));
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.type), (byte)1, "setplayernamestring(non-client): unchanged, no message");
        M(rig, 0x0082e260, 0, new T6HudRig.EntityArg(1));
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.type), (byte)3, "setplayernamestring: type 3");
        rig.CheckEqual(Mem<float>(rig, 0, GL.hudelem_s.value), 1.0f, "setplayernamestring: value is the entity number");

        // setgametypestring 0082e2f0: the gametype list from maps/mp/gametypes/_gametypes.txt
        M(rig, 0x0082e2f0, 0, "notagametype");
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.type), (byte)3, "setgametypestring(unknown): nothing happens");
        M(rig, 0x0082e2f0, 0, "tdm");
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.type), (byte)5, "setgametypestring(tdm): type 5");
        rig.CheckEqual(Mem<float>(rig, 0, GL.hudelem_s.value), 20.0f, "setgametypestring: value 20");
        rig.CheckEqual(g.SV_GetConfigstring(0x14), "tdm", "setgametypestring: configstring 0x14");

        // setmapnamestring 0082e3a0: SV_MapExists needs the file system (documented trap 00677160)
        try
        {
            M(rig, 0x0082e3a0, 0, "mp_raid");
            rig.Check(false, "setmapnamestring traps at SV_MapExists");
        }
        catch (T6GameTrap trap)
        {
            rig.CheckEqual(trap.Address, 0x00677160u, "setmapnamestring: SV_MapExists is a loud trap");
        }

        // gettextwidth 004c1f30
        rig.CheckResult(M(rig, 0x004c1f30, 0), Err("GetTextWidth called on a non text type hud elem"), "gettextwidth on a non-text elem");
        Poke(rig, 0, GL.hudelem_s.type, (byte)1);
        try
        {
            M(rig, 0x004c1f30, 0);
            rig.Check(false, "gettextwidth on a text elem traps");
        }
        catch (T6GameTrap trap)
        {
            rig.CheckEqual(trap.Address, 0x00434570u, "gettextwidth: the font width is a loud trap");
        }

        // setwargamedata 00909e90: the shared stub
        rig.Check(!M(rig, 0x00909e90, 0, 1).Failed, "setwargamedata is the empty stub");

        // reset 0082e1d0 (HudElem_SetDefaults 0082ca20)
        Poke(rig, 0, GL.hudelem_s.color, 0x01020304u);
        Poke(rig, 0, GL.hudelem_s.x, 9.0f);
        Poke(rig, 0, GL.hudelem_s.fontScale, 3.0f);
        Poke(rig, 0, GL.hudelem_s.flags, 0xffffu);
        Poke(rig, 0, GL.hudelem_s.offscreenMaterialIdx, (byte)9);
        Poke(rig, 0, GL.hudelem_s.fxRedactDecayDuration, (short)9);
        M(rig, 0x0082e1d0, 0);
        rig.CheckEqual(Mem<uint>(rig, 0, GL.hudelem_s.color), 0xffffffffu, "reset: colour");
        rig.CheckEqual(Mem<float>(rig, 0, GL.hudelem_s.x), 0.0f, "reset: x");
        rig.CheckEqual(Mem<float>(rig, 0, GL.hudelem_s.fontScale), 1.0f, "reset: font scale");
        rig.CheckEqual(Mem<uint>(rig, 0, GL.hudelem_s.flags), 0u, "reset: flags");
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.type), (byte)1, "reset: type 1");
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.offscreenMaterialIdx), (byte)9, "reset keeps offscreenMaterialIdx (not in 0082ca20)");
        rig.CheckEqual(Mem<short>(rig, 0, GL.hudelem_s.fxRedactDecayDuration), (short)9, "reset keeps the redact decay times");
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.ui3dWindow), (byte)0xff, "reset: ui3dWindow 0xff");

        // destroy 0082e210: the type is cleared and the "death" notify path runs; the slot is reusable
        M(rig, 0x0082e210, 0);
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.type), (byte)0, "destroy: type 0");
        rig.CallFn(0x00495cf0);
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.type), (byte)1, "a destroyed slot is allocated again");
    }

    static void Poke<T>(T6HudRig rig, int index, int offset, T value) where T : unmanaged =>
        rig.Game.HudMember<T>(Slot(rig, index), offset) = value;

    static void Update(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        uint client0 = T6GameMemory.Client(0), client1 = T6GameMemory.Client(1);
        // slot 0: everyone, archived; slot 1: allies only, archived; slot 2: client 1 only, not archived; slot 3: axis
        // team, not archived; slot 4: client 0 only, archived (marker values in sort tell them apart)
        rig.CallFn(0x00495cf0);
        rig.CallFn(0x004e2f40, "allies");
        rig.CallFn(0x005328b0, new T6HudRig.EntityArg(1));
        rig.CallFn(0x004e2f40, "axis");
        rig.CallFn(0x005328b0, new T6HudRig.EntityArg(0));
        for (int i = 0; i < 5; ++i)
            Poke(rig, i, GL.hudelem_s.sort, (float)(i + 1));
        Poke(rig, 2, GL.game_hudelem_s.archived, 0);
        Poke(rig, 3, GL.game_hudelem_s.archived, 0);

        // junk in the destination slots that must be cleared
        const int archival = 0x1b00, current = 0xbfc, size = GL.hudelem_s.Size;
        g.mem.U8(client0 + (uint)(archival + 3 * size + GL.hudelem_s.type)) = 9;
        g.mem.U8(client0 + (uint)(current + 2 * size + GL.hudelem_s.type)) = 9;
        g.mem.U8(client0 + (uint)(archival + 5 * size + GL.hudelem_s.type)) = 0;   // a gap: the clear stops at the first free slot
        g.mem.U8(client0 + (uint)(archival + 6 * size + GL.hudelem_s.type)) = 9;

        g.HudElem_UpdateClient(client0, 0, 3);
        float SortAt(uint client, int baseOffset, int n) => g.mem.F32(client + (uint)(baseOffset + n * size + GL.hudelem_s.sort));
        byte TypeAt(uint client, int baseOffset, int n) => g.mem.U8(client + (uint)(baseOffset + n * size + GL.hudelem_s.type));
        // client 0 (allies): archived: slot 0 (everyone), slot 1 (allies), slot 4 (its own)
        rig.CheckEqual(SortAt(client0, archival, 0), 1.0f, "client 0 archival[0] = everyone's elem");
        rig.CheckEqual(SortAt(client0, archival, 1), 2.0f, "client 0 archival[1] = the allies elem");
        rig.CheckEqual(SortAt(client0, archival, 2), 5.0f, "client 0 archival[2] = its own elem");
        rig.CheckEqual(TypeAt(client0, archival, 3), (byte)0, "client 0 archival[3] cleared (was in use)");
        rig.CheckEqual(TypeAt(client0, archival, 6), (byte)9, "client 0 archival: the clear stops at the first free slot");
        // current: none for client 0 (the non-archived elems are client 1's and the axis team's)
        rig.CheckEqual(TypeAt(client0, current, 0), (byte)0, "client 0 current[0] empty");
        rig.CheckEqual(TypeAt(client0, current, 2), (byte)9, "client 0 current: the clear stops at the first free slot (slot 0), stale slot 2 stays");

        // client 1 (axis): archived: slot 0; current: slot 2 (its own), slot 3 (axis)
        g.HudElem_UpdateClient(client1, 1, 3);
        rig.CheckEqual(SortAt(client1, archival, 0), 1.0f, "client 1 archival[0] = everyone's elem");
        rig.CheckEqual(TypeAt(client1, archival, 1), (byte)0, "client 1 archival[1] empty (allies elem hidden)");
        rig.CheckEqual(SortAt(client1, current, 0), 3.0f, "client 1 current[0] = its own non-archived elem");
        rig.CheckEqual(SortAt(client1, current, 1), 4.0f, "client 1 current[1] = the axis elem");
        // the copy is the whole 0x7c bytes
        rig.Check(g.mem.Bytes(client1 + (uint)(current + 1 * size), size).SequenceEqual(g.mem.Bytes(g.HudElem(3), size)),
            "the elem is copied byte for byte");

        // mode bits: archival only leaves current alone
        g.mem.U8(client1 + (uint)(current + 5 * size + GL.hudelem_s.type)) = 9;
        g.HudElem_UpdateClient(client1, 1, 1);
        rig.CheckEqual(TypeAt(client1, current, 5), (byte)9, "mode 1 does not touch current");

        // the per-frame entry point: every client slot in use (0, 1, 2)
        g.mem.Clear(client0 + (uint)archival, 31 * size);
        g.G_UpdateHudElemsToClients();
        rig.CheckEqual(SortAt(client0, archival, 2), 5.0f, "G_UpdateHudElemsToClients updates client 0");
        rig.CheckEqual(SortAt(client1, current, 1), 4.0f, "G_UpdateHudElemsToClients updates client 1");

        // the 31-element limit
        g.HudElem_DestroyAll();
        for (int i = 0; i < 40; ++i)
            rig.CallFn(0x00495cf0);
        for (int i = 0; i < 40; ++i)
            Poke(rig, i, GL.hudelem_s.sort, (float)(i + 1));
        g.HudElem_UpdateClient(client0, 0, 3);
        rig.CheckEqual(SortAt(client0, archival, 30), 31.0f, "the 31st elem is the last copied");
        rig.CheckEqual(TypeAt(client0, current, 0), (byte)0, "no current elems");
        rig.CheckEqual(g.mem.U8(client0 + (uint)(archival + 31 * size)), (byte)0, "archival[31] (the next member) is not written");
    }

    static void Lifetime(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        rig.CallFn(0x005328b0, new T6HudRig.EntityArg(0));     // slot 0: client 0
        rig.CallFn(0x005328b0, new T6HudRig.EntityArg(1));     // slot 1: client 1
        rig.CallFn(0x004e2f40, "allies");                      // slot 2: a team elem (clientNum 0x3ff)
        g.HudElem_ClientDisconnect(T6GameMemory.Ent(0));
        rig.CheckEqual(Mem<byte>(rig, 0, GL.hudelem_s.type), (byte)0, "ClientDisconnect destroys the client's elem");
        rig.CheckEqual(Mem<byte>(rig, 1, GL.hudelem_s.type), (byte)1, "ClientDisconnect keeps other clients' elems");
        rig.CheckEqual(Mem<byte>(rig, 2, GL.hudelem_s.type), (byte)1, "ClientDisconnect keeps team elems");
        g.HudElem_DestroyAll();
        rig.CheckEqual(Mem<byte>(rig, 1, GL.hudelem_s.type), (byte)0, "DestroyAll");
        rig.CheckEqual(Mem<int>(rig, 2, GL.game_hudelem_s.team), 0, "DestroyAll zeroes the array");
    }
}
