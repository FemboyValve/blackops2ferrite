using System.Numerics;
using T6.Content;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    Vector3 G_GetShieldTagNormal(uint ent)
    {
        bool scriptShield = IsShieldEntity(ent);
        uint client = mem.U32(ent + GE.client);
        ushort tag = scriptShield ? scr_const["tag_weapon"] : client != 0 ? mem.U16(client + (uint)GC.AfterSess(GL.gclient_t.attachShieldTagName)) : (ushort)0;
        var obj = Com_GetServerDObj(mem.I32(ent + GE.s_number));
        if (obj == null || tag == 0) return Vector3.UnitZ;
        string name = S(sl.SL_ConvertToString(tag));
        T6BoneSample[][]? poses = null;
        if (client != 0) { UpdatePlayerPose(ent, obj); poses = PlayerDObjPoses(obj); }
        else if (obj.Playback.Length == obj.Models.Length) poses = PlayerDObjPoses(obj);
        for (int m = 0; m < obj.Models.Length; ++m)
        {
            var model = PoseSampler.Model(obj.Models[m]);
            int bone = model.Bones.FindIndex(b => b.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (bone < 0) continue;
            Quaternion rotation = poses == null ? model.Bones[bone].ModelRotation : poses[m][bone].Rotation;
            Vector3 axis = Vector3.Transform(name.Equals("tag_stowed_back", StringComparison.OrdinalIgnoreCase) ? -Vector3.UnitY : Vector3.UnitX, rotation);
            T6View.AngleVectors(new(mem.F32(ent + GE.r_currentAngles), mem.F32(ent + GE.r_currentAngles + 4), mem.F32(ent + GE.r_currentAngles + 8)), out var forward, out var right, out var up);
            return forward * axis.X - right * axis.Y + up * axis.Z;
        }
        Com_Printf(0x1a, $"Couldn't get matrix for tag \"{name}\" on ent {mem.I32(ent + GE.s_number)}.\n");
        return Vector3.UnitZ;
    }

    // CalcRicochet00566d90: project the surface normal perpendicular to -incoming,
    // with its recovered downward-normal adjustment and fast normalization.
    internal static Vector3 ShieldRicochetDirection(Vector3 incoming, Vector3 normal)
    {
        float nx = normal.X, ny = normal.Y, nz = normal.Z;
        static float Inv(float lengthSq)
        {
            float inverse = BitConverter.Int32BitsToSingle(0x5f3759df - (BitConverter.SingleToInt32Bits(lengthSq) >> 1));
            return (1.5f - lengthSq * .5f * inverse * inverse) * inverse;
        }
        if (nz < 0f)
        {
            nz = MathF.Min(nz + .5f, .1f);
            float inv = Inv(ny * ny + nx * nx + nz * nz);
            nx *= inv; ny *= inv; nz *= inv;
        }
        float ix = -incoming.X, iy = -incoming.Y, iz = -incoming.Z;
        float cx = ny * iz - nz * iy, cz = nx * iy - ny * ix, cy = nz * ix - nx * iz;
        Vector3 result = new(cz * iy - cy * iz, cx * iz - cz * ix, cy * ix - cx * iy);
        float inverseLength = Inv(result.Y * result.Y + result.X * result.X + result.Z * result.Z);
        return result * inverseLength;
    }

    void BulletRicochet(ref uint seed, uint hitEnt, uint attacker, uint weapon, Vector3 contact, Vector3 normal, Vector3 incoming, int gameTime)
    {
        var variant = WeaponDefs.Variant(weapon); var def = variant.WeapDef!;
        if (def.weapType != 0 || def.bBulletImpactExplode || def.weapClass is 3 or 13) return;
        seed = seed * 0x343fd + 0x269ec3;
        float random = (seed >> 17) * (1f / 32768f);
        if (random > DvarFloatOrZero("bullet_ricochetBaseChance") || Vector3.Dot(normal, incoming) > 0f) return;
        if (attacker == 0) attacker = hitEnt;
        Vector3 direction = ShieldRicochetDirection(incoming, normal), muzzle = contact + direction;
        var wp = new T6WeaponParms { Forward = direction, MuzzleTrace = muzzle, Weapon = weapon, Variant = variant, Def = def };
        Bullet_Fire(attacker, 0f, wp, attacker, gameTime);
        uint temp = G_TempEntity([muzzle.X,muzzle.Y,muzzle.Z], 0x24); // source eType0x39.
        mem.U32(temp + GL.entityState_s.weapon) = weapon;
        mem.I32(temp + GL.entityState_s.eventParm) = DirToByte(direction);
        mem.U16(temp + GL.entityState_s.otherEntityNum) = (ushort)mem.I32(hitEnt + GE.s_number);
    }

    bool Bullet_ProcessShieldHit(ref uint seed, T6BulletFireParams bp, T6BulletTraceResults br, uint weapon, uint attacker, int gameTime)
    {
        uint ent = br.HitEnt;
        if (mem.U16(ent + GE.s_eType) != 1 && !IsShieldEntity(ent)) return true;
        BulletRicochet(ref seed, ent, attacker, weapon, br.HitPos, G_GetShieldTagNormal(ent), bp.Dir, gameTime);
        return false;
    }

    // XModelTraceLineAnimated00722250. These are authored collision triangles (collSurfs),
    // not visual XSurface indices. DObjTraceline priority101 uses this as confirmation only,
    // retaining the bone bounds' fraction, normal and hit identity.
    bool ConfirmAnimatedModelHit(uint ent, uint header, T6SkeletalModel model, T6BoneSample[] pose,
        int baseBone, Vector3 start, Vector3 end) =>
        TraceAnimatedModel(ent, header, model, pose, baseBone, start, end, uint.MaxValue, 1f, out _);

    readonly record struct AnimatedModelHit(float Fraction, Vector3 Normal, uint SurfaceFlags, uint Contents, int Bone);

    bool TraceAnimatedModel(uint ent, uint header, T6SkeletalModel model, T6BoneSample[] pose,
        int baseBone, Vector3 start, Vector3 end, uint mask, float limit, out AnimatedModelHit hit)
    {
        hit = new(limit, Vector3.Zero, 0, 0, -1);
        XMemory z = Database.Memory;
        if (z.I16(header + L.XModel.collLod) < 0) return false;
        uint surfaces = z.U32(header + L.XModel.collSurfs);
        uint count = z.U32(header + L.XModel.numCollSurfs);
        Span<float> lo = stackalloc float[3], hi = stackalloc float[3], inv = stackalloc float[3];
        for (uint i = 0; i < count; ++i)
        {
            uint surface = surfaces + i * (uint)L.XModelCollSurf_s.Size;
            uint contents = z.U32(surface + L.XModelCollSurf_s.contents);
            if ((contents & mask) == 0) continue;
            int bone = z.I32(surface + L.XModelCollSurf_s.boneIdx);
            if ((uint)bone >= model.Bones.Count) throw new InvalidDataException($"XModel {model.Name}: collision surface bone {bone} is invalid");
            int global = baseBone + bone;
            if (global < 160 && (mem.U32(ent + GL.entityState_s.partBits + (uint)(global >> 5) * 4) & (0x80000000u >> (global & 31))) != 0) continue;
            var bind = model.Bones[bone]; var sample = pose[bone];
            Vector3 BindSpace(Vector3 p) => Vector3.Transform(Vector3.Transform(p - sample.Translation,
                Quaternion.Conjugate(sample.Rotation)), bind.ModelRotation) + bind.ModelTranslation;
            bool basePose = sample.Rotation == bind.ModelRotation && sample.Translation == bind.ModelTranslation;
            Vector3 a = basePose ? start : BindSpace(start), b = basePose ? end : BindSpace(end);
            for (uint j = 0; j < 3; ++j)
            {
                lo[(int)j] = z.F32(surface + L.XModelCollSurf_s.mins + j * 4);
                hi[(int)j] = z.F32(surface + L.XModelCollSurf_s.maxs + j * 4);
                float d = a[(int)j] - b[(int)j]; inv[(int)j] = d == 0f ? 0f : 1f / d;
            }
            if (!IntersectExtentsAabb([a.X,a.Y,a.Z], [b.X,b.Y,b.Z], inv, lo, hi, hit.Fraction)) continue;
            uint tris = z.U32(surface + L.XModelCollSurf_s.collTris);
            int n = z.I32(surface + L.XModelCollSurf_s.numCollTris);
            for (int t = 0; t < n; ++t)
            {
                uint tri = tris + (uint)t * L.XModelCollTri_s.Size;
                Vector4 V4(uint p) => new(z.F32(p), z.F32(p+4), z.F32(p+8), z.F32(p+12));
                Vector4 plane = V4(tri);
                if (ShieldCollisionTriangle(a, b, plane, V4(tri+16), V4(tri+32), out float fraction, hit.Fraction))
                    hit = new(fraction, new(plane.X,plane.Y,plane.Z), z.U32(surface + L.XModelCollSurf_s.surfFlags), contents, bone);
            }
        }
        return hit.Bone >= 0;
    }

    // DObjGeomTraceline00715fd0: model-local collision geometry, no hit-location priority map.
    void TraceDObjGeometry(uint ent, T6ServerDObj dobj, Vector3 start, Vector3 end, uint mask, ref T6Trace trace)
    {
        uint client = mem.U32(ent + GE.client);
        if (client != 0) UpdatePlayerPose(ent, dobj);
        bool posed = dobj.Playback.Length == dobj.Models.Length;
        if (!posed && mem.U32(ent + GL.gentity_t.pAnimTree) != 0)
            throw Trap(0x0064c140, $"G_DObjCalcPose entity {dobj.Entity}: script model animation tree sampling remains unported");
        T6BoneSample[][]? poses = posed ? PlayerDObjPoses(dobj) : null;
        T6View.AngleVectors(new(mem.F32(ent + GE.r_currentAngles),mem.F32(ent + GE.r_currentAngles+4),mem.F32(ent + GE.r_currentAngles+8)),
            out var forward, out var right, out var up);
        Vector3 origin = EntOrigin(ent), left = -right;
        Vector3 Local(Vector3 p) { p -= origin; return new(Vector3.Dot(p,forward),Vector3.Dot(p,left),Vector3.Dot(p,up)); }
        Vector3 a = Local(start), b = Local(end);
        int baseBone = 0;
        for (int m = 0; m < dobj.Models.Length; ++m)
        {
            var model = PoseSampler.Model(dobj.Models[m]);
            // G_DObjCalcPose with no XAnimTree selects authored baseMat, not an invented capsule/hull.
            T6BoneSample[] pose = poses == null ? DObjBindPoses(dobj)[m] : poses[m];
            if (TraceAnimatedModel(ent,dobj.Models[m],model,pose,baseBone,a,b,mask,trace.Fraction,out var hit))
            {
                Vector3 n = forward * hit.Normal.X + left * hit.Normal.Y + up * hit.Normal.Z;
                trace = trace with { Fraction=hit.Fraction,Normal=n,Sflags=hit.SurfaceFlags,Cflags=mem.U32(ent+GE.r_contents),
                    HitType=T6TraceHitType.Entity,HitId=dobj.Entity,ModelIndex=(ushort)m,BoneIndex=(byte)hit.Bone,
                    PartName=HitPartString(model.Bones[hit.Bone].Name),PartGroup=0,AllSolid=false,StartSolid=false,Walkable=false };
            }
            baseBone += model.Bones.Count;
        }
    }

    // Source's one-sided plane entry + exact intersection s/t. Keep rejection comparisons
    // rather than positive acceptance so the native unordered comparisons remain visible.
    internal static bool ShieldCollisionTriangle(Vector3 start, Vector3 end, Vector4 plane, Vector4 svec, Vector4 tvec, out float fraction, float limit = 1f)
    {
        fraction = limit;
        float de = (plane.X * end.X + plane.Y * end.Y) + plane.Z * end.Z - plane.W;
        if (de >= 0f) return false;
        float ds = (plane.Y * start.Y + plane.X * start.X) + plane.Z * start.Z - plane.W;
        if (0f >= ds) return false;
        float denominator = ds - de;
        fraction = (ds - .125f) / denominator;
        if (!(fraction >= 0f)) fraction = 0f;
        if (fraction >= limit) return false;
        Vector3 point = start + (end - start) * (ds / denominator);
        float s = (svec.Y * point.Y + point.X * svec.X) + svec.Z * point.Z - svec.W;
        const float min = -0.001f, max = 1.001f; // retail ba83126f /3f8020c5.
        if (min > s || s > max) return false;
        float t = (tvec.Y * point.Y + tvec.X * point.X) + tvec.Z * point.Z - tvec.W;
        if (min > t || t + s > max) return false;
        return true;
    }
}
