using System.Text;
using T6.Content.Gsc;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// The script's native fields of the server classes: the keys file (Scr_AddFields_FastFile), the object field bridge
// the VM calls (Scr_GetObjectField / Scr_SetObjectField: IGscHost), the entity / client field dispatch
// (Scr_GetEntityField / Scr_SetEntityField) and the generic typed accessors over the game memory
// (GScr_GetGenericField / GScr_SetGenericField, then cscr_main's Scr_GetGenericField / Scr_SetGenericField).
//
// The tables are t6mp's (GameFields.g.cs). A field with a callback (an entity field's callback, a client field's
// setter / getter) runs the callback's transcription registered under its t6mp address; an unregistered callback is a
// loud trap naming it.
// ============================================================================

/// <summary>fieldtype_t (ghidra_types.h fieldtype_t__enumerators).</summary>
internal enum fieldtype_t
{
    F_INT = 0, F_SHORT = 1, F_BYTE = 2, F_FLOAT = 3, F_LSTRING = 4, F_STRING = 5, F_VECTOR = 6, F_ENTITY = 7,
    F_ENTHANDLE = 8, F_ACTOR = 9, F_SENTIENT = 10, F_SENTIENTHANDLE = 11, F_CLIENT = 12, F_PATHNODE = 13,
    F_ACTORGROUP = 14, F_VECTORHACK = 15, F_OBJECT = 16, F_XMODEL_INDEX = 17, F_XMODEL = 18, F_BITFLAG = 19, F_FX = 20,
}

internal sealed partial class T6ServerGame
{
    // ---- the field table entries (GameFields.g.cs words after the name pointer) ----
    // ent_field_t (0x14): ofs, size, type, callback.
    static int EntOfs(T6FieldEntry e) => (int)e.Words[0];
    static fieldtype_t EntType(T6FieldEntry e) => (fieldtype_t)e.Words[2];
    static uint EntCallback(T6FieldEntry e) => e.Words[3];
    // client_fields_s (0x20): constId, ofs, size, type, whichbits, setter, getter.
    static int ClOfs(T6FieldEntry e) => (int)e.Words[1];
    static fieldtype_t ClType(T6FieldEntry e) => (fieldtype_t)e.Words[3];
    static uint ClWhichbits(T6FieldEntry e) => e.Words[4];
    static uint ClSetter(T6FieldEntry e) => e.Words[5];
    static uint ClGetter(T6FieldEntry e) => e.Words[6];

    /// <summary>The transcribed field callbacks by their t6mp address: entity callbacks (ent, offset), client
    /// setters / getters (client address, table index).</summary>
    readonly Dictionary<uint, Action<uint, int>> entFieldCallbacks_ = [];
    readonly Dictionary<uint, Action<uint, int>> clientFieldCallbacks_ = [];

    Action<uint, int> EntFieldCallback(uint address) =>
        entFieldCallbacks_.TryGetValue(address, out var cb) ? cb
            : address switch
            {
                0x0045c860 => EntField_Angles,                                          // GEntityModel.cs
                0x005efba0 => EntField_Health,                                          // GEntityHealth.cs
                0x005e0350 => EntField_Origin,                                          // GEntityOrigin.cs
                _ => throw Trap(address, "entity field callback is not ported"),
            };

    Action<uint, int> ClientFieldCallback(uint address, string field) =>
        clientFieldCallbacks_.TryGetValue(address, out var cb) ? cb
            : PlayerClientFieldCallback(address) ?? throw Trap(address, $"client field '{field}' callback is not ported");

    // ===== t6mp 008f3910: Scr_AddFields_FastFile(inst, path, extension) (server 00779ca0) =====
    // fieldBuffer = the hunk's next byte, emptied; "%s/%s.%s" of (path, "keys", extension); Scr_AddFieldsForFile.
    void Scr_AddFields_FastFile(string path, string extension)
    {
        fieldBuffer_.Clear();
        fieldBuffer_.Add(0);
        inst.gScrVarPub.fieldBuffer = fieldBuffer_.ToArray();
        Scr_AddFieldsForFile($"{path}/keys.{extension}");
    }

    readonly List<byte> fieldBuffer_ = [];

    // ===== t6mp 008f35f0: Scr_GetSourceFile_FastFile (server 00779850) =====
    // DB_FindXAssetHeader(ASSET_TYPE_RAWFILE (0x29), name); none: Com_Error(ERR_DROP, "cannot find '%s'"); its buffer.
    byte[] Scr_GetSourceFile_FastFile(string name)
    {
        uint header = Database.FindXAssetHeader(XAssetType.RawFile, name);
        if (header == 0)
            throw Com_Error(1, $"cannot find '{name}'");
        XMemory m = Database.Memory;
        int len = m.I32(header + L.RawFile.len);
        uint buffer = m.U32(header + L.RawFile.buffer);
        byte[] bytes = new byte[len + 1];
        m.Span(buffer, len).CopyTo(bytes);
        return bytes;
    }

    // ===== t6mp 008f3630: Scr_AddFieldsForFile(inst, filename) (server 00779890) =====
    // Com_BeginParseSession("Scr_AddFields"); per entry: ["client"] type name. "client" on the server instance skips
    // the next two tokens (the client-only key); type float 6 / int 7 / string 2 / vector 4, else Com_Error(ERR_DROP,
    // "unknown type '%s' in '%s'"); the name (else "missing field name in '%s'") lowercased, its canonical string
    // (bytecode false), "duplicate key '%s' in '%s'" when Scr_FindField already has it; appended to the field buffer
    // as the name, NUL, the u16 canonical string, the type byte, then the terminating NUL.
    void Scr_AddFieldsForFile(string filename)
    {
        var text = new BgCharPtr(Scr_GetSourceFile_FastFile(filename), 0);
        BgParse.Com_BeginParseSession(B("Scr_AddFields"));
        try
        {
            while (true)
            {
                byte[] token = BgParse.Com_Parse(ref text).Token.ToArray();
                if (text.IsNull)
                    return;
                if (token.AsSpan().SequenceEqual("client"u8))
                {
                    token = BgParse.Com_Parse(ref text).Token.ToArray();
                    if (inst.inst != ScriptInstance.SCRIPTINSTANCE_CLIENT)
                    {
                        BgParse.Com_Parse(ref text);
                        continue;
                    }
                }
                byte type;
                if (token.AsSpan().SequenceEqual("float"u8))
                    type = 6;
                else if (token.AsSpan().SequenceEqual("int"u8))
                    type = 7;
                else if (token.AsSpan().SequenceEqual("string"u8))
                    type = 2;
                else if (token.AsSpan().SequenceEqual("vector"u8))
                    type = 4;
                else
                    throw Com_Error(1, $"unknown type '{S(token)}' in '{filename}'");
                byte[] name = BgParse.Com_Parse(ref text).Token.ToArray();
                if (text.IsNull)
                    throw Com_Error(1, $"missing field name in '{filename}'");
                for (int i = name.Length - 1; i >= 0; --i)
                    name[i] = (byte)BgParse.CrtToLower(name[i]);
                uint canonical = GscObjCompiler.SL_GetCanonicalString(inst, S(name), false);
                if (GscVariable.Scr_FindField(inst, [.. name, 0], out _) != 0)
                    throw Com_Error(1, $"duplicate key '{S(name)}' in '{filename}'");
                fieldBuffer_.RemoveAt(fieldBuffer_.Count - 1);
                fieldBuffer_.AddRange(name);
                fieldBuffer_.Add(0);
                fieldBuffer_.Add((byte)canonical);
                fieldBuffer_.Add((byte)(canonical >> 8));
                fieldBuffer_.Add(type);
                fieldBuffer_.Add(0);
                inst.gScrVarPub.fieldBuffer = fieldBuffer_.ToArray();
            }
        }
        finally
        {
            BgParse.Com_EndParseSession();
        }
    }

    // ===== t6mp 0053d270: Scr_GetObjectField(classnum, entnum, offset) (server 005f3ea0) =====
    public void Scr_GetObjectField(uint classnum, int entnum, int offset)
    {
        switch (classnum)
        {
            case 0:
                Scr_GetEntityField(entnum, offset);
                return;
            case 1:
                Hud_GetObjectField(entnum, offset);                                          // G4 (GHudElemFields.cs)
                return;
            case 2:
                Scr_GetPathnodeField(entnum, offset);                                        // GPathNodes.cs
                return;
            case 3:
                Scr_GetVehicleNodeField(entnum, offset);                                     // 0053d2c3 006c9830 (GVehicleNodes.cs)
                return;
            default:
                return;
        }
    }

    // ===== t6mp ?: Scr_SetObjectField(classnum, entnum, offset) (server 005f3b60) =====
    public bool Scr_SetObjectField(uint classnum, int entnum, int offset)
    {
        switch (classnum)
        {
            case 0:
                return Scr_SetEntityField(entnum, offset);
            case 1:
                return Hud_SetObjectField(entnum, offset);                                   // G4 (GHudElemFields.cs)
            case 2:
                GscVm.Scr_Error(inst, $"pathnode property '{GameFields.HudElemFields[offset].Name}' is read-only", false);
                return true;
            case 3:
                GscVm.Scr_Error(inst, "vehicle node is read-only", false);
                return true;
            default:
                return true;
        }
    }

    // ===== t6mp ?: Scr_GetEntityField(entnum, offset) (server 005f3c30) =====
    // offset & 0xe000: 0x4000 actor, 0x2000 sentient, 0x6000 client, 0x8000 vehicle (its eType 0xc..0xf), else an
    // entity field (the entity field table; GScr_GetGenericField of its type and offset: entity getters are generic).
    void Scr_GetEntityField(int entnum, int offset)
    {
        uint ent = T6GameMemory.Ent(entnum);
        switch (offset & 0xe000)
        {
            case 0x4000:
                if (mem.U32(ent + (uint)GL.gentity_t.actor) == 0)
                    return;
                Scr_GetActorField(mem.U32(ent + GL.gentity_t.actor), offset & 0x1fff);
                return;
            case 0x2000:
                if (mem.U32(ent + (uint)GL.gentity_t.sentient) == 0)
                    return;
                Scr_GetSentientField(mem.U32(ent + GL.gentity_t.sentient), offset & 0x1fff);
                return;
            case 0x6000:
            {
                uint client = mem.U32(ent + GE.client);
                if (client == 0)
                    return;
                T6FieldEntry f = GameFields.ClientFields[offset & 0x1fff];
                uint getter = ClGetter(f);
                if (getter == 0)
                    GScr_GetGenericField(client, ClType(f), ClOfs(f), ClWhichbits(f));
                else
                    ClientFieldCallback(getter, f.Name)(client, offset & 0x1fff);
                return;
            }
            case 0x8000:
            {
                short eType = mem.I16(ent + GE.s_eType);
                if (eType is 0xe or 0xc or 0xd or 0xf)
                    Scr_GetVehicleField(ent, offset & 0x1fff);                                  // 0048d774 0045df40 (GVehicleFields.cs)
                return;
            }
            default:
            {
                T6FieldEntry f = GameFields.EntityFields[offset];
                GScr_GetGenericField(ent, EntType(f), EntOfs(f), 0);
                return;
            }
        }
    }

    // ===== t6mp ?: Scr_SetEntityField(entnum, offset) (server 005f3940) =====
    bool Scr_SetEntityField(int entnum, int offset)
    {
        uint ent = T6GameMemory.Ent(entnum);
        switch (offset & 0xe000)
        {
            case 0x4000:
                if (mem.U32(ent + (uint)GL.gentity_t.actor) == 0)
                    return false;
                Scr_SetActorField(mem.U32(ent + GL.gentity_t.actor), offset & 0x1fff);
                return true;
            case 0x2000:
                if (mem.U32(ent + (uint)GL.gentity_t.sentient) == 0)
                    return false;
                Scr_SetSentientField(mem.U32(ent + GL.gentity_t.sentient), offset & 0x1fff);
                return true;
            case 0x6000:
            {
                uint client = mem.U32(ent + GE.client);
                if (client == 0)
                    return false;
                T6FieldEntry f = GameFields.ClientFields[offset & 0x1fff];
                uint setter = ClSetter(f);
                if (setter == 0)
                    GScr_SetGenericField(client, ClType(f), ClOfs(f), 0);
                else
                    ClientFieldCallback(setter, f.Name)(client, offset & 0x1fff);
                return true;
            }
            case 0x8000:
                if (mem.U32(ent + (uint)GL.gentity_t.vehicle) == 0)
                    return false;
                Scr_SetVehicleField(ent, offset & 0x1fff);                                      // 0085bff4 00500600 (GVehicleFields.cs)
                return true;
            default:
            {
                T6FieldEntry f = GameFields.EntityFields[offset];
                uint callback = EntCallback(f);
                if (callback == 0)
                    GScr_SetGenericField(ent, EntType(f), EntOfs(f), 0);
                else
                    EntFieldCallback(callback)(ent, offset);
                return true;
            }
        }
    }

    // ===== t6mp ?: GScr_GetGenericField(b, type, ofs, whichbits) (server 005f3d90) =====
    // The game's types (entity pointer, entity handle, actor, sentient, pathnode, object, xmodel index), else the
    // VM's Scr_GetGenericField.
    void GScr_GetGenericField(uint b, fieldtype_t type, int ofs, uint whichbits)
    {
        uint a = b + (uint)ofs;
        switch (type)
        {
            case fieldtype_t.F_ENTITY:
            {
                uint ent = mem.U32(a);
                if (ent != 0)
                    Scr_AddEntity(ent);
                return;
            }
            case fieldtype_t.F_ENTHANDLE:
            {
                ushort handle = mem.U16(a);
                if (handle != 0)
                    Scr_AddEntity(T6GameMemory.Ent(handle - 1));
                return;
            }
            // t6zm 006cb0b0 (t6mp 006af070, bytes 1.0): a NULL actor / sentient / pathnode pointer (or zero sentient
            // handle) pushes nothing (undefined); otherwise the actor's ent (+4), the sentient's ent (+0), the handle's
            // pooled sentient's ent, or Scr_AddPathnode (t6zm 0054d090: the node's index in the path data).
            case fieldtype_t.F_ACTOR:
            {
                uint actor = mem.U32(a);
                if (actor != 0)
                    Scr_AddEntity(mem.U32(actor + 4));
                return;
            }
            case fieldtype_t.F_SENTIENT:
            {
                uint sentient = mem.U32(a);
                if (sentient != 0)
                    Scr_AddEntity(mem.U32(sentient));
                return;
            }
            case fieldtype_t.F_SENTIENTHANDLE:
            {
                // t6zm 006cb158: handle number n names level.sentients[n - 1] (0x8c each); its entity is pushed.
                ushort handle = mem.U16(a);
                if (handle != 0)
                    Scr_AddEntity(mem.U32(T6GameMemory.SentientsAddress + (uint)((handle - 1) * SentientSize)));
                return;
            }
            case fieldtype_t.F_PATHNODE:
                if (mem.U32(a) != 0)
                    Scr_AddNode((int)((mem.U32(a) - PathNodes) / L.pathnode_t.Size));             // t6zm 0054d090 Scr_AddPathnode
                return;
            case fieldtype_t.F_OBJECT:
            {
                ushort id = mem.U16(a);
                if (id != 0)
                    GscVm.Scr_AddObject(inst, id);
                return;
            }
            case fieldtype_t.F_XMODEL_INDEX:
                GscVm.Scr_AddConstString(inst, sv_configstrings[mem.U16(a) + 0x436]);
                return;
            default:
                Scr_GetGenericField(b, type, ofs, whichbits);
                return;
        }
    }

    // ===== t6zm 00694120: GScr_SetGenericField(b, type, ofs, whichbits) (t6mp server 005f3aa0) =====
    // Jump table 00694200 over types 9..13: actor / sentient pointers and the sentient handle from an entity argument
    // (null for an undefined or non-entity argument), the path node (004f3440); the client type and every other type
    // through the shared VM setter (005eed20).
    void GScr_SetGenericField(uint b, fieldtype_t type, int ofs, uint whichbits)
    {
        uint a = b + (uint)ofs;
        switch (type)
        {
            case fieldtype_t.F_ACTOR:
            {
                uint ent = Scr_GetEntityAllowNull(0);                                           // 0069413d 0085ace0
                mem.U32(a) = ent == 0 ? 0 : mem.U32(ent + GL.gentity_t.actor);
                return;
            }
            case fieldtype_t.F_SENTIENT:
            {
                uint ent = Scr_GetEntityAllowNull(0);                                           // 00694168 0085ace0
                mem.U32(a) = ent == 0 ? 0 : mem.U32(ent + GL.gentity_t.sentient);
                return;
            }
            case fieldtype_t.F_SENTIENTHANDLE:
            {
                uint ent = Scr_GetEntityAllowNull(0);                                           // 00694193 0085ace0
                SentientHandle_SetSentient(a, ent == 0 ? 0 : mem.U32(ent + GL.gentity_t.sentient));   // 005a22b0
                return;
            }
            case fieldtype_t.F_PATHNODE:
                mem.U32(a) = Scr_GetPathnode(0);                                                // 006941ca 004f3440
                return;
            default:
                Scr_SetGenericField(b, type, ofs, whichbits);
                return;
        }
    }

    // ===== t6zm 0085ace0: Scr_GetEntityAllowNull(index): undefined (00614290 type 0) or a non-entity ref is null =====
    uint Scr_GetEntityAllowNull(uint index)
    {
        if (GscVm.Scr_GetType(inst, index) == 0) return 0;
        var entref = GscVm.Scr_GetEntityRef(inst, index);                                       // 0085acf3 005e10a0
        return entref.classnum != 0 ? 0 : T6GameMemory.Ent(entref.entnum);
    }

    // ===== t6mp ?: Scr_GetGenericField(inst, b, type, ofs, whichbits) (server 0076ffa0) =====
    void Scr_GetGenericField(uint b, fieldtype_t type, int ofs, uint whichbits)
    {
        uint a = b + (uint)ofs;
        switch (type)
        {
            case fieldtype_t.F_INT:
                GscVm.Scr_AddInt(inst, mem.I32(a));
                return;
            case fieldtype_t.F_SHORT:
                GscVm.Scr_AddInt(inst, mem.I16(a));
                return;
            case fieldtype_t.F_BYTE:
                GscVm.Scr_AddInt(inst, mem.U8(a));
                return;
            case fieldtype_t.F_FLOAT:
                GscVm.Scr_AddFloat(inst, mem.F32(a));
                return;
            case fieldtype_t.F_LSTRING:
                throw Trap(0x0076ffa0, "Scr_GetGenericField: F_LSTRING (a char * field: no server table the port reads has one)");
            case fieldtype_t.F_STRING:
            {
                ushort s = mem.U16(a);
                if (s != 0)
                    GscVm.Scr_AddConstString(inst, s);
                return;
            }
            case fieldtype_t.F_VECTOR:
                GscVm.Scr_AddVector(inst, [mem.F32(a), mem.F32(a + 4), mem.F32(a + 8)]);
                return;
            case fieldtype_t.F_VECTORHACK:
                // retail 00770041: the float field goes into y, x and z are 0.
                GscVm.Scr_AddVector(inst, [0.0f, mem.F32(a), 0.0f]);
                return;
            case fieldtype_t.F_BITFLAG:
                GscVm.Scr_AddInt(inst, (mem.U32(a) & whichbits) != 0 ? 1 : 0);
                return;
            case fieldtype_t.F_XMODEL:
            case fieldtype_t.F_FX:
                throw Trap(0x0076ffa0, $"Scr_GetGenericField: {type} (an asset pointer field: no server table the port reads has one)");
            default:
                return;
        }
    }

    // ===== t6mp ?: Scr_SetGenericField(inst, b, type, ofs, whichbits) (server 00770110) =====
    void Scr_SetGenericField(uint b, fieldtype_t type, int ofs, uint whichbits)
    {
        uint a = b + (uint)ofs;
        switch (type)
        {
            case fieldtype_t.F_INT:
                mem.I32(a) = GscVm.Scr_GetInt(inst, 0);
                return;
            case fieldtype_t.F_SHORT:
                mem.I16(a) = (short)GscVm.Scr_GetInt(inst, 0);
                return;
            case fieldtype_t.F_BYTE:
                mem.U8(a) = (byte)GscVm.Scr_GetInt(inst, 0);
                return;
            case fieldtype_t.F_FLOAT:
                mem.F32(a) = (float)GscVm.Scr_GetFloat(inst, 0);
                return;
            case fieldtype_t.F_STRING:
                if (inst.gScrVmPub.outparamcount != 0 && inst.vmValues[inst.gScrVmPub.top].type == 0)
                {
                    sl.Scr_SetString(ref mem.U16(a), 0);
                    return;
                }
                sl.Scr_SetString(ref mem.U16(a), GscVm.Scr_GetConstString(inst, 0));
                return;
            case fieldtype_t.F_VECTOR:
            {
                Span<float> v = stackalloc float[3];
                GscVm.Scr_GetVector(inst, 0, v);
                mem.F32(a) = v[0];
                mem.F32(a + 4) = v[1];
                mem.F32(a + 8) = v[2];
                return;
            }
            case fieldtype_t.F_VECTORHACK:
            {
                Span<float> v = stackalloc float[3];
                GscVm.Scr_GetVector(inst, 0, v);
                mem.F32(a) = v[1];
                return;
            }
            case fieldtype_t.F_BITFLAG:
                if (GscVm.Scr_GetInt(inst, 0) == 0)
                    mem.U32(a) &= ~whichbits;
                else
                    mem.U32(a) |= whichbits;
                return;
            default:
                return;
        }
    }

    // ===== t6mp ?: Scr_AddEntity(ent) (server 005f4050) =====
    // The entity's object (Scr_GetEntityId(inst, number, classnum 0, primaryLocalClient)) pushed with Scr_AddObject.
    void Scr_AddEntity(uint ent)
    {
        int number = mem.I32(ent + GE.s_number);
        GscVm.Scr_AddObject(inst, GscVariable.Scr_GetEntityId(inst, number, 0, 0));
    }
}
