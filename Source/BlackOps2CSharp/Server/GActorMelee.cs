using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

// The actor melee: ActorCmd_Melee (t6zm 00904ea0, MP key 0x00906ac0), Actor_Melee (006ba7b0) and
// Actor_FillWeaponParms (00434810) with the muzzle tag owner (00695520).
internal sealed partial class T6ServerGame
{
    void RegisterActorMeleeMethods()
    {
        Method(0x00906ac0, (g, e) => g.ActorCmd_Melee(e));                                      // t6zm 00904ea0
    }

    // ===== t6zm 00904ea0: ActorCmd_Melee([direction]) =====
    void ActorCmd_Melee(scr_entref_t entref)
    {
        uint actor = entref.classnum == 0 ? mem.U32(T6GameMemory.Ent(entref.entnum) + GL.gentity_t.actor) : 0;
        if (actor == 0)
            GscVm.Scr_ObjectError(inst, "not an actor");                                        // 00904ecb 004e62d0
        uint hit;
        if (GscVm.Scr_GetNumParam(inst) != 0)                                                   // 00904ed7 004c4ad0
        {
            Span<float> direction = stackalloc float[3];
            GscVm.Scr_GetVector(inst, 0, direction);                                            // 00904eec 00584310
            hit = Actor_Melee(actor, new Vector3(direction[0], direction[1], direction[2]), null);
        }
        else hit = Actor_Melee(actor, null, null);                                              // 00904f08 006ba7b0
        if (hit != 0) Scr_AddEntity(hit);                                                       // 00904f18 0055b500
    }

    // ===== t6zm 00695520: Actor_GetMuzzleInfo (ECX actor, EDX muzzle, gun forward): tag_flash, cached per frame =====
    bool Actor_GetMuzzleInfo(uint actor, out Vector3 muzzle, out Vector3 gunForward)
    {
        if (mem.I32(actor + 0x25c) != level_time)
        {
            Span<float> matrix = stackalloc float[12];
            if (!G_DObjGetWorldTagMatrix(mem.U32(actor + 4), scr_const["tag_flash"], matrix))   // 0069554c 0060d5d0
            {
                muzzle = gunForward = default;
                return false;
            }
            mem.I32(actor + 0x25c) = level_time;
            mem.F32(actor + 0x260) = matrix[9]; mem.F32(actor + 0x264) = matrix[10]; mem.F32(actor + 0x268) = matrix[11];
            mem.F32(actor + 0x26c) = matrix[0]; mem.F32(actor + 0x270) = matrix[1]; mem.F32(actor + 0x274) = matrix[2];
        }
        muzzle = new(mem.F32(actor + 0x260), mem.F32(actor + 0x264), mem.F32(actor + 0x268));
        gunForward = new(mem.F32(actor + 0x26c), mem.F32(actor + 0x270), mem.F32(actor + 0x274));
        return true;
    }

    // ===== t6zm 00434810: Actor_FillWeaponParms(actor, wp) =====
    // The look axes (+170 forward, +17c right, +188 up); the muzzle and gun forward from tag_flash (the forward then
    // follows the gun), else the eye and the look forward.
    void Actor_FillWeaponParms(uint actor, T6WeaponParms wp)
    {
        wp.Forward = new(mem.F32(actor + 0x170), mem.F32(actor + 0x174), mem.F32(actor + 0x178));
        wp.Right = new(mem.F32(actor + 0x17c), mem.F32(actor + 0x180), mem.F32(actor + 0x184));
        wp.Up = new(mem.F32(actor + 0x188), mem.F32(actor + 0x18c), mem.F32(actor + 0x190));
        if (Actor_GetMuzzleInfo(actor, out Vector3 muzzle, out Vector3 gunForward))             // 00434875 00695520
        {
            wp.MuzzleTrace = muzzle;
            wp.GunForward = gunForward;
            wp.Forward = gunForward;
            return;
        }
        Actor_UpdateEyeInformation(actor);                                                      // 00434883 0068c3e0
        wp.MuzzleTrace = new(mem.F32(actor + 0x244), mem.F32(actor + 0x248), mem.F32(actor + 0x24c));
        wp.GunForward = wp.Forward;
    }

    // ===== t6zm 006ba7b0: Actor_Melee(actor, direction, offset) =====
    uint Actor_Melee(uint actor, Vector3? direction, Vector3? offset)
    {
        uint entity = mem.U32(actor + 4);
        uint weapon = G_GetWeaponForFullName(S(sl.SL_ConvertToString(mem.U16(actor + 0x4de)))); // 006ba7c5 0047bbf0, 005dda90
        if (mem.I32(actor + 0x14c) == level_time) return 0;                                     // shoot.lastShotTime
        mem.I32(actor + 0x14c) = level_time;
        uint target = Actor_GetTargetSentient(actor);                                           // 006ba7f4 004ced90
        var wp = new T6WeaponParms();
        Actor_FillWeaponParms(actor, wp);                                                       // 006ba801 00434810
        wp.Weapon = weapon; wp.Variant = WeaponDefs.Variant(weapon); wp.Def = WeaponDefs.Def(weapon);   // 006ba80c 005dfef0
        Actor_UpdateEyeInformation(actor);                                                      // 006ba81a 0068c3e0
        Vector3 muzzle = new(mem.F32(actor + 0x244), mem.F32(actor + 0x248), mem.F32(actor + 0x24c));
        if (offset is { } add) muzzle = new(add.X + muzzle.X, add.Y + muzzle.Y, add.Z + muzzle.Z);
        wp.MuzzleTrace = muzzle;
        bool dog = mem.I32(actor + 0xc) is 0 or 3;                                              // 004d52a0
        float fx, fy, fz;
        bool normalize = true;
        if (target != 0)
        {
            float[] eye = dog
                ? Sentient_GetThirdPersonEyePosition(target)                                    // retail 007be5a0 (t6zm 0054b520)
                : Sentient_GetEye(target);                                                      // 006ba87e 00495110
            fx = eye[0] - muzzle.X; fy = eye[1] - muzzle.Y; fz = eye[2] - muzzle.Z;
            if (direction is { } d)
            {
                float planar = fy * fy + fx * fx;
                float wanted = d.X * d.X + d.Y * d.Y;
                float scale = MathF.Sqrt(planar) / MathF.Sqrt(wanted);
                fx = d.X * scale; fy = d.Y * scale;
            }
        }
        else if (direction is { } d) { fx = d.X; fy = d.Y; fz = d.Z; }
        else { fx = fy = fz = 0f; normalize = false; }
        if (normalize)
        {
            float sum = fy * fy + fx * fx;
            float length = MathF.Sqrt(sum + fz * fz);
            float reciprocal = 1f / (-length >= 0f ? 1f : length);
            wp.Forward = new(fx * reciprocal, fy * reciprocal, fz * reciprocal);
        }
        mem.U32(entity + (uint)GL.entityState_s.weapon) = weapon;                               // 006ba969 s.weapon
        if (dog)
        {
            // retail 00792930 (t6zm 006ba9b5): dogs use ai_meleeRange, ai_meleeWidth, ai_meleeHeight.
            float range = DvarFloat("ai_meleeRange");
            float width = DvarFloat("ai_meleeWidth");
            float height = DvarFloat("ai_meleeHeight");
            return Weapon_Melee(entity, wp, range, width, height, level_time);
        }
        // 006ba987: range 64 (c7b990), width 5 (c56810), height 30 (bdaf44) for every non-dog species.
        return Weapon_Melee(entity, wp, 64f, 5f, 30f, level_time);                              // 006ba9ea 006d9620
    }

    // ===== retail 007be5a0 (t6zm 0054b520): Sentient_GetThirdPersonEyePosition =====
    // For an actor sentient: updated eyeInfo.pos. For a player sentient: currentOrigin + (0, 0, viewHeightCurrent * 0.7f).
    float[] Sentient_GetThirdPersonEyePosition(uint sentient)
    {
        uint ent = mem.U32(sentient);
        uint actor = mem.U32(ent + GL.gentity_t.actor);
        if (actor != 0)
        {
            Actor_UpdateEyeInformation(actor);
            return [mem.F32(actor + 0x244), mem.F32(actor + 0x248), mem.F32(actor + 0x24c)];
        }
        uint client = mem.U32(ent + GE.client);
        float viewHeight = client != 0 ? mem.F32(client + GL.playerState_s.viewHeightCurrent) : 0f;
        return
        [
            mem.F32(ent + GE.r_currentOrigin),
            mem.F32(ent + GE.r_currentOrigin + 4),
            mem.F32(ent + GE.r_currentOrigin + 8) + viewHeight * 0.7f,
        ];
    }
}
