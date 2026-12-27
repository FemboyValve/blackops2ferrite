using T6.Content.Gsc;
using T6.Content.Loader;
using VD = T6.Content.Loader.L.VehicleDef;
using VH = T6.Game.GL.vehicle_t;

namespace T6.Game;

// ============================================================================
// hud suite "vehicle-fields" (BlackOps2CSharpTests hud <install> <map> vehicle-fields): the vehicle script fields
// (GVehicleFields.cs) against the t6mp table 00c71418 and its accessors 0045df40 / 00500600: every one of the 60 fields
// is read and written; the expected values are the vehicle_t members / VehicleDef members the table names.
// ============================================================================

internal static class GVehicleFieldsTests
{
    static int Field(string name)
    {
        for (int i = 0; i < GameFields.VehicleFields.Length; ++i)
        {
            if (GameFields.VehicleFields[i].Name == name)
                return i | 0x8000;
        }
        throw new InvalidOperationException($"no vehicle field '{name}'");
    }

    static string Fl(float value) => "float:" + value.ToString("R", System.Globalization.CultureInfo.InvariantCulture);

    [HudSuite("vehicle-fields")]
    static void Fields(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        var mem = g.mem;
        var z = g.Database.Memory;
        rig.ConnectPlayer(0, 1);
        rig.CheckEqual(GameFields.VehicleFields.Length, 60, "the table has 60 fields");
        string? defName = GVehicleMethodsTests.DefOfType(g, 6, 3) ?? GVehicleMethodsTests.DefOfType(g, 0, 1, 2, 4, 5);
        rig.Check(defName != null, $"a VehicleDef is loaded: {defName}");
        if (defName == null)
            return;
        var (ent, veh) = GVehicleMethodsTests.Vehicle(rig, 62, defName);
        var self = new T6HudRig.EntityArg(62);
        uint def = g.VehicleDefs.Def(mem.I16(veh + VH.defIndex));

        // An entity that is no vehicle: a read pushes nothing, a write is refused (Scr_SetEntityField answers 0).
        rig.CheckResult(rig.GetField(new T6HudRig.EntityArg(0), Field("vehspeed")), "none", "vehspeed of a player");

        // ---- vehicle_t members without callbacks ----
        mem.F32(veh + VH.speed) = 123.5f;
        rig.CheckResult(rig.GetField(self, Field("vehspeed")), Fl(123.5f), "vehspeed (+0x4f4)");
        mem.F32(veh + VH.phys + GL.vehicle_physic_t.vel) = 1.0f;
        mem.F32(veh + VH.phys + GL.vehicle_physic_t.vel + 4) = 2.0f;
        mem.F32(veh + VH.phys + GL.vehicle_physic_t.vel + 8) = 3.0f;
        rig.CheckResult(rig.GetField(self, Field("velocity")), "vector:(1, 2, 3)", "velocity (+0x20c)");
        rig.CheckResult(rig.SetField(self, Field("turretrotscale"), 0.25f), "none", "turretrotscale = 0.25");
        rig.CheckEqual(mem.F32(veh + VH.turretRotScale), 0.25f, "turretRotScale (+0x300)");
        rig.CheckResult(rig.GetField(self, Field("turretrotscale")), Fl(0.25f), "turretrotscale");
        foreach (var (name, offset) in new (string, int)[]
        {
            ("modelswapdelay", VH.modelSwapDelay), ("deathquakescale", VH.deathQuakeScale), ("deathquakeduration", VH.deathQuakeDuration),
            ("deathquakeradius", VH.deathQuakeRadius), ("pathwidth", VH.pathPos + GL.vehicle_pathpos_t.width),
            ("drivebysoundtime0", 0x1258), ("drivebysoundtime1", 0x125c),
        })
        {
            mem.F32(veh + (uint)offset) = 4.5f + offset;
            rig.CheckResult(rig.GetField(self, Field(name)), Fl(4.5f + offset), $"{name} (+0x{offset:x})");
            rig.CheckResult(rig.SetField(self, Field(name), 1.0f), $"error:vehicle field {name} is read-only", $"{name} is read-only");
        }
        foreach (var (name, offset) in new (string, int)[] { ("oneexhaust", VH.oneExhaust), ("addtocompass", VH.addToCompass) })
        {
            mem.I32(veh + (uint)offset) = 7;
            rig.CheckResult(rig.GetField(self, Field(name)), "int:7", $"{name} (+0x{offset:x})");
            rig.CheckResult(rig.SetField(self, Field(name), 1), $"error:vehicle field {name} is read-only", $"{name} is read-only");
        }
        for (uint i = 0; i < 3; ++i)
        {
            mem.F32(veh + VH.pathPos + GL.vehicle_pathpos_t.origin + i * 4) = 10.0f + i;
            mem.F32(veh + VH.pathPos + GL.vehicle_pathpos_t.lookPos + i * 4) = 20.0f + i;
        }
        rig.CheckResult(rig.GetField(self, Field("pathpos")), "vector:(10, 11, 12)", "pathpos (+0x28)");
        rig.CheckResult(rig.GetField(self, Field("pathlookpos")), "vector:(20, 21, 22)", "pathlookpos (+0x40)");
        rig.CheckResult(rig.SetField(self, Field("pathpos"), new T6HudRig.VectorArg(0, 0, 0)), "error:vehicle field pathpos is read-only", "pathpos is read-only");
        rig.CheckResult(rig.SetField(self, Field("vehspeed"), 1.0f), "error:vehicle field vehspeed is read-only", "vehspeed is read-only");
        rig.CheckResult(rig.SetField(self, Field("velocity"), new T6HudRig.VectorArg(0, 0, 0)), "error:vehicle field velocity is read-only", "velocity is read-only");
        // The writable members.
        foreach (var (name, offset) in new (string, int)[]
        {
            ("pathwidthlookaheadfrac", VH.pathPos + GL.vehicle_pathpos_t.widthLookAheadFrac), ("heliheightlockoffset", VH.heliHeightLockOffset),
            ("vehmaxsightdistsqrd", 0x1268), ("vehhighlyawareradius", 0x136c),
        })
        {
            rig.CheckResult(rig.SetField(self, Field(name), 6.25f), "none", $"{name} = 6.25");
            rig.CheckEqual(mem.F32(veh + (uint)offset), 6.25f, $"{name} writes +0x{offset:x}");
            rig.CheckResult(rig.GetField(self, Field(name)), Fl(6.25f), name);
        }
        foreach (var (name, offset) in new (string, int)[] { ("vehsightlatency", 0x1330), ("vehignoreclosefoliage", 0x126c) })
        {
            rig.CheckResult(rig.SetField(self, Field(name), 250), "none", $"{name} = 250");
            rig.CheckEqual(mem.I32(veh + (uint)offset), 250, $"{name} writes +0x{offset:x}");
            rig.CheckResult(rig.GetField(self, Field(name)), "int:250", name);
        }
        // The sight cosines: 0..1, outside is a script error that leaves the member.
        foreach (var (name, offset) in new (string, int)[] { ("vehfovcosine", 0x1264), ("vehfovcosinebusy", 0x132c) })
        {
            rig.CheckResult(rig.SetField(self, Field(name), 0.5f), "none", $"{name} = 0.5");
            rig.CheckEqual(mem.F32(veh + (uint)offset), 0.5f, $"{name} writes +0x{offset:x}");
            rig.CheckResult(rig.SetField(self, Field(name), 1.5f), $"error:vehicle field {name} clamped from 1.5 to 1\n", $"{name} = 1.5");
            rig.CheckResult(rig.SetField(self, Field(name), -0.25f), $"error:vehicle field {name} clamped from -0.25 to 0\n", $"{name} = -0.25");
            rig.CheckEqual(mem.F32(veh + (uint)offset), 0.5f, "the error leaves the member");
            rig.CheckResult(rig.GetField(self, Field(name)), Fl(0.5f), name);
        }
        // The bit flags of vehicle_t.flags (+0x2d0).
        mem.I32(veh + VH.flags) = 0;
        foreach (var (name, bit) in new (string, int)[] { ("vehdontejectoccupantsondeath", 0x100), ("vehcheckforpredictedcrash", 0x1000), ("vehaircraftcollisionenabled", 0x2000) })
        {
            rig.CheckResult(rig.GetField(self, Field(name)), "int:0", $"{name} clear");
            rig.CheckResult(rig.SetField(self, Field(name), 1), "none", $"{name} = 1");
            rig.CheckEqual(mem.I32(veh + VH.flags) & bit, bit, $"{name} sets flags bit 0x{bit:x}");
            rig.CheckResult(rig.GetField(self, Field(name)), "int:1", $"{name} set");
            rig.CheckResult(rig.SetField(self, Field(name), 0), "none", $"{name} = 0");
            rig.CheckEqual(mem.I32(veh + VH.flags) & bit, 0, $"{name} clears the bit");
        }
        rig.CheckResult(rig.GetField(self, Field("vehonpath")), "int:0", "vehonpath off a path");
        mem.I32(veh + VH.flags) |= 2;
        rig.CheckResult(rig.GetField(self, Field("vehonpath")), "int:1", "vehonpath (flags bit 2)");
        rig.CheckResult(rig.SetField(self, Field("vehonpath"), 0), "error:vehicle field vehonpath is read-only", "vehonpath is read-only");

        // pathdistancetraveled: 0 off a node path; on a custom path 0; on a node path it reads the node store (pending).
        mem.I32(veh + VH.flags) &= ~2;
        rig.CheckResult(rig.GetField(self, Field("pathdistancetraveled")), "float:0", "pathdistancetraveled off a path");
        mem.I32(veh + VH.flags) |= 2;
        mem.U32(veh + VH.pathPos + GL.vehicle_pathpos_t.customPath) = 1;
        rig.CheckResult(rig.GetField(self, Field("pathdistancetraveled")), "float:0", "pathdistancetraveled on a custom path");
        mem.U32(veh + VH.pathPos + GL.vehicle_pathpos_t.customPath) = 0;
        {
            // On a node path: s_nodes[pathPos.nodeIdx].length (+0x3c) * pathPos.frac + pathPos.distanceTraveled (00587019).
            uint node = g.VP_GetNode(0);
            float savedLength = mem.F32(node + 0x3c);
            mem.I16(veh + VH.pathPos + GL.vehicle_pathpos_t.nodeIdx) = 0;
            mem.F32(node + 0x3c) = 200.0f;
            mem.F32(veh + VH.pathPos + GL.vehicle_pathpos_t.frac) = 0.25f;
            mem.F32(veh + VH.pathPos + GL.vehicle_pathpos_t.distanceTraveled) = 10.0f;
            rig.CheckResult(rig.GetField(self, Field("pathdistancetraveled")), "float:60", "pathdistancetraveled on a node path: length * frac + distanceTraveled");
            mem.F32(node + 0x3c) = savedLength;
            mem.I16(veh + VH.pathPos + GL.vehicle_pathpos_t.nodeIdx) = -1;
            mem.F32(veh + VH.pathPos + GL.vehicle_pathpos_t.frac) = 0.0f;
            mem.F32(veh + VH.pathPos + GL.vehicle_pathpos_t.distanceTraveled) = 0.0f;
        }
        mem.I32(veh + VH.flags) &= ~2;
        rig.CheckResult(rig.SetField(self, Field("pathdistancetraveled"), 1.0f), "error:vehicle field pathdistancetraveled is read-only", "pathdistancetraveled is read-only");

        // ---- vteam ----
        rig.CheckResult(rig.SetField(self, Field("vteam"), "axis"), "none", "vteam = axis");
        rig.CheckEqual(mem.I32(veh + VH.team), 2, "veh->team (+0x2d4)");
        rig.CheckEqual(mem.U16(ent + GE.s_lerp + GL.LerpEntityState.faction) & 0xf, 2, "the low nibble of s.lerp.faction is the team");
        rig.CheckResult(rig.GetField(self, Field("vteam")), "string:axis", "vteam");
        mem.U16(ent + GE.s_lerp + GL.LerpEntityState.faction) = 0x57;
        rig.CheckResult(rig.SetField(self, Field("vteam"), "allies"), "none", "vteam = allies");
        rig.CheckEqual((int)mem.U16(ent + GE.s_lerp + GL.LerpEntityState.faction), 0x51, "the owner nibbles of the faction stay");
        rig.Check(rig.SetField(self, Field("vteam"), "bogus").Error?.Contains("illegal team string", StringComparison.Ordinal) == true, "vteam = an illegal team");

        // ---- the VehicleDef fields (0040ab10 and the custom getters), all read-only ----
        string[] classes = ["4 wheel", "motorcycle", "tank", "plane", "boat", "artillery", "helicopter"];
        rig.CheckResult(rig.GetField(self, Field("vehicleclass")), "string:" + classes[z.U16(def + VD.type)], "vehicleclass names the def's type");
        rig.CheckResult(rig.SetField(self, Field("vehicleclass"), "tank"), "error:vehicle field vehicleclass is read-only", "vehicleclass is read-only");
        rig.CheckResult(rig.GetField(self, Field("vehicletype")), "string:" + defName, "vehicletype is the def's name");
        foreach (var (name, offset) in new (string, int)[]
        {
            ("radiusdamagemin", VD.radiusDamageMin), ("radiusdamagemax", VD.radiusDamageMax), ("radiusdamageradius", VD.radiusDamageRadius),
            ("rumblescale", VD.rumbleScale), ("rumbleduration", VD.rumbleDuration), ("rumbleradius", VD.rumbleRadius),
            ("rumblebasetime", VD.rumbleBaseTime), ("rumbleadditionaltime", VD.rumbleAdditionalTime),
        })
        {
            rig.CheckResult(rig.GetField(self, Field(name)), Fl(z.F32(def + (uint)offset)), $"{name} (def +0x{offset:x})");
            rig.CheckResult(rig.SetField(self, Field(name), 1.0f), $"error:vehicle field {name} is read-only", $"{name} is read-only");
        }
        foreach (var (name, offset) in new (string, int)[]
        {
            ("healthdefault", VD.healthDefault), ("healthmin", VD.healthMin), ("healthmax", VD.healthMax), ("isphysicsvehicle", VD.isNitrous),
        })
        {
            rig.CheckResult(rig.GetField(self, Field(name)), $"int:{z.I32(def + (uint)offset)}", $"{name} (def +0x{offset:x})");
            rig.CheckResult(rig.SetField(self, Field(name), 1), $"error:vehicle field {name} is read-only", $"{name} is read-only");
        }
        foreach (var (name, offset) in new (string, int)[]
        {
            ("vehmodel", VD.model), ("vehmodelenemy", VD.enemyModel), ("deathmodel", VD.deathModel), ("vehviewmodel", VD.viewModel),
        })
        {
            uint model = z.U32(def + (uint)offset);
            rig.CheckResult(rig.GetField(self, Field(name)), model == 0 ? "undefined" : "string:" + z.CString(z.U32(model)), $"{name}: the model's name, undefined for none");
            rig.CheckResult(rig.SetField(self, Field(name), "x"), $"error:vehicle field {name} is read-only", $"{name} is read-only");
        }
        foreach (var (name, offset) in new (string, int)[]
        {
            ("exhaustfxname", VD.exhaustFx), ("deathfxname", VD.deathFx), ("friendlylightfxname", VD.friendlyLightFx), ("enemylightfxname", VD.enemyLightFx),
        })
        {
            uint fx = z.U32(def + (uint)offset);
            rig.CheckResult(rig.GetField(self, Field(name)), "string:" + (fx == 0 ? "" : z.CString(z.U32(fx))), $"{name}: the effect's name, \"\" for none");
        }
        foreach (var (name, offset) in new (string, int)[]
        {
            ("deathfxtag", VD.deathFxTag), ("friendlylightfxtag", VD.friendlyLightFxTag), ("enemylightfxtag", VD.enemyLightFxTag),
        })
        {
            ushort s = z.U16(def + (uint)offset);
            rig.CheckResult(rig.GetField(self, Field(name)), s == 0 ? "none" : "string:" + g.Database.ScriptString(s), $"{name}: the script string, nothing for the null string");
        }
        foreach (var (name, offset) in new (string, int)[]
        {
            ("deathfxsound", VD.deathFxSound), ("shootshock", VD.shootShock), ("shootrumble", VD.shootRumble), ("rumbletype", VD.rumbleType),
            ("turretweapon", VD.turretWeapon),
        })
        {
            uint text = z.U32(def + (uint)offset);
            if (text == 0)
            {
                string? at = null;
                try
                {
                    rig.GetField(self, Field(name));
                }
                catch (T6GameTrap e)
                {
                    at = $"{e.Address:x8}";
                }
                rig.CheckEqual(at, "004b6e4e", $"{name}: a NULL char * is a loud trap");
            }
            else
                rig.CheckResult(rig.GetField(self, Field(name)), "string:" + z.CString(text), $"{name} (def +0x{offset:x})");
        }
        var tread = rig.GetField(self, Field("treadfxnamearray"));
        rig.Check(tread.Error == null && tread.Pushed == 1 && tread.Value.StartsWith("object", StringComparison.Ordinal), $"treadfxnamearray is an array: {tread}");
        rig.CheckResult(rig.SetField(self, Field("treadfxnamearray"), 1), "error:vehicle field treadfxnamearray is read-only", "treadfxnamearray is read-only");
        var light = rig.GetField(self, Field("lightfxnamearray"));
        rig.Check(light.Error == null && light.Pushed == 1 && light.Value.StartsWith("object", StringComparison.Ordinal), $"lightfxnamearray is an array: {light}");

        // ---- vehicletype's setter (005f4430): veh->defIndex only ----
        string? other = g.Database.AssetsOfType(XAssetType.VehicleDef).Where(a => !a.IsReference && !a.IsDefault && a.Header != 0 && a.Name != defName)
            .Select(a => a.Name).OrderBy(n => n, StringComparer.Ordinal).FirstOrDefault();
        if (other != null)
        {
            int was = g.level_initializing;
            g.level_initializing = 1;
            int otherIndex = g.VehicleDefs.VEH_GetDefFromName(other);
            g.level_initializing = was;
            byte entIndex = mem.U8(ent + GL.gentity_t.s + GL.entityState_s.un2 + 2);
            rig.CheckResult(rig.SetField(self, Field("vehicletype"), other), "none", $"vehicletype = {other}");
            rig.CheckEqual((int)mem.I16(veh + VH.defIndex), otherIndex, "veh->defIndex takes the def");
            rig.CheckEqual(mem.U8(ent + GL.gentity_t.s + GL.entityState_s.un2 + 2), entIndex, "the entity's def index byte is not touched");
            rig.CheckResult(rig.GetField(self, Field("vehicletype")), "string:" + defName, "vehicletype still reads the entity's def");
        }

        // Every field has a path: none is a "not ported" trap.
        int traps = 0;
        for (int i = 0; i < GameFields.VehicleFields.Length; ++i)
        {
            try
            {
                rig.GetField(self, i | 0x8000);
            }
            catch (T6GameTrap e) when (e.Address == 0x004b6e4e)
            {
            }
            catch (T6GameTrap)
            {
                ++traps;
            }
        }
        rig.CheckEqual(traps, 0, "no vehicle field getter is an unported trap");
    }
}
