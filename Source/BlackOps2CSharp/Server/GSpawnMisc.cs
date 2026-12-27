using System.Numerics;
using T6.Content.Loader;

namespace T6.Game;

// ============================================================================
// g_misc_mp: the map entities that are neither triggers nor movers. info_volume (a brush volume scripts test with
// istouching) and light (the server entity of a primary light the map lets scripts drive: spawnflags bit 0x10).
// ============================================================================

internal sealed partial class T6ServerGame
{
    // ===== t6mp 0040ff20: G_SpawnInt(spawnVar, key, default, out) =====
    // G_SpawnString (004746d0) and atoi (00a7300a) of the value; the result says whether the key was there.
    bool G_SpawnInt(string key, string defaultString, out int value)
    {
        bool found = G_SpawnString(key, defaultString, out string? text);
        value = Atoi(text ?? "");
        return found;
    }

    // ===== t6mp 0055b1e0: SP_info_volume (server 005a6250) =====
    // The brush model (SV_SetBrushModel 0068ca10; a failure frees the entity: the client image has no print, the
    // server's is "Killing info_volume at (%f %f %f) because the brush model is invalid."), eFlags |= 1, no contents,
    // svFlags 1, linked.
    void SP_info_volume(uint self)
    {
        if (!SV_SetBrushModel(self))
        {
            G_FreeEntity(self);                                                                 // 0055b1f3 0069a630
            return;
        }
        mem.I32(self + GE.s_eFlags) |= 1;                                                       // 0055b202
        mem.I32(self + GE.r_contents) = 0;                                                      // 0055b205
        mem.U8(self + GE.r_svFlags) = 1;                                                        // 0055b20f
        SV_LinkEntity(self);                                                                    // 0055b215 004090a0
    }

    // comWorld.primaryLights[index] (t6mp 02560790, 0xc4 per light). Retail does not bound the index; outside the
    // array is the port's loud failure.
    uint ComWorldPrimaryLight(int index, uint address)
    {
        XMemory m = Database.Memory;
        uint world = (Database.LevelZone ?? throw Trap(address, "comWorld: no level zone is loaded"))
            .OfType(XAssetType.ComWorld).FirstOrDefault()?.Header ?? throw Trap(address, "the level has no ComWorld (comWorld.primaryLights)");
        if ((uint)index >= m.U32(world + L.ComWorld.primaryLightCount))
            throw Trap(address, $"primary light {index} is outside comWorld.primaryLights ({m.U32(world + L.ComWorld.primaryLightCount)})");
        return m.U32(world + L.ComWorld.primaryLights) + (uint)index * L.ComPrimaryLight.Size;
    }

    // ===== t6mp 004e41b0: ColorNormalize(in, out) =====
    // The largest channel (comiss: a NaN channel never replaces the running maximum); 0 gives white and returns 0,
    // else the colour times 1 / max.
    static float ColorNormalize(Vector3 color, out Vector3 normalized)
    {
        float max = color.X;
        if (color.Y > max)
            max = color.Y;
        if (color.Z > max)
            max = color.Z;
        if (max == 0.0f)                                                                        // 004e41e7 ucomiss (ordered equal)
        {
            normalized = new Vector3(1.0f, 1.0f, 1.0f);
            return 0.0f;
        }
        float scale = 1.0f / max;
        normalized = new Vector3(color.X * scale, color.Y * scale, color.Z * scale);
        return max;
    }

    // ===== t6mp 005690d0: SP_light (server 005a6050) =====
    // Only a light with a "pl#" key (its primary light index) and spawnflags bit 0x10 stays as an entity; every other
    // light is freed (the compiled primary lights need no entity). The entity mirrors comWorld.primaryLights[pl#]:
    // s.index, the LerpEntityStatePrimaryLight (the colour normalised by its largest channel, which is the intensity;
    // exponent, radius, cos half fov outer / inner), angles from -dir, origin, bounds +-radius, flags |= 0x1000,
    // eType 10 (ET_PRIMARY_LIGHT), handler 0x17, linked.
    void SP_light(uint self)
    {
        if (!G_SpawnInt("pl#", "0", out int index))                                             // 005690e8 0040ff20
        {
            G_FreeEntity(self);                                                                 // 005690f9 0069a630
            return;
        }
        // 00569113: G_SpawnString(spawnVar, "spawnflags", NULL, &value) then atoi(value): without the key retail calls
        // atoi(NULL), which faults.
        if (!G_SpawnString("spawnflags", null, out string? spawnflags))
            throw Trap(0x0056911d, "SP_light: a light with pl# and no spawnflags (retail passes NULL to atoi)");
        int flags = Atoi(spawnflags!);
        if (flags == 0 || (flags & 0x10) == 0)                                                  // 00569125..0056912f
        {
            G_FreeEntity(self);                                                                 // 00569258
            return;
        }
        XMemory m = Database.Memory;
        uint light = ComWorldPrimaryLight(index, 0x00569146);
        mem.I16(self + (uint)(GL.gentity_t.s + GL.entityState_s.index)) = (short)index;         // 00569155
        Vector3 color = new(m.F32(light + L.ComPrimaryLight.color), m.F32(light + L.ComPrimaryLight.color + 4), m.F32(light + L.ComPrimaryLight.color + 8));
        float intensity = ColorNormalize(color, out Vector3 normalized);                        // 0056915c 004e41b0
        uint u = self + (uint)(GL.gentity_t.s + GL.entityState_s.lerp + GL.LerpEntityState.u);  // +0x54
        mem.F32(u + 4) = intensity;                                                             // 00569165
        // 0056916d Byte4PackRgba (00589270) of the normalised colour; its alpha byte is the exponent written next.
        T6ClientScriptLightBuiltins.PackRgba(normalized.X, normalized.Y, normalized.Z, 0.0f, mem.Bytes(u, 4));
        mem.U8(u + 3) = m.U8(light + L.ComPrimaryLight.exponent);                               // 00569172
        mem.F32(u + 8) = m.F32(light + L.ComPrimaryLight.radius);                               // 00569178
        mem.F32(u + 0xc) = m.F32(light + L.ComPrimaryLight.cosHalfFovOuter);                    // 00569182
        mem.F32(u + 0x10) = m.F32(light + L.ComPrimaryLight.cosHalfFovInner);                   // 0056918d
        Vector3 dir = new(-m.F32(light + L.ComPrimaryLight.dir), -m.F32(light + L.ComPrimaryLight.dir + 4), -m.F32(light + L.ComPrimaryLight.dir + 8));
        Vector3 angles = T6GrenadeMath.VecToAngles(dir);                                        // 005691c6 005cd2a0
        G_SetAngle(self, [angles.X, angles.Y, angles.Z]);                                       // 005691d1 00429a30
        G_SetOrigin(self, [m.F32(light + L.ComPrimaryLight.origin), m.F32(light + L.ComPrimaryLight.origin + 4), m.F32(light + L.ComPrimaryLight.origin + 8)]);   // 005691db 006c4420
        float radius = m.F32(light + L.ComPrimaryLight.radius);
        for (uint i = 0; i < 12; i += 4)
        {
            mem.F32(self + GE.r_mins + i) = -radius;                                            // 005691ec..005691ff
            mem.F32(self + GE.r_maxs + i) = radius;                                             // 0056920c..0056921f
        }
        mem.I32(self + GE.flags) |= 0x1000;                                                     // 00569227
        mem.U16(self + GE.s_eType) = 10;                                                        // 00569237
        mem.U8(self + GE.handler) = 0x17;                                                       // 0056923e
        SV_LinkEntity(self);                                                                    // 00569245 004090a0
    }
}
