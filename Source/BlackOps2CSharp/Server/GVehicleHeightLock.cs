using System.Globalization;
using System.Numerics;
using VD = T6.Content.Loader.L.VehicleDef;
using VH = T6.Game.GL.vehicle_t;
using VP = T6.Game.GL.vehicle_physic_t;

namespace T6.Game;

// ============================================================================
// The helicopter height lock (Docs/T6VehiclePort.md, group 3): the height patches of a level (the "heli_height_lock"
// map entities: a brush model each, traced vertically), CM_GetHeliHeight and the height-lock steering value of a
// player-flown helicopter. Transcribed from the t6mp bodies.
//
// The patch table is game memory at its t6mp address (02531008, 0x20 patches of 0x18 bytes, the count at 0253130c):
//   +0x00 int    cmodel index (the "*N" of the entity's model)
//   +0x04 vec3   origin
//   +0x10 ushort targetname (a script string; setheliheightpatchenabled matches it)
//   +0x12 byte   excluded from demos (script_noteworthy "exclude_from_demo", only with the tu14 dvar)
//   +0x14 int    enabled
// ============================================================================

internal sealed partial class T6ServerGame
{
    internal const uint HeliHeightPatchesAddress = 0x02531008, HeliHeightPatchCountAddress = 0x0253130c;
    internal const int HeliHeightPatchSize = 0x18, HeliHeightPatchMax = 0x20;
    const uint HHP_model = 0, HHP_origin = 4, HHP_targetname = 0x10, HHP_excludeFromDemo = 0x12, HHP_enabled = 0x14;

    bool heliHeightPatchesMapped_;

    void MapHeliHeightPatches()
    {
        if (heliHeightPatchesMapped_)
            return;
        // One mapping from the first patch to the count (the 4 bytes between them are not read).
        mem.MapGlobal(HeliHeightPatchesAddress, (int)(HeliHeightPatchCountAddress + 4 - HeliHeightPatchesAddress), "heli height-lock patches and their count");
        heliHeightPatchesMapped_ = true;
    }

    /// <summary>The number of height patches of the level (0 before any was spawned).</summary>
    internal int HeliHeightPatchCount => heliHeightPatchesMapped_ ? mem.I32(HeliHeightPatchCountAddress) : 0;

    static uint HeliHeightPatchAt(int index) => HeliHeightPatchesAddress + (uint)(index * HeliHeightPatchSize);

    /// <summary>sscanf(text, "%f %f %f") (t6mp 00a74292): the leading floats of the text, the rest stay as they were.</summary>
    static void HeliScanVector(string text, Span<float> v)
    {
        int at = 0;
        for (int i = 0; i < 3; ++i)
        {
            while (at < text.Length && char.IsWhiteSpace(text[at]))
                ++at;
            int start = at;
            if (at < text.Length && (text[at] == '-' || text[at] == '+'))
                ++at;
            bool digits = false;
            while (at < text.Length && char.IsAsciiDigit(text[at])) { ++at; digits = true; }
            if (at < text.Length && text[at] == '.')
            {
                ++at;
                while (at < text.Length && char.IsAsciiDigit(text[at])) { ++at; digits = true; }
            }
            if (!digits)
                return;
            if (at < text.Length && (text[at] == 'e' || text[at] == 'E'))
            {
                int mark = at++;
                if (at < text.Length && (text[at] == '-' || text[at] == '+'))
                    ++at;
                if (at < text.Length && char.IsAsciiDigit(text[at]))
                    while (at < text.Length && char.IsAsciiDigit(text[at])) ++at;
                else
                    at = mark;
            }
            v[i] = (float)double.Parse(text.AsSpan(start, at - start), NumberStyles.Float, CultureInfo.InvariantCulture);
        }
    }

    /// <summary>t6mp 00432e30: the script string of a spawn value, "\n" unescaped (a lone backslash stays).</summary>
    ushort HeliNewScriptString(string text)
    {
        byte[] source = B(text);
        byte[] buffer = new byte[source.Length + 1];
        int n = 0;
        for (int i = 0; i < source.Length; ++i)
        {
            if (source[i] == (byte)'\\' && i < source.Length - 1)
            {
                ++i;
                buffer[n++] = source[i] == (byte)'n' ? (byte)'\n' : (byte)'\\';
            }
            else
                buffer[n++] = source[i];
        }
        return (ushort)sl.SL_GetString_(buffer.AsSpan(0, n + 1), 0);                            // 00432eb0 004dc3a0
    }

    // ===== t6mp 00504620: G_SpawnHeliHeightLock(spawnVar) (server 0061e7a0) =====
    // A height patch from a "heli_height_lock" map entity (G_CallSpawn): its brush model, origin and targetname; a model
    // already stored is not stored twice; at most 0x20 patches. With tu14_demo_enableHeliHeightLockExcludeFromDemo the
    // patch records script_noteworthy "exclude_from_demo" (and nothing is spawned while a demo plays).
    void G_SpawnHeliHeightLock()
    {
        bool excludeFromDemo = DvarBool("tu14_demo_enableHeliHeightLockExcludeFromDemo");
        if (excludeFromDemo)
            throw Trap(0x00510790, "G_SpawnHeliHeightLock: tu14_demo_enableHeliHeightLockExcludeFromDemo is set (the demo playback state 030f4404 is not ported)");
        MapHeliHeightPatches();
        int count = mem.I32(HeliHeightPatchCountAddress);
        if (count >= HeliHeightPatchMax)
            return;
        G_SpawnString("origin", null, out string? originText);
        G_SpawnString("model", null, out string? model);
        G_SpawnString("targetname", null, out string? targetname);
        if (model == null)
            throw Trap(0x00504691, "G_SpawnHeliHeightLock: a heli_height_lock without a model (retail reads through a NULL string)");
        int modelIndex = (ushort)Atoi(model.Length == 0 ? "" : model[1..]);                     // 00504691: atoi(model + 1)
        for (int i = 0; i < count; ++i)
        {
            if (mem.I32(HeliHeightPatchAt(i) + HHP_model) == modelIndex)
                return;
        }
        Span<float> origin = stackalloc float[3];
        origin.Clear();
        if (originText == null)
            throw Trap(0x005046ee, "G_SpawnHeliHeightLock: a heli_height_lock without an origin (retail scans a NULL string)");
        HeliScanVector(originText, origin);                                                     // 005046ee 00a74292
        uint patch = HeliHeightPatchAt(count);
        mem.I32(patch + HHP_model) = modelIndex;
        mem.U16(patch + HHP_targetname) = targetname != null ? HeliNewScriptString(targetname) : (ushort)0;
        mem.I32(patch + HHP_enabled) = 1;
        mem.F32(patch + HHP_origin) = origin[0];
        mem.F32(patch + HHP_origin + 4) = origin[1];
        mem.F32(patch + HHP_origin + 8) = origin[2];
        mem.I32(HeliHeightPatchCountAddress) = count + 1;
    }

    // ===== the height-patch half of G_FreeVehiclePaths (t6mp 005dc686..005dc6b2; server 0061c320) =====
    // Every patch's targetname string is released and the count zeroed.
    void G_FreeHeliHeightPatches()
    {
        if (!heliHeightPatchesMapped_)
            return;
        int count = mem.I32(HeliHeightPatchCountAddress);
        for (int i = 0; i < count; ++i)
            sl.Scr_SetString(ref mem.U16(HeliHeightPatchAt(i) + HHP_targetname), 0);            // 005dc69d 0045c740
        mem.I32(HeliHeightPatchCountAddress) = 0;
    }

    // ---- the patch table for the script methods (GVehicleMethodsMisc.cs: setheliheightpatchenabled 006bbe80,
    //      isinsideheliheightlock 0083c850, isinsideheightlock 00858d70) ----

    /// <summary>The number of height lock patches (t6mp 0253130c).</summary>
    int HeliHeightLock_Count() => HeliHeightPatchCount;

    /// <summary>Patch i's enabled flag (+0x14).</summary>
    bool HeliHeightLock_Enabled(int i) => mem.I32(HeliHeightPatchAt(i) + HHP_enabled) != 0;

    /// <summary>Patch i's enabled flag (+0x14) written by setheliheightpatchenabled.</summary>
    void HeliHeightLock_SetEnabled(int i, int enabled) => mem.I32(HeliHeightPatchAt(i) + HHP_enabled) = enabled;

    /// <summary>Patch i's targetname (the script string at +0x10).</summary>
    uint HeliHeightLock_Name(int i) => mem.U16(HeliHeightPatchAt(i) + HHP_targetname);

    /// <summary>Patch i's world bounds: its origin (+4) plus its brush model's bounds (CM_ModelBounds 00677210 of +0:
    /// cmodel_t.mins / maxs of the level's clip map).</summary>
    void HeliHeightLock_Bounds(int i, Span<float> mins, Span<float> maxs)
    {
        uint patch = HeliHeightPatchAt(i);
        var z = Database.Memory;
        uint header = LevelClipMapHeader();
        int model = mem.I32(patch + HHP_model);
        if (model < 0 || model >= z.I32(header + T6.Content.Loader.L.clipMap_t.numSubModels))
            throw Trap(0x00443690, $"CM_ClipHandleToModel: height lock patch {i} names brush model *{model}, outside the level's clip map");
        uint cmodel = z.U32(header + T6.Content.Loader.L.clipMap_t.cmodels) + (uint)(model * T6.Content.Loader.L.cmodel_t.Size);
        for (uint axis = 0; axis < 3; ++axis)
        {
            float origin = mem.F32(patch + HHP_origin + axis * 4);
            mins[(int)axis] = origin + z.F32(cmodel + T6.Content.Loader.L.cmodel_t.mins + axis * 4);
            maxs[(int)axis] = origin + z.F32(cmodel + T6.Content.Loader.L.cmodel_t.maxs + axis * 4);
        }
    }

    // ===== t6mp 0046ccd0: CM_GetHeliHeight(point, range, height out, includeDisabled) (server 0065f240) =====
    // A vertical point trace from range above the point to range below it against every enabled patch's brush model
    // (CM_TransformedBoxTrace 00481bb0 at the patch origin, every content); the hit closest in height to the point
    // gives *height. False (height untouched) when no patch is hit.
    internal bool CM_GetHeliHeight(ReadOnlySpan<float> point, float range, ref float height, bool includeDisabled)
    {
        int count = HeliHeightPatchCount;
        if (count <= 0)
            return false;
        float best = float.MaxValue;
        float pointZ = point[2];
        Vector3 start = new(point[0], point[1], pointZ + range);
        Vector3 end = new(point[0], point[1], pointZ - range);
        bool found = false;
        for (int i = 0; i < count; ++i)
        {
            uint patch = HeliHeightPatchAt(i);
            if (!includeDisabled && mem.I32(patch + HHP_enabled) == 0)
                continue;
            T6Trace trace = T6Trace.Clear;
            CM_TransformedSubmodelTrace(start, end, Vector3.Zero, Vector3.Zero, (uint)mem.I32(patch + HHP_model), uint.MaxValue,
                new(mem.F32(patch + HHP_origin), mem.F32(patch + HHP_origin + 4), mem.F32(patch + HHP_origin + 8)), Vector3.Zero, ref trace);   // 0046cda2 00481bb0
            float fraction = trace.Fraction;
            if (fraction == 1.0f)
                continue;
            float z = (end.Z - start.Z) * fraction + start.Z;
            float distance = MathF.Abs(z - pointZ);
            if (best > distance)
            {
                best = distance;
                found = true;
                height = z;
            }
        }
        return found;
    }

    // ===== t6mp 00687b40: VEH_HandleHeliLockHeight(ent) (server 00593c10) =====
    // The vertical input (-127..127) that holds a player-flown helicopter on the height mesh: the mesh height under the
    // predicted position (a quadrotor: under the origin, no velocity or bounds) minus heliHeightLockOffset is compared
    // with the vehicle's height; inside a dead band (15 units; quadrotor 5) nothing, up to 50 units proportional
    // (2% per unit), full beyond; a vertical speed of more than 4 units away from the mesh is always answered in full.
    // Positive climbs.
    int VEH_HandleHeliLockHeight(uint ent)
    {
        uint veh = VehicleOf(ent);
        uint phys = veh + VH.phys;
        uint def = VehDefOf(veh);
        bool quadRotor = Database.Memory.I32(def + VD.vehHelicopterQuadRotor) != 0;
        float scale = quadRotor ? 0.0f : 1.0f;
        Span<float> point = stackalloc float[3];
        point[0] = mem.F32(phys + VP.vel) * scale + mem.F32(phys + VP.origin);
        point[1] = mem.F32(phys + VP.vel + 4) * scale + mem.F32(phys + VP.origin + 4);
        float z = mem.F32(phys + VP.vel + 8) * scale + mem.F32(phys + VP.origin + 8);
        if (!quadRotor)
            z = mem.F32(phys + VP.mins + 8) + z;
        z = z - mem.F32(veh + VH.heliHeightLockOffset);
        point[2] = z;
        uint lockHeight = phys + VP.heliLockHeight;
        if (!CM_GetHeliHeight(point, 200.0f, ref mem.F32(lockHeight), false))
            CM_GetHeliHeight(point, 3000.0f, ref mem.F32(lockHeight), false);
        if (quadRotor)
            z = mem.F32(phys + VP.origin + 8);
        float diff = z - mem.F32(lockHeight);
        float deadBand = quadRotor ? 5.0f : 15.0f;
        float size = MathF.Abs(diff);
        float frac = 1.0f;
        if (50.0f > size)
            frac = deadBand > size ? 0.0f : size * 0.019999999552965164f;
        if (0.0f > diff)
        {
            if (-4.0f > mem.F32(phys + VP.vel + 8))
                frac = 1.0f;
            return (int)(frac * 127.0f);
        }
        if (mem.F32(phys + VP.vel + 8) > 4.0f)
            frac = 1.0f;
        return (int)(frac * -127.0f);
    }
}
