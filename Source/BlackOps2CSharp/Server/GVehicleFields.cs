using T6.Content.Gsc;
using VD = T6.Content.Loader.L.VehicleDef;
using VH = T6.Game.GL.vehicle_t;
using VPP = T6.Game.GL.vehicle_pathpos_t;

namespace T6.Game;

// ============================================================================
// The vehicle script fields (Docs/T6VehiclePort.md, group 4): the entity field class 0x8000, t6mp table 00c71418
// (GameFields.VehicleFields: 60 entries of constId, ofs, size, type, whichbits, setter, getter), read through
// Scr_GetVehicleField (t6mp 0045df40, from Scr_GetEntityField 0048d6b0) and written through Scr_SetVehicleField
// (00500600, from Scr_SetEntityField 0085bfdc). A field without a callback is a member of the entity's vehicle_t; the
// read-only def fields go through 0040ab10, which reads the VehicleDef (zone memory) of the entity's s.un2 def index.
// ============================================================================

internal sealed partial class T6ServerGame
{
    static int VehFieldOfs(T6FieldEntry e) => (int)e.Words[1];
    static fieldtype_t VehFieldType(T6FieldEntry e) => (fieldtype_t)e.Words[3];
    static uint VehFieldWhichbits(T6FieldEntry e) => e.Words[4];
    static uint VehFieldSetter(T6FieldEntry e) => e.Words[5];
    static uint VehFieldGetter(T6FieldEntry e) => e.Words[6];

    /// <summary>The vehicle class names by VehicleDef.type (the t6mp string table 010495bc; the cgame's vehicleclass
    /// 007bcc20 reads the same table).</summary>
    internal static readonly string[] s_vehicleClassNames = ["4 wheel", "motorcycle", "tank", "plane", "boat", "artillery", "helicopter"];

    /// <summary>treadfxnamearray's entries in the order t6mp 00606b50 adds them: the VehicleDef offset of the effect and
    /// the scr_const member that keys it. The cgame getter (t6mp 007bcc80, t6zm 007bc290) adds the same 29 in the same
    /// order (capstone: identical offsets and scr_const slots).</summary>
    internal static readonly (int DefOffset, string Key)[] s_vehicleTreadFxKeys =
    [
        (0x398, "asphalt"), (0x344, "bark"), (0x348, "brick"), (0x34c, "carpet"), (0x39c, "ceramic"), (0x350, "cloth"),
        (0x354, "concrete"), (0x3a8, "cushion"), (0x340, "none"), (0x358, "dirt"), (0x35c, "flesh"), (0x360, "foliage"),
        (0x3ac, "fruit"), (0x364, "glass"), (0x368, "grass"), (0x36c, "gravel"), (0x370, "ice"), (0x374, "metal"),
        (0x378, "mud"), (0x3b0, "paintedmetal"), (0x37c, "paper"), (0x380, "plaster"), (0x3a0, "plastic"), (0x384, "rock"),
        (0x3a4, "rubber"), (0x388, "sand"), (0x38c, "snow"), (0x390, "water"), (0x394, "wood"),
    ];

    /// <summary>t6mp 006d08a0: bg_vehicleDefs[the entity's s.un2 vehicle def index byte (+0x92)].</summary>
    uint VehicleDefOfEntity(uint ent) => VehicleDefs.Def(mem.U8(ent + GL.gentity_t.s + GL.entityState_s.un2 + 2));

    // ===== t6mp 0045df40: Scr_GetVehicleField(ent, index) =====
    // The field's getter when it has one, else (an entity with a vehicle) the generic read of the vehicle_t member.
    void Scr_GetVehicleField(uint ent, int index)
    {
        T6FieldEntry f = GameFields.VehicleFields[index];
        uint getter = VehFieldGetter(f);
        uint veh = VehicleOf(ent);
        switch (getter)
        {
            case 0:
                if (veh != 0)
                    GScr_GetGenericField(veh, VehFieldType(f), VehFieldOfs(f), VehFieldWhichbits(f));
                return;
            case 0x0065b030:                                                                    // vehicleclass
            {
                short type = Database.Memory.I16(VehicleDefOfEntity(ent) + VD.type);
                if ((uint)type >= (uint)s_vehicleClassNames.Length)
                    throw Trap(0x0065b030, $"vehicleclass: VehicleDef.type {type} is outside the class name table");
                GscVm.Scr_AddString(inst, B(s_vehicleClassNames[type]));
                return;
            }
            case 0x0040ab10:                                                                    // a VehicleDef member
                VehicleDef_GetGenericField(inst, VehicleDefOfEntity(ent), VehFieldType(f), VehFieldOfs(f), f.Name);
                return;
            case 0x00606b50:                                                                    // treadfxnamearray
            {
                var z = Database.Memory;
                uint def = VehicleDefOfEntity(ent);
                GscVm.Scr_MakeArray(inst);
                foreach (var (offset, key) in s_vehicleTreadFxKeys)
                {
                    uint fx = z.U32(def + (uint)offset);
                    if (fx == 0)
                        continue;
                    GscVm.Scr_AddString(inst, B(z.CString(z.U32(fx))));
                    GscVm.Scr_AddArrayStringIndexed(inst, scr_const[key]);                      // 006b3090
                }
                return;
            }
            case 0x005ddf00:                                                                    // lightfxnamearray
            {
                var z = Database.Memory;
                uint def = VehicleDefOfEntity(ent);
                GscVm.Scr_MakeArray(inst);
                for (uint i = 0; i < 4; ++i)
                {
                    uint fx = z.U32(def + VD.lightFx + i * 4);
                    if (fx == 0)
                        continue;
                    GscVm.Scr_AddString(inst, B(z.CString(z.U32(fx))));
                    GscVm.Scr_AddArray(inst);
                }
                return;
            }
            case 0x005e83b0:                                                                    // vteam
                if (veh != 0)
                    Scr_AddTeam(mem.I32(veh + VH.team));                                        // 005999b0
                return;
            case 0x00586fe0:                                                                    // pathdistancetraveled
                VehicleScr_GetPathDistanceTraveled(veh);
                return;
            default:
                throw Trap(getter, $"vehicle field '{f.Name}' getter is not ported");
        }
    }

    // ===== t6mp 00586fe0: pathdistancetraveled's getter =====
    // A vehicle on a node path (flags bit 2, no custom and no AI path): the current node's length (+0x3c) * pathPos.frac
    // + pathPos.distanceTraveled; else 0.
    void VehicleScr_GetPathDistanceTraveled(uint veh)
    {
        if (veh == 0 || (mem.I32(veh + VH.flags) & VEH_FLAG_ON_PATH) == 0 || mem.U32(veh + VH.pathPos + VPP.customPath) != 0
            || mem.U32(veh + VH.pathPos + VPP.aiPath) != 0)
        {
            GscVm.Scr_AddFloat(inst, 0.0f);
            return;
        }
        float traveled = mem.F32(veh + VH.pathPos + VPP.distanceTraveled);
        uint node = VP_GetNode(mem.I16(veh + VH.pathPos + VPP.nodeIdx));                        // 00587019 00579e50
        GscVm.Scr_AddFloat(inst, mem.F32(node + VN_length) * mem.F32(veh + VH.pathPos + VPP.frac) + traveled);
    }

    // ===== t6mp 0040ab10 -> GScr_GetGenericField (006af070) -> Scr_GetGenericField (004b6e30) over a VehicleDef =====
    // The def is zone memory: int / float members as they are; a char * (type 4) through Scr_AddString; a script string
    // (type 5) when it is not the null string; an XModel * (type 18): its name, undefined for none; an FxEffectDef *
    // (type 20): its name, "" for none.
    // The cgame's def fields (t6mp 007bcbb0, cent field records) reach the same 004b6e30 with whichbits 0, so the
    // instance is a parameter.
    internal void VehicleDef_GetGenericField(GscInstance inst, uint def, fieldtype_t type, int ofs, string field)
    {
        var z = Database.Memory;
        uint a = def + (uint)ofs;
        switch (type)
        {
            case fieldtype_t.F_INT:
                GscVm.Scr_AddInt(inst, z.I32(a));
                return;
            case fieldtype_t.F_FLOAT:
                GscVm.Scr_AddFloat(inst, z.F32(a));
                return;
            case fieldtype_t.F_LSTRING:
            {
                uint text = z.U32(a);
                if (text == 0)
                    throw Trap(0x004b6e4e, $"vehicle field '{field}': a NULL char * (retail hands NULL to Scr_AddString)");
                GscVm.Scr_AddString(inst, B(z.CString(text)));
                return;
            }
            case fieldtype_t.F_STRING:
            {
                ushort s = z.U16(a);
                if (s != 0)
                    GscVm.Scr_AddString(inst, B(Database.ScriptString(s)));                     // 004b6e86 0066b740
                return;
            }
            case fieldtype_t.F_XMODEL:
            {
                uint model = z.U32(a);
                if (model == 0)
                    GscVm.Scr_AddUndefined(inst);                                               // 004b6ffc 004099d0
                else
                    GscVm.Scr_AddString(inst, B(z.CString(z.U32(model))));                      // 004b6fe0 00ae68d0
                return;
            }
            case fieldtype_t.F_FX:
            {
                uint fx = z.U32(a);
                GscVm.Scr_AddString(inst, B(fx == 0 ? "" : z.CString(z.U32(fx))));
                return;
            }
            default:
                throw Trap(0x0040ab10, $"vehicle field '{field}': a VehicleDef member of type {type}");
        }
    }

    // ===== t6mp 00500600: Scr_SetVehicleField(ent, index) =====
    // The field's setter when it has one, else (an entity with a vehicle) the generic write of the vehicle_t member.
    void Scr_SetVehicleField(uint ent, int index)
    {
        T6FieldEntry f = GameFields.VehicleFields[index];
        uint veh = VehicleOf(ent);
        switch (VehFieldSetter(f))
        {
            case 0:
                if (veh != 0)
                    GScr_SetGenericField(veh, VehFieldType(f), VehFieldOfs(f), VehFieldWhichbits(f));   // 00500634 007059d0
                return;
            case 0x00550a30:                                                                    // read-only
                GscVm.Scr_Error(inst, $"vehicle field {f.Name} is read-only", false);
                return;
            case 0x005f4430:                                                                    // vehicletype
            {
                // The name (Scr_GetString 0054e990) through VEH_GetDefFromName (00491af0) into veh->defIndex (+0x2cc) as
                // it comes (the entity's s.un2 def index is not touched, unlike setvehicletype).
                string name = ParamString(0);
                if (veh != 0)
                    mem.I16(veh + VH.defIndex) = (short)VehicleDefs.VEH_GetDefFromName(name);
                return;
            }
            case 0x006fec80:                                                                    // vteam
            {
                // veh->team (+0x2d4) = Scr_GetTeam(0) (00617b30); the entity's sentient takes it (006f3850); the low nibble
                // of s.lerp.faction (entity +0x7a) becomes the team.
                if (veh == 0)
                    return;
                int team = Scr_GetTeam(0);
                mem.I32(veh + VH.team) = team;
                SetSentientTeam(ent, team);
                uint faction = ent + GE.s_lerp + GL.LerpEntityState.faction;
                mem.U16(faction) = (ushort)((mem.U16(faction) & 0xfff0) | (ushort)mem.I32(veh + VH.team));
                return;
            }
            case 0x0063d030:                                                                    // a cosine: 0..1
            {
                // Above 1: the script error "vehicle field %s clamped from %g to 1\n"; below 0: "... to 0\n" (the error
                // leaves the field as it was); else the value into the vehicle_t member.
                float value = (float)GscVm.Scr_GetFloat(inst, 0);
                if (value > 1.0f)
                {
                    GscVm.Scr_Error(inst, GscFormat.va("vehicle field %s clamped from %g to 1\n", f.Name, (double)value), false);
                    value = 1.0f;
                }
                else if (0.0f > value)
                {
                    GscVm.Scr_Error(inst, GscFormat.va("vehicle field %s clamped from %g to 0\n", f.Name, (double)value), false);
                    value = 0.0f;
                }
                mem.F32(veh + (uint)VehFieldOfs(f)) = value;
                return;
            }
            default:
                throw Trap(VehFieldSetter(f), $"vehicle field '{f.Name}' setter is not ported");
        }
    }
}
