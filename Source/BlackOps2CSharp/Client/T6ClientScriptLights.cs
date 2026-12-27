using System.Buffers.Binary;
using System.Numerics;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

// ============================================================================
// Client script lights: a client entity turned into a primary light (eType 10) drives one of the level's primary
// lights (comWorld.primaryLights[nextState.index]). The script methods read and write nextState.lerp.u.primaryLight
// (colorAndExp[4] +0, intensity +4, radius +8, cosHalfFovOuter +0xc, cosHalfFovInner +0x10, mixerIndex +0x14);
// CG_PrimaryLight (reference 00436ff0), run for the entity each frame by CG_ProcessFakeEntity's case 10 (and by
// CG_ProcessEntity for a packet light), blends prevState to nextState by cg.frameInterpolation into
// cg.refdef.primaryLights[index]. prevState is written by makelight and takes nextState.lerp at every snapshot
// transition (CG_TransitionSnapshot 0049a210, the fake entity loop and the packet loop).
//
// Each method was read against the t6mp client (the table addresses below are the bodies): constants 1/255
// (3b808081), -0.001 (00be6d8c), delta_min 0.001 (00c5693c), 0.999 / 136.001 (the fov range), deg2rad 0.0174532924,
// 0.5, 2 (00d30a00), rad2deg 57.2957764 (00c21dfc), 255 (00c26de8) and 2^-30 (00c085f8) in Byte4PackRgba (00589270).
//
// Addresses: the "reference" addresses below are E:/GitHub/BlackOps2's. The shipped binaries: CG_PrimaryLight is
// t6mp 0079fa80 / t6zm 0079dd50 (instruction-identical; cent in edi, cgArray 0113f18c, refdef.primaryLights at
// cg + 0x4e750, comWorld.primaryLights 02560790); the script methods' t6zm twins are 007c26a0 (makelight) ..
// 007c3310 (setlightexponent), each instruction-identical to the t6mp body named below
// (build/t6-G-B6b-20261011/twin.log). The repository's 00483b90..00484570 do not map to the shipped t6zm.exe.
//
// Presentation: refdef.primaryLights is what the world renderer lights the level with; the R_ front end copies it each
// frame into frontEndDataOut->shadowableLights. The values CG_PrimaryLight leaves (ScriptPrimaryLights) are published
// by T6PrimaryLightPublication (S/T6PrimaryLightPublication.cs) as keyed overrides of the world-record primary lights (G-B6a,
// stable id = primary light index): WorldLight.Update by stable id when a light's value changed. PORT-OMITTED with
// it: SpotLightViewMatrix (t6mp 00472920; the engine builds its own shadow view from the published direction).
// Not ported with it: CG_LinkEntity for the light entity (the cgame sector tree has no owner), and
// DynEnt_FixupLightConstraints (0053dca0), which re-anchors the physics constraints of dynamic entities hung on the
// light: a level whose clip map has such a constraint (type 9) on the light traps.
// ============================================================================
internal static class T6ClientScriptLightBuiltins
{
    const float Inv255 = 0.003921569f;          // 3b808081
    const float Epsilon = 0.001f;               // delta_min 00c5693c; -0.001 at 00be6d8c
    const string NotALight = "Function can only be called on a 'light' entity";

    internal static void Register()
    {
        // ===== t6mp 007c3120: CScrCmd_MakeLight =====
        GscNatives.Register(0x007c3120, (GscBuiltinMethod)((instance, reference) =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007c3120);
            if (reference.classnum != 0) { GscVm.Scr_Error(instance, "not an entity", false); return; }
            if (reference.client != 0) throw new GscTrapException(0x007c3120, "makelight has no local-client owner.");
            if (reference.entnum == world.ClientNum)
                throw new GscTrapException(0x007c3120, "makelight on the predicted player entity has no pose owner");
            world.MakeLight(reference.entnum, GscVm.Scr_GetInt(instance, 0));
        }));
        // ===== t6mp 007c3310: CScr_GetLightColor ===== (its error text alone ends with a period)
        Light(0x007c3310, NotALight + ".", (instance, world, entity) =>
        {
            var u = LightState(entity.Image);
            GscVm.Scr_AddVector(instance, new float[] { u[0] * Inv255, u[1] * Inv255, u[2] * Inv255 });
        });
        // ===== t6mp 007c3430: CScr_SetLightColor =====
        // Byte4PackRgba of (r, g, b, 0) into colorAndExp, the exponent byte kept.
        Light(0x007c3430, NotALight, (instance, world, entity) =>
        {
            Span<float> color = stackalloc float[3];
            GscVm.Scr_GetVector(instance, 0, color);
            var u = LightState(entity.Image);
            byte exponent = u[3];
            PackRgba(color[0], color[1], color[2], 0f, u);
            u[3] = exponent;
        });
        // ===== t6mp 007c3510: CScr_GetLightIntensity =====
        Light(0x007c3510, NotALight, (instance, world, entity) =>
            GscVm.Scr_AddFloat(instance, BitConverter.ToSingle(LightState(entity.Image)[4..])));
        // ===== t6mp 007c35d0: CScr_SetLightIntensity =====
        Light(0x007c35d0, NotALight, (instance, world, entity) =>
        {
            float value = (float)GscVm.Scr_GetFloat(instance, 0);
            if (-Epsilon > value) GscVm.Scr_ParamError(instance, 0, "intensity must be >= 0");
            if (!(value >= 0f)) value = 0f;
            BitConverter.TryWriteBytes(LightState(entity.Image)[4..], value);
        });
        // ===== t6mp 007c36c0: CScr_GetLightRadius =====
        Light(0x007c36c0, NotALight, (instance, world, entity) =>
            GscVm.Scr_AddFloat(instance, BitConverter.ToSingle(LightState(entity.Image)[8..])));
        // ===== t6mp 007c3780: CScr_SetLightRadius =====
        // At most the compiled light's radius (+ 0.001); the smaller of the two is stored, 0 for a value <= 0.
        Light(0x007c3780, NotALight, (instance, world, entity) =>
        {
            var compiled = world.ComPrimaryLight(LightIndex(entity.Image), 0x007c3780);
            float value = (float)GscVm.Scr_GetFloat(instance, 0);
            if (-Epsilon > value) GscVm.Scr_ParamError(instance, 0, "radius must be >= 0");
            else if (value > compiled.Radius + Epsilon)
                GscVm.Scr_ParamError(instance, 0, $"radius must be less than the bsp radius ({GscCrt.FormatG(compiled.Radius)})");
            float radius = value - compiled.Radius >= 0f ? compiled.Radius : value;
            BitConverter.TryWriteBytes(LightState(entity.Image)[8..], -value >= 0f ? 0f : radius);
        });
        // ===== t6mp 007c38e0: CScr_GetLightFovInner ===== acosf(cosHalfFovInner) * 2 * rad2deg
        Light(0x007c38e0, NotALight, (instance, world, entity) => GscVm.Scr_AddFloat(instance,
            MathF.Acos(BitConverter.ToSingle(LightState(entity.Image)[0x10..])) * 2f * 57.2957764f));
        // ===== t6mp 007c39b0: CScr_GetLightFovOuter =====
        Light(0x007c39b0, NotALight, (instance, world, entity) => GscVm.Scr_AddFloat(instance,
            MathF.Acos(BitConverter.ToSingle(LightState(entity.Image)[0xc..])) * 2f * 57.2957764f));
        // ===== t6mp 007c3a80: CScr_SetLightFovRange =====
        Light(0x007c3a80, NotALight, (instance, world, entity) =>
        {
            var compiled = world.ComPrimaryLight(LightIndex(entity.Image), 0x007c3a80);
            float outerFov = (float)GscVm.Scr_GetFloat(instance, 0);
            if (outerFov < 0.999f || outerFov >= 136.001f)
                GscVm.Scr_ParamError(instance, 0, "outer fov must be in the range of 1 to 136");
            SetFovRange(instance, compiled, outerFov, out float cosOuter, out float cosInner);
            var u = LightState(entity.Image);
            BitConverter.TryWriteBytes(u[0xc..], cosOuter);
            BitConverter.TryWriteBytes(u[0x10..], cosInner);
        });
        // ===== t6mp 007c3ce0: CScr_GetLightExponent =====
        Light(0x007c3ce0, NotALight, (instance, world, entity) => GscVm.Scr_AddInt(instance, LightState(entity.Image)[3]));
        // ===== t6mp 007c3d90: CScr_SetLightExponent =====
        Light(0x007c3d90, NotALight, (instance, world, entity) =>
        {
            int exponent = GscVm.Scr_GetInt(instance, 0);
            if (exponent is < 0 or > 100) GscVm.Scr_ParamError(instance, 0, "exponent must be in the range from 0 to 100");
            LightState(entity.Image)[3] = (byte)exponent;
        });
    }

    // The fov arithmetic CScr_SetLightFovRange and CScr_SetMixerLightFovRange share: cosf(fov * deg2rad * 0.5) through
    // the CRT's __libm_sse2_cosf; the outer cosine no wider than the compiled one and at most 1; the inner cosine
    // from parameter `innerIndex` when the call has it (at least outer + 0.001, at most 1), else the compiled inner
    // cosine bounded below by outer + 0.001.
    internal static void SetFovRange(GscInstance instance, T6ClientScriptWorld.CompiledLight compiled, float outerFov,
        out float cosOuter, out float cosInner, uint innerIndex = 1, uint paramCountWithInner = 2)
    {
        float cos = SpawnLibm.cosf(outerFov * GscBuiltinsCommon.DEG2RAD * 0.5f);
        if (cos < compiled.CosHalfFovOuter - Epsilon)
            GscVm.Scr_ParamError(instance, innerIndex - 1, "outer fov cannot be larger than the fov when the map was compiled");
        cosOuter = cos - 1f < 0f ? cos : 1f;
        if (compiled.CosHalfFovOuter - cos >= 0f) cosOuter = compiled.CosHalfFovOuter;
        if (instance.gScrVmPub.outparamcount == paramCountWithInner)
        {
            float innerFov = (float)GscVm.Scr_GetFloat(instance, innerIndex);
            if (innerFov < -Epsilon || outerFov + Epsilon <= innerFov)
                GscVm.Scr_ParamError(instance, innerIndex, "inner fov must be in the range of 0 to outer fov");
            float inner = SpawnLibm.cosf(innerFov * GscBuiltinsCommon.DEG2RAD * 0.5f);
            float capped = inner - 1f < 0f ? inner : 1f;
            cosInner = cosOuter + Epsilon - inner < 0f ? capped : cosOuter + Epsilon;
        }
        else
            cosInner = compiled.CosHalfFovInner - (cosOuter + Epsilon) >= 0f ? cosOuter + Epsilon : compiled.CosHalfFovInner;
    }

    static void Light(uint address, string notALight, Action<GscInstance, T6ClientScriptWorld, T6ClientScriptWorld.Entity> body) =>
        GscNatives.Register(address, (GscBuiltinMethod)((instance, reference) =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, address);
            if (LightEntity(instance, world, reference, address, notALight) is not { } entity) return;
            body(instance, world, entity);
            entity.Touch();
        }));

    // The entity prologue of the light methods, then "eType 10 or the script error".
    internal static T6ClientScriptWorld.Entity? LightEntity(GscInstance instance, T6ClientScriptWorld world,
        scr_entref_t reference, uint address, string? notALight)
    {
        if (reference.classnum != 0) { GscVm.Scr_Error(instance, "not an entity", false); return null; }
        if (reference.client != 0) throw new GscTrapException(address, "Client light method has no local-client owner.");
        if (reference.entnum == world.ClientNum)
            throw new GscTrapException(address, "A light method on the predicted player entity has no pose owner");
        var entity = world.RequireEntity(reference.entnum);
        if (notALight != null && !IsLight(entity.Image)) GscVm.Scr_Error(instance, notALight, false);
        return entity;
    }

    internal static bool IsLight(byte[] image) =>
        BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.eType)) == 10;
    internal static int LightIndex(byte[] image) =>
        BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.index));
    // nextState.lerp.u as LerpEntityStatePrimaryLight (0x18 bytes).
    internal static Span<byte> LightState(byte[] image) =>
        image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.u, 0x18);

    // ===== t6mp 00589270: Byte4PackRgba =====
    // Per channel fistp((float)(c * 255) + 2^-30 as a double), then 255 from 255 up and 0 from 0 down.
    internal static void PackRgba(float r, float g, float b, float a, Span<byte> to)
    {
        to[0] = Clamp(Round(r)); to[1] = Clamp(Round(g)); to[2] = Clamp(Round(b)); to[3] = Clamp(Round(a));
        static byte Clamp(int value) => value >= 0xff ? (byte)0xff : value <= 0 ? (byte)0 : (byte)value;
        static int Round(float channel)
        {
            double value = (double)(channel * 255f) + 9.313225746154785e-10;
            // fistp: round to nearest even; the integer indefinite (0x80000000) outside the int range and for NaN.
            if (!(value >= -2147483648.5 && value <= 2147483647.5)) return int.MinValue;
            double rounded = Math.Round(value, MidpointRounding.ToEven);
            return rounded > int.MaxValue || rounded < int.MinValue ? int.MinValue : (int)rounded;
        }
    }
}

internal sealed partial class T6ClientScriptWorld
{
    /// <summary>The ComPrimaryLight fields the client light code reads.</summary>
    internal readonly record struct CompiledLight(byte Exponent, Vector3 Color, Vector3 Dir, Vector3 Origin, float Radius,
        float CosHalfFovOuter, float CosHalfFovInner, float RotationLimit, float TranslationLimit);

    /// <summary>cg.refdef.primaryLights[index] as CG_PrimaryLight leaves it. Dir and Origin are null where retail does
    /// not write them (rotationLimit >= 1, translationLimit <= 0): the compiled light's stay.</summary>
    internal readonly record struct ScriptPrimaryLight(Vector3 Color, Vector3? Dir, Vector3? Origin, float Radius,
        float CosHalfFovOuter, float CosHalfFovInner, int Exponent);

    // prevState (LerpEntityState, 0x7c bytes) of primary light entities (fake makelight entities and packet eType 10 lights), by entity number.
    readonly Dictionary<int, byte[]> lightPrevStates = [];
    readonly Dictionary<int, ScriptPrimaryLight> scriptPrimaryLights = [];
    /// <summary>cg.refdef.primaryLights as the script lights left them, by primary light index: a slot keeps its last
    /// value until the level is cleared (retail never resets it). Consumer: T6PrimaryLightPublication.</summary>
    internal IReadOnlyDictionary<int, ScriptPrimaryLight> ScriptPrimaryLights => scriptPrimaryLights;

    uint ComWorldHeader(uint address) =>
        (game.Database.LevelZone ?? throw new GscTrapException(address, "The client light code has no level zone."))
            .OfType(XAssetType.ComWorld).FirstOrDefault()?.Header ??
        throw new GscTrapException(address, "The level has no ComWorld (comWorld.primaryLights).");

    internal int ComPrimaryLightCount(uint address) =>
        unchecked((int)game.Database.Memory.U32(ComWorldHeader(address) + L.ComWorld.primaryLightCount));

    // comWorld.primaryLights[index]. Retail does not bound the index; outside the array is the port's loud failure.
    internal CompiledLight ComPrimaryLight(int index, uint address)
    {
        var memory = game.Database.Memory;
        uint world = ComWorldHeader(address);
        if ((uint)index >= memory.U32(world + L.ComWorld.primaryLightCount))
            throw new GscTrapException(address, $"Primary light {index} is outside comWorld.primaryLights ({memory.U32(world + L.ComWorld.primaryLightCount)})");
        uint light = memory.U32(world + L.ComWorld.primaryLights) + (uint)index * L.ComPrimaryLight.Size;
        Vector3 V(int at) => new(memory.F32(light + (uint)at), memory.F32(light + (uint)at + 4), memory.F32(light + (uint)at + 8));
        return new(memory.U8(light + L.ComPrimaryLight.exponent), V(L.ComPrimaryLight.color), V(L.ComPrimaryLight.dir),
            V(L.ComPrimaryLight.origin), memory.F32(light + L.ComPrimaryLight.radius),
            memory.F32(light + L.ComPrimaryLight.cosHalfFovOuter), memory.F32(light + L.ComPrimaryLight.cosHalfFovInner),
            memory.F32(light + L.ComPrimaryLight.rotationLimit), memory.F32(light + L.ComPrimaryLight.translationLimit));
    }

    /// <summary>R_ChooseShadowedLights' state over the level's GfxLight copies and shadow map volumes
    /// (T6ShadowedLightSelection); null when the cgame has no level zone.</summary>
    internal T6ShadowedLightSelection? CreateShadowedLightSelection() => T6ShadowedLightSelection.Create(game.Database);

    // ===== t6mp 007c3120: CScrCmd_MakeLight =====
    // nextState.index = the primary light; intensity = the largest colour channel and the colour normalised by it
    // (white at intensity 0 for a black light); exponent, radius and both cosines from the compiled light; the same
    // light words into prevState; angles = vectoangles(-dir), origin = the light's, both trajectories stationary;
    // eFlags |= 0x20 (not drawn); eType 10.
    internal void MakeLight(int number, int index)
    {
        RequireGameplayPhase();
        var entity = RequireEntity(number);
        var compiled = ComPrimaryLight(index, 0x007c3120);
        var image = entity.Image.AsSpan();
        BinaryPrimitives.WriteInt16LittleEndian(image[GL.entityState_s.index..], (short)index);
        float max = compiled.Color.X;
        if (max < compiled.Color.Y) max = compiled.Color.Y;
        if (max < compiled.Color.Z) max = compiled.Color.Z;
        Vector3 color;
        if (max == 0f) { color = Vector3.One; max = 0f; }
        else
        {
            float scale = 1f / max;
            color = new(compiled.Color.X * scale, compiled.Color.Y * scale, compiled.Color.Z * scale);
        }
        Span<byte> u = T6ClientScriptLightBuiltins.LightState(entity.Image);
        BitConverter.TryWriteBytes(u[4..], max);
        T6ClientScriptLightBuiltins.PackRgba(color.X, color.Y, color.Z, 1f, u);
        u[3] = compiled.Exponent;
        BitConverter.TryWriteBytes(u[8..], compiled.Radius);
        BitConverter.TryWriteBytes(u[0xc..], compiled.CosHalfFovOuter);
        BitConverter.TryWriteBytes(u[0x10..], compiled.CosHalfFovInner);
        // prevState.u: the same five words (the mixer index is not copied).
        if (!lightPrevStates.TryGetValue(number, out byte[]? previous)) lightPrevStates[number] = previous = new byte[GL.LerpEntityState.Size];
        u[..0x14].CopyTo(previous.AsSpan(GL.LerpEntityState.u));

        Span<float> direction = stackalloc float[3] { -compiled.Dir.X, -compiled.Dir.Y, -compiled.Dir.Z }, angles = stackalloc float[3];
        GscVmMath.vectoangles(direction, angles);
        int lerp = GL.entityState_s.lerp;
        Stationary(image[(lerp + GL.LerpEntityState.apos)..], new(angles[0], angles[1], angles[2]));
        entity.Angles = new(angles[0], angles[1], angles[2]);
        Stationary(image[(lerp + GL.LerpEntityState.pos)..], compiled.Origin);
        entity.Origin = compiled.Origin;
        BinaryPrimitives.WriteUInt32LittleEndian(image[(lerp + GL.LerpEntityState.eFlags)..],
            BinaryPrimitives.ReadUInt32LittleEndian(image[(lerp + GL.LerpEntityState.eFlags)..]) | 0x20);
        BinaryPrimitives.WriteUInt16LittleEndian(image[GL.entityState_s.eType..], 10);
        // The entity may have been one the received model pass publishes (a packet or script entity leaving its types).
        NoteCGameEntityTables();
        // CG_LinkEntity: no cgame sector tree. DynEnt_FixupLightConstraints (0053dca0):
        FixupLightConstraints(index);

        static void Stationary(Span<byte> trajectory, Vector3 value)
        {
            trajectory[..GL.trajectory_t.Size].Clear();   // trType 0, trTime 0, trDuration 0, trDelta 0
            BitConverter.TryWriteBytes(trajectory[GL.trajectory_t.trBase..], value.X);
            BitConverter.TryWriteBytes(trajectory[(GL.trajectory_t.trBase + 4)..], value.Y);
            BitConverter.TryWriteBytes(trajectory[(GL.trajectory_t.trBase + 8)..], value.Z);
        }
    }

    // DynEnt_FixupLightConstraints walks cm.constraints for type 9 (light) constraints on this primary light and
    // re-anchors each to the light entity. Without one it does nothing; with one it needs the dynamic entity
    // constraint owner.
    void FixupLightConstraints(int index)
    {
        var zone = game.Database.LevelZone!;
        var entry = zone.OfType(XAssetType.ClipMapPvs).Concat(zone.OfType(XAssetType.ClipMap)).FirstOrDefault();
        if (entry == null) return;
        var memory = game.Database.Memory;
        int count = memory.I32(entry.Header + L.clipMap_t.num_constraints);
        uint constraints = memory.U32(entry.Header + L.clipMap_t.constraints);
        for (int at = 0; at < count; ++at)
        {
            uint constraint = constraints + (uint)at * L.PhysConstraint.Size;
            if (memory.I32(constraint + L.PhysConstraint.type) == 9 && memory.I32(constraint + LightConstraintTarget) == index)
                throw new GscTrapException(0x0053dca0,
                    $"makelight({index}): a dynamic entity is constrained to this light (DynEnt_FixupLightConstraints needs the dynent constraint owner)");
        }
    }
    // PhysConstraint: the light index DynEnt_FixupLightConstraints compares (centity_num - 0x7c: target_index2).
    const int LightConstraintTarget = L.PhysConstraint.target_index2;

    /// <summary>cg.frameInterpolation as CG_SetNextSnap / CG_ProcessSnapshots leave it: (cg.time - snap) / (next - snap),
    /// 0 for equal times and never below 0.</summary>
    internal float FrameInterpolation()
    {
        var cg = engine.cgArray;
        if (cg?.snap == null || cg.nextSnap == null) return 0f;
        int span = cg.nextSnap.serverTime - cg.snap.serverTime;
        if (span == 0) return 0f;
        float value = (float)(cg.time - cg.snap.serverTime) / span;
        return value < 0f ? 0f : value;
    }

    // ===== CG_TransitionSnapshot (0049a210): a light entity's prevState takes nextState.lerp =====
    internal void TransitionPrimaryLights()
    {
        foreach (int number in lightPrevStates.Keys.ToArray())
        {
            var entity = FakeEntities.FindEntity(number);
            if (entity == null) entities.TryGetValue(number, out entity);
            if (entity == null || !T6ClientScriptLightBuiltins.IsLight(entity.Image)) { lightPrevStates.Remove(number); continue; }
            entity.Image.AsSpan(GL.entityState_s.lerp, GL.LerpEntityState.Size).CopyTo(lightPrevStates[number]);
        }
        // Packet eType 10 lights in the outgoing snapshot (cg_snapshot_mp.cpp 1745-1765): capture prevState even if
        // another snapshot arrived before ProcessPacketPrimaryLights ran on the first.
        foreach (var (number, entity) in entities)
        {
            if (number >= T6ClientFakeEntities.FirstEntity || lightPrevStates.ContainsKey(number) ||
                !T6ClientScriptLightBuiltins.IsLight(entity.Image)) continue;
            byte[] previous = new byte[GL.LerpEntityState.Size];
            entity.Image.AsSpan(GL.entityState_s.lerp, GL.LerpEntityState.Size).CopyTo(previous);
            lightPrevStates[number] = previous;
        }
    }

    void ClearScriptLights() { lightPrevStates.Clear(); scriptPrimaryLights.Clear(); ClearMixerLights(); }
    partial void ClearMixerLights();

    // ===== CG_AddPacketEntities (00437ad0) -> CG_ProcessEntity (0043afb0), case 10: CG_PrimaryLight (00436ff0) =====
    // Server-spawned ET_PRIMARY_LIGHT (eType 10) packet entities (SP_light in GSpawnMisc.cs).
    internal void ProcessPacketPrimaryLights()
    {
        bool hasStale = false;
        foreach (int number in lightPrevStates.Keys)
        {
            if (number >= T6ClientFakeEntities.FirstEntity) continue;
            if (!entities.TryGetValue(number, out var packet) || !T6ClientScriptLightBuiltins.IsLight(packet.Image))
            {
                hasStale = true;
                break;
            }
        }
        if (hasStale)
        {
            foreach (int number in lightPrevStates.Keys.ToArray())
            {
                if (number >= T6ClientFakeEntities.FirstEntity) continue;
                if (!entities.TryGetValue(number, out var packet) || !T6ClientScriptLightBuiltins.IsLight(packet.Image))
                    lightPrevStates.Remove(number);
            }
        }
        if (entities.Count == 0) return;
        int time = 0;
        float interpolation = 0f;
        Func<string, float>? gravity = null;
        foreach (var (number, entity) in entities)
        {
            if (number >= T6ClientFakeEntities.FirstEntity || !T6ClientScriptLightBuiltins.IsLight(entity.Image)) continue;
            if (gravity == null)
            {
                var cg = engine.cgArray ?? throw new GscTrapException(0x00436ff0, "CG_PrimaryLight has no cgame owner.");
                var dvars = engine.Dvars ?? throw new GscTrapException(0x00436ff0, "CG_PrimaryLight has no client dvar owner.");
                time = cg.time;
                interpolation = FrameInterpolation();
                gravity = name => dvars.GetFloat(dvars.FindVar(System.Text.Encoding.Latin1.GetBytes(name)));
            }
            // First sight of a packet light (ResetEntity_Internal in CG_SetNextSnap / CG_SetInitialSnapshot):
            // seed prevState from nextState.lerp so the first frame evaluates without a jump from zero.
            if (!lightPrevStates.TryGetValue(number, out byte[]? previous))
            {
                lightPrevStates[number] = previous = new byte[GL.LerpEntityState.Size];
                entity.Image.AsSpan(GL.entityState_s.lerp, GL.LerpEntityState.Size).CopyTo(previous);
            }
            int index = T6ClientScriptLightBuiltins.LightIndex(entity.Image);
            scriptPrimaryLights[index] = EvaluatePrimaryLight(entity.Image, previous, ComPrimaryLight(index, 0x00436ff0),
                time, interpolation, gravity);
        }
    }

    // ===== CG_ProcessFakeEntity (00437410), case 10 =====
    // CG_EntGetLinkToParent / CG_LinkTransformForEntity (00416280), CG_CalcEntityLerpPositions, then CG_PrimaryLight.
    internal void ProcessClientPrimaryLight(int number, Entity entity, ClientCent cent)
    {
        var cg = engine.cgArray ?? throw new GscTrapException(0x00436ff0, "CG_PrimaryLight has no cgame owner.");
        ApplyClientEntityLink(number, entity, cent);
        var dvars = engine.Dvars ?? throw new GscTrapException(0x00436ff0, "CG_PrimaryLight has no client dvar owner.");
        float Gravity(string name) => dvars.GetFloat(dvars.FindVar(System.Text.Encoding.Latin1.GetBytes(name)));
        entity.Origin = T6MissilePresentation.Evaluate(Trajectory(entity.Image, GL.LerpEntityState.pos), cg.time, Gravity);
        entity.Angles = T6MissilePresentation.Evaluate(Trajectory(entity.Image, GL.LerpEntityState.apos), cg.time, Gravity);
        if (!lightPrevStates.TryGetValue(number, out byte[]? previous))
            throw new GscTrapException(0x00436ff0, $"Primary light entity {number} has no prevState (it was not made by makelight)");
        int index = T6ClientScriptLightBuiltins.LightIndex(entity.Image);
        scriptPrimaryLights[index] = EvaluatePrimaryLight(entity.Image, previous, ComPrimaryLight(index, 0x00436ff0),
            cg.time, FrameInterpolation(), Gravity);
    }

    static T6MissilePresentation.Trajectory Trajectory(byte[] image, int field)
    {
        int t = GL.entityState_s.lerp + field;
        Vector3 V(int at) => new(BitConverter.ToSingle(image, t + at), BitConverter.ToSingle(image, t + at + 4), BitConverter.ToSingle(image, t + at + 8));
        return new(image[t + GL.trajectory_t.trType], BitConverter.ToInt32(image, t + GL.trajectory_t.trTime),
            BitConverter.ToInt32(image, t + GL.trajectory_t.trDuration), V(GL.trajectory_t.trBase), V(GL.trajectory_t.trDelta));
    }

    // ===== CG_PrimaryLight (reference 00436ff0; t6mp 0079fa80, t6zm 0079dd50) =====
    // Bit-exact with the retail routine over T6ClientPrimaryLightOracle (unicorn, Tests/ViewOracle/client_primary_light_oracle.py).
    // Colour: prevState colour * prevState intensity towards nextState colour * nextState intensity by the raw frame
    // interpolation. Direction (only a light with rotationLimit < 1): the negated forward vector of the entity's
    // angles (x87 fsin / fcos of the degrees * deg2rad), clamped to the compiled direction's cone when rotationLimit
    // > -1 (CG_ClampPrimaryLightDir 00436ec0). Origin (only translationLimit > 0): the entity's position, at most
    // translationLimit from the compiled origin. Radius, both cosines and the exponent: prevState towards nextState
    // by the interpolation clamped to [0, 1] (outside it: 0 below, 1 above).
    internal static ScriptPrimaryLight EvaluatePrimaryLight(byte[] image, byte[] previousLerp, CompiledLight compiled, int time,
        float frameInterpolation, Func<string, float> gravity)
    {
        const float Inv255 = 0.003921569f;
        ReadOnlySpan<byte> next = T6ClientScriptLightBuiltins.LightState(image), prev = previousLerp.AsSpan(GL.LerpEntityState.u, 0x18);
        float nextIntensity = BitConverter.ToSingle(next[4..]), prevIntensity = BitConverter.ToSingle(prev[4..]);
        float nextG = next[1] * Inv255, nextB = next[2] * Inv255;
        float prevR = prev[0] * Inv255 * prevIntensity, prevG = prev[1] * Inv255 * prevIntensity, prevB = prev[2] * Inv255 * prevIntensity;
        Vector3 color = new((next[0] * Inv255 * nextIntensity - prevR) * frameInterpolation + prevR,
            (nextG * nextIntensity - prevG) * frameInterpolation + prevG, (nextB * nextIntensity - prevB) * frameInterpolation + prevB);

        Vector3? dir = null;
        if (compiled.RotationLimit < 1f)
        {
            var apos = Trajectory(image, GL.LerpEntityState.apos);
            Vector3 angles = apos.Type is 0 or 1 or 14 or 10 ? apos.Base : T6MissilePresentation.Evaluate(apos, time, gravity);
            // t6mp 0079fc15: AngleVectors (0056bdc0) of the angles, forward only; then each component's sign flipped
            // (xorps with the sign mask 00c15110).
            Span<float> euler = stackalloc float[3] { angles.X, angles.Y, angles.Z }, forward = stackalloc float[3];
            GscVmMath.AngleVectors(euler, forward, default, default);
            Vector3 value = new(-forward[0], -forward[1], -forward[2]);
            if (-1f < compiled.RotationLimit) value = ClampPrimaryLightDir(value, compiled);
            dir = value;
        }
        Vector3? origin = null;
        if (0f < compiled.TranslationLimit)
        {
            var pos = Trajectory(image, GL.LerpEntityState.pos);
            Vector3 value = pos.Type is 0 or 1 or 14 or 10 ? pos.Base : T6MissilePresentation.Evaluate(pos, time, gravity);
            float dx = value.X - compiled.Origin.X, dy = value.Y - compiled.Origin.Y, dz = value.Z - compiled.Origin.Z;
            float squared = dy * dy + dx * dx + dz * dz;
            // comiss limit^2, squared; ja: an unordered compare (NaN) clamps too.
            if (!(compiled.TranslationLimit * compiled.TranslationLimit > squared))
            {
                float scale = compiled.TranslationLimit / MathF.Sqrt(squared);
                value = new(dx * scale + compiled.Origin.X, dy * scale + compiled.Origin.Y, scale * dz + compiled.Origin.Z);
            }
            origin = value;
        }
        float fraction = frameInterpolation;
        if (fraction < 0f) fraction = 0f; else if (1f < fraction) fraction = 1f;
        int nextAt = GL.entityState_s.lerp + GL.LerpEntityState.u, prevAt = GL.LerpEntityState.u;
        float Lerp(int at) { float from = BitConverter.ToSingle(previousLerp, prevAt + at); return (BitConverter.ToSingle(image, nextAt + at) - from) * fraction + from; }
        uint prevExponent = prev[3];
        int exponent = unchecked(Cvttss2si((float)unchecked((int)(next[3] - prevExponent)) * fraction) + (int)prevExponent);
        return new(color, dir, origin, Lerp(8), Lerp(0xc), Lerp(0x10), exponent);
    }

    // cvttss2si: truncation; NaN and values outside the int range give the integer indefinite (0x80000000).
    static int Cvttss2si(float value) =>
        value is >= -2147483648f and < 2147483648f ? (int)value : int.MinValue;

    // ===== CG_ClampPrimaryLightDir (reference 00436ec0; inlined in t6mp CG_PrimaryLight at 0079fc62) =====
    static Vector3 ClampPrimaryLightDir(Vector3 dir, CompiledLight compiled)
    {
        Vector3 reference = compiled.Dir;
        float dot = reference.Y * dir.Y + reference.X * dir.X + reference.Z * dir.Z;
        float limit = compiled.RotationLimit;
        // comiss dot, limit; jae: an unordered compare (NaN) clamps.
        if (dot >= limit) return dir;
        float negative = -dot;
        float scale = MathF.Sqrt((1f - limit * limit) / (1f - dot * dot));
        return new(reference.X * limit + (reference.X * negative + dir.X) * scale,
            (reference.Y * negative + dir.Y) * scale + limit * reference.Y,
            reference.Z * limit + (reference.Z * negative + dir.Z) * scale);
    }
}
