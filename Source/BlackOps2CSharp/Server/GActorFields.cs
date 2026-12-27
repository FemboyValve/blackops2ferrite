using T6.Content;
using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // WorldObject/sentient tables have six words after the name: canonical id,
    // offset, size, type, setter, getter. Unlike clients they have no whichbits.
    // Paired ZM tables c7bbc8/c7e110 match MP's names/member/type/size sequence.
    // Callback keys below identify the shared MP table entries; ZM routines
    // were independently checked at 8fe7d0/8fe880/8fe930/9106a0.
    static int AiFieldOffset(T6FieldEntry field) => (int)field.Words[1];
    static fieldtype_t AiFieldType(T6FieldEntry field) => (fieldtype_t)field.Words[3];

    void Scr_GetActorField(uint actor, int index)
    {
        T6FieldEntry field = GameFields.ActorFields[index];
        if (field.Words[5] == 0)
        {
            GScr_GetGenericField(actor, AiFieldType(field), AiFieldOffset(field), 0);
            return;
        }
        switch (field.Name)
        {
            case "isdog": GscVm.Scr_AddInt(inst, mem.I32(actor + 0xc) is 0 or 3 ? 1 : 0); return;
            case "isbigdog": GscVm.Scr_AddInt(inst, mem.I32(actor + 0xc) == 1 ? 1 : 0); return;
            case "type":
            {
                // 008fff00 ActorScr_GetSpecies (00799cf0): Scr_AddConstString(*g_AISpeciesNames[actor->species]), the table
                // the setter reads (dog, bigdog, zombie, zombie_dog). Retail indexes the 4-entry table unchecked.
                int species = mem.I32(actor + 0xc);
                string[] names = ["dog", "bigdog", "zombie", "zombie_dog"];
                if ((uint)species >= (uint)names.Length)
                    throw Trap(field.Words[5], $"ActorScr_GetSpecies: species {species} reads past g_AISpeciesNames[4]");
                GscVm.Scr_AddConstString(inst, scr_const[names[species]]);
                return;
            }
            case "alertlevel":
                GscVm.Scr_AddConstString(inst, scr_const[ActorAlertLevelNames[mem.I32(actor + 0xa00)]]);
                return;
            case "lastenemysightpos":
                if (mem.U8(actor + 0x408) != 0)
                    GscVm.Scr_AddVector(inst, [mem.F32(actor + 0x40c), mem.F32(actor + 0x410), mem.F32(actor + 0x414)]);
                return;
            case "ignoretriggers": case "pushable": case "ikpriority": case "noplayermeleeblood":
                GscVm.Scr_AddInt(inst, (mem.U32(actor) & ActorFieldFlagMask(field.Name)) != 0 ? 1 : 0);
                return;
            case "groundtype":
            {
                // t6zm 008fecc0: Physics.groundType (+1bb8) as its surface name (Com_SurfaceTypeToName 00693de0); none pushes nothing.
                int groundType = mem.I32(actor + 0x1bb8);
                if (groundType != 0) AddString(T6SurfaceTypes.SurfaceTypeName(groundType));      // 008fece3 006b3960
                return;
            }
            default: throw Trap(field.Words[5], $"actor field '{field.Name}' getter owner is not ported");
        }
    }

    void Scr_SetActorField(uint actor, int index)
    {
        T6FieldEntry field = GameFields.ActorFields[index];
        uint setter = field.Words[4];
        if (setter == 0)
        {
            GScr_SetGenericField(actor, AiFieldType(field), AiFieldOffset(field), 0);
            return;
        }
        // Paired ZM callbacks 8fea50/8fee30/8fefc0 and 8fecf0..8fee10.
        // All VM conversions finish before publishing actor storage.
        switch (field.Name)
        {
            case "alertlevel":
            {
                uint token = GscVm.Scr_GetConstString(inst, 0);
                for (int level = 0; level < ActorAlertLevelNames.Length; ++level)
                    if (token == scr_const[ActorAlertLevelNames[level]])
                    {
                        mem.I32(actor + 0xa00) = level;
                        return;
                    }
                GscVm.Scr_Error(inst, $"unknown alert level '{S(sl.SL_ConvertToString(token))}'\n", false);
                return;
            }
            case "lastenemysightpos":
            {
                if (GscVm.Scr_GetType(inst, 0) == 0)
                {
                    mem.U8(actor + 0x408) = 0;
                    return;
                }
                Span<float> position = stackalloc float[3];
                GscVm.Scr_GetVector(inst, 0, position);
                for (uint i = 0; i < 3; ++i)
                    mem.F32(actor + 0x40c + i * 4) = position[(int)i];
                mem.U8(actor + 0x408) = 1;
                return;
            }
            case "pathrandompercent":
                mem.I32(actor + 0x944) = Math.Clamp(GscVm.Scr_GetInt(inst, 0), 0, 200);
                return;
            case "ignoretriggers": case "pushable": case "ikpriority": case "noplayermeleeblood":
            {
                bool enabled = GscVm.Scr_GetInt(inst, 0) != 0;
                uint mask = ActorFieldFlagMask(field.Name);
                mem.U32(actor) = (mem.U32(actor) & ~mask) | (enabled ? mask : 0);
                return;
            }
            case "type":
            {
                // t6zm 008fe690: the species by name (table d65f88: dog, bigdog, zombie, zombie_dog), mirrored into the
                // entity state (+58); a big dog's entity is flagged 0x800; the DObj is rebuilt for the new species.
                uint token = GscVm.Scr_GetConstString(inst, 0);
                string[] names = ["dog", "bigdog", "zombie", "zombie_dog"];
                for (int species = 0; species < names.Length; ++species)
                    if (token == scr_const[names[species]])
                    {
                        uint ent = mem.U32(actor + 4);
                        mem.I32(actor + 0xc) = species;
                        mem.I32(ent + 0x58) = (byte)species;
                        if (mem.I32(ent + 0x58) == 1)
                            mem.U32(ent + GE.flags) |= 0x800;
                        G_DObjUpdate(ent);                                                      // 008fe6fd 00684b50
                        return;
                    }
                GscVm.Scr_Error(inst, $"unknown type '{S(sl.SL_ConvertToString(token))}', should be human, dog, bigdog, zombie, zombie_dog\n", false);
                return;
            }
            case "goalradius":
            {
                // t6zm 008fe960 -> 00446b50: the script goal's radius, at least 4.
                float radius = (float)GscVm.Scr_GetFloat(inst, 0);
                if (0f > radius)
                    GscVm.Scr_ParamError(inst, 0, "radius must be >= 0");
                mem.F32(actor + 0xb60 + 0x18) = 4f > radius ? 4f : radius;
                return;
            }
            case "goalheight":
            {
                // t6zm 008fe9b0 -> 00442780: the script goal's height, at least 80.
                float height = (float)GscVm.Scr_GetFloat(inst, 0);
                mem.F32(actor + 0xb60 + 0x1c) = 80f > height ? 80f : height;
                return;
            }
            case "pacifistwait":
                // t6zm 008fe9d0: seconds to milliseconds: the float product plus 2^-30 (bdf9a8), x87 fistp (round to nearest).
                mem.I32(actor + (uint)AiFieldOffset(field)) =
                    (int)Math.Round((double)(float)((float)GscVm.Scr_GetFloat(inst, 0) * 1000f) + BitConverter.Int64BitsToDouble(0x3e10000000000000),
                        MidpointRounding.ToEven);
                return;
            case "maxfaceenemydist":
            {
                // t6zm 008fe8e0: stored squared.
                float distance = (float)GscVm.Scr_GetFloat(inst, 0);
                mem.F32(actor + (uint)AiFieldOffset(field)) = distance * distance;
                return;
            }
            case "fixednode":
                // t6zm 008fef00: the flag, and the fixed-node safety check is redone (+9bc = INT_MIN).
                mem.U8(actor + 0xb8f) = GscVm.Scr_GetInt(inst, 0) != 0 ? (byte)1 : (byte)0;
                mem.I32(actor + 0x9bc) = int.MinValue;
                return;
            case "combatmode":
            {
                // t6zm 008feae0: the mode by name; the ambush modes (3, 4) set +a14.
                uint token = GscVm.Scr_GetConstString(inst, 0);
                string[] modes = ["cover", "no_cover", "only_cover", "ambush", "ambush_nodes_only", "exposed_nodes_only", "any_exposed_nodes_only"];
                int mode = Array.FindIndex(modes, name => token == scr_const[name]);
                if (mode >= 0)
                    mem.I32(actor + 0xa04) = mode;
                else
                    GscVm.Scr_Error(inst, $"unknown combat mode '{S(sl.SL_ConvertToString(token))}', should be cover, no_cover, ambush_nodes_only, ambush, exposed_nodes_only or any_exposed_nodes_only\n", false);
                int current = mem.I32(actor + 0xa04);
                mem.U8(actor + 0xa14) = current is 3 or 4 ? (byte)1 : (byte)0;
                return;
            }
        }
        // Actual readonly callback rejects mutation before touching memory.
        if (setter == 0x00900120)
        {
            GscVm.Scr_Error(inst, $"actor field {field.Name} is read-only", false);
            return;
        }
        // The paired error paths report a VM error; they do not silently accept
        // out-of-range values. Invalid setters remain behind explicit callbacks.
        if (setter == 0x008fffc0 || setter == 0x00900070)
        {
            float value = (float)GscVm.Scr_GetFloat(inst, 0);
            if (value < 0f || (setter == 0x008fffc0 && value > 1f))
            {
                GscVm.Scr_Error(inst, $"actor field {field.Name} clamped from {value:g} to {(value < 0f ? 0 : 1)}\n", false);
                return;
            }
            mem.F32(actor + (uint)AiFieldOffset(field)) = value;
            return;
        }
        throw Trap(setter, $"actor field '{field.Name}' setter owner is not ported");
    }

    // Authenticated enum table d65fb0 refers to mutable scr_const tokens,
    // initialized as asleep, noncombat, alert, combat (4782d0).
    static readonly string[] ActorAlertLevelNames = ["asleep", "noncombat", "alert", "combat"];
    static uint ActorFieldFlagMask(string name) => name switch
    {
        "ignoretriggers" => 4, "pushable" => 8, "ikpriority" => 0x10, "noplayermeleeblood" => 0x20,
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    void Scr_GetSentientField(uint sentient, int index)
    {
        T6FieldEntry field = GameFields.SentientFields[index];
        if (field.Words[5] == 0)
            GScr_GetGenericField(sentient, AiFieldType(field), AiFieldOffset(field), 0);
        else if (field.Name == "aiteam")
            Scr_AddTeam(mem.I32(sentient + 4));
        else
            throw Trap(field.Words[5], $"sentient field '{field.Name}' getter owner is not ported");
    }

    void Scr_SetSentientField(uint sentient, int index)
    {
        T6FieldEntry field = GameFields.SentientFields[index];
        uint setter = field.Words[4];
        if (setter == 0)
            GScr_SetGenericField(sentient, AiFieldType(field), AiFieldOffset(field), 0);
        else if (field.Name == "aiteam")
        {
            // t6zm 009106c0: the team (Scr_GetTeam 006c4f20) through 006f3080, mirrored into a vehicle's team (+2d4)
            // and the low nibble of the entity state's team word (+7a). The ZM owner dissociates nothing.
            int team = Scr_GetTeam(0);
            if (mem.I32(sentient + 4) != team) mem.I32(sentient + 4) = team;
            uint ent = mem.U32(sentient);
            uint vehicle = mem.U32(ent + (uint)GL.gentity_t.vehicle);
            if (vehicle != 0)
            {
                mem.I32(vehicle + 0x2d4) = mem.I32(sentient + 4);
                mem.U16(ent + 0x7a) = (ushort)((mem.U16(ent + 0x7a) & 0xfff0) | (ushort)mem.I32(sentient + 4));
            }
        }
        else if (setter == 0x00912470)
            GscVm.Scr_Error(inst, $"sentient property '{field.Name}' is read-only", false);
        else
            throw Trap(setter, $"sentient field '{field.Name}' setter requires team dissociation ownership");
    }
}
