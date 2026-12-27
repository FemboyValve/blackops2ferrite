using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // GScr_GetTagOrigin server005e0c40/client006ef6e0; GScr_GetTagAngles server005e0cc0/client004e6810.
    void RegisterEntityTagBuiltins()
    {
        Method(0x006ef6e0, (g, e) => g.ScriptEnt_GetTagTransform(e, false));
        Method(0x004e6810, (g, e) => g.ScriptEnt_GetTagTransform(e, true));
    }

    void ScriptEnt_GetTagTransform(scr_entref_t entref, bool angles)
    {
        uint ent = EntityOfEntref(entref);
        ushort name = (ushort)GscVm.Scr_GetConstLowercaseString(inst, 0);
        uint cache = UpdateEntityTagCache(ent, name);
        Span<float> vector = stackalloc float[3];
        if (angles)
        {
            Span<float> axis = stackalloc float[9];
            for (int i = 0; i < 9; ++i) axis[i] = mem.F32(cache + 12 + (uint)i * 4);
            GscBuiltinsCommon.AxisToAngles(axis, vector);
        }
        else for (int i = 0; i < 3; ++i) vector[i] = mem.F32(cache + 48 + (uint)i * 4);
        GscVm.Scr_AddVector(inst, vector);
    }

    // GScr_UpdateTagInternal 005e09f0: the cache key deliberately contains only
    // the entity number, server time, and name, matching same-frame retail reuse.
    uint UpdateEntityTagCache(uint ent, ushort name)
    {
        uint cache = T6GameMemory.Level(GL.level_locals_t.cachedTagMat);
        int number = mem.I32(ent + GE.s_number);
        if (mem.I32(cache + 4) == number && mem.I32(cache) == level_time && mem.U16(cache + 8) == name)
            return cache;
        if (Com_GetServerDObj(number) == null)
        {
            ushort classname = mem.U16(ent + GE.classname);
            GscVm.Scr_ObjectError(inst, $"entity has no model defined (classname '{(classname == 0 ? "(null)" : S(sl.SL_ConvertToString(classname)))}')");
        }
        Span<float> matrix = stackalloc float[12];
        if (!G_DObjGetWorldTagMatrix(ent, name, matrix))
        {
            string model = SV_GetConfigstring(0x436 + mem.U16(ent + GE.model));
            string tag = name == 0 ? "(null)" : S(sl.SL_ConvertToString(name));
            GscVm.Scr_ParamError(inst, 0, $"tag '{tag}' does not exist in model '{model}' (or any attached submodels)");
        }
        for (int i = 0; i < 12; ++i) mem.F32(cache + 12 + (uint)i * 4) = matrix[i];
        mem.I32(cache + 4) = number;
        mem.I32(cache) = level_time;
        sl.Scr_SetString(ref mem.U16(cache + 8), name);
        return cache;
    }

    // GScr_Shutdown server005f04f0 releases the cache's independently owned name.
    void ClearEntityTagCacheString()
    {
        uint cache = T6GameMemory.Level(GL.level_locals_t.cachedTagMat);
        sl.Scr_SetString(ref mem.U16(cache + 8), 0);
    }

    // G_DObjGetWorldTagMatrix server00601ac0/client00527810. A missing DObj/bone returns false;
    // existing bones use the current authored model-space pose, including player attachments.
    bool G_DObjGetWorldTagMatrix(uint ent, ushort name, Span<float> result)
    {
        int index = SV_DObjGetBoneIndex(ent, name);
        if (index < 0) return false;
        var bone = ServerDObjBoneSample(ent, index);
        var q = bone.Rotation;
        // Preserve the raw composed DObj quaternion and its matching transWeight.
        float xw = q.X * bone.TransWeight, xx = q.X * xw, yw = q.Y * bone.TransWeight;
        // Client 005278b7..005278f8 computes Z*transWeight before the Z/W products.
        float zw = q.Z * bone.TransWeight, zz = q.Z * zw, wz = q.W * zw;
        float xy = q.Y * xw, wx = q.W * xw, yz = q.Z * yw, yy = q.Y * yw;
        Span<float> local = stackalloc float[12], world = stackalloc float[12];
        local[0] = 1f - (zz + yy); local[1] = wz + xy; local[2] = q.Z * xw - q.W * yw;
        local[3] = xy - wz; local[4] = 1f - (zz + xx); local[5] = yz + wx;
        local[6] = q.W * yw + q.Z * xw; local[7] = yz - wx; local[8] = 1f - (yy + xx);
        local[9] = bone.Translation.X; local[10] = bone.Translation.Y; local[11] = bone.Translation.Z;
        GscBuiltinsCommon.AnglesToAxis(ReadVec(ent + GE.r_currentAngles), world);
        for (int i = 0; i < 3; ++i) world[9 + i] = mem.F32(ent + GE.r_currentOrigin + (uint)i * 4);
        // WorldTagMatrix uses the same Y/X/Z matrix multiply as tag-parent axis,
        // including a separate final addition of the world-origin row.
        LinkMultiply43(local, world, result);
        return true;
    }
}
