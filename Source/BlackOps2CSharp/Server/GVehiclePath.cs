using T6.Content.Gsc;
using VN = T6.Game.GL.vehicle_node_t;
using VPP = T6.Game.GL.vehicle_pathpos_t;

namespace T6.Game;

// ============================================================================
// Vehicle paths (Docs/T6VehiclePort.md): the path position of a vehicle_t (vehicle_pathpos_t, vehicle_t +0),
// spline setup, and the VP_* path maths. Transcribed from the t6mp / dedicated server Vehicle\g_vehicle_path.cpp
// and CIL_library\source_part135.cpp bodies.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>s_invalidAngles (t6mp 00d51b2c): the angles of a node without angles; the image holds (pi, pi, pi) as floats.</summary>
    const float VehicleNodeInvalidAngle = 3.1415927f;

    const int PT_OLD_SPLINE = 0, PT_SPLINE = 1;
    const float VehSplineLookaheadTime = 1.3f;                                                  // lookahead_time (00ea29cc)
    const float VehSplineReverseThresh2 = 625.0f;                                               // reverseThresh2 (00ea29c8)
    const float VehSplineMinMove = 0.1f;                                                        // MINIMUM_Z_NEAR_DEPTHHACK (00ab63ac)
    const float VehPathAdvanceThreshold = 0.9f;                                                 // MAINTENANCE_THRESHOLD_SHARDS (00ab743c)
    const double VehSplineStepMin = 0.01;                                                       // ___real_3f847ae147ae147b

    // The spline member of vehicle_node_t's union (+0x38): nextIdx, prevIdx (shorts), length, a vec3, t.
    const int VN_nextIdx = VN.field13_0x38, VN_prevIdx = VN.field13_0x38 + 2, VN_length = VN.field13_0x38 + 4,
        VN_dir = VN.field13_0x38 + 8, VN_t = VN.field13_0x38 + 0x14;

    // ===== t6mp 0063a480: G_VehInitPathPos(vpp) (server 0061cd80) =====
    // No node, no progress; a custom path is released (inUse = 0) and an AI path disowned (owner = 0x3ff); the two
    // switch nodes are cleared WITHOUT releasing their strings (the callers that own strings clear the nodes first).
    void G_VehInitPathPos(uint vpp)
    {
        mem.I16(vpp + VPP.prevIdx) = -1;
        mem.I16(vpp + VPP.nodeIdx) = -1;
        mem.I16(vpp + VPP.endOfPath) = 0;
        mem.F32(vpp + VPP.frac) = 0.0f;
        mem.F32(vpp + VPP.speed) = 0.0f;
        mem.F32(vpp + VPP.lookAhead) = 0.0f;
        mem.F32(vpp + VPP.slide) = 0.0f;
        mem.F32(vpp + VPP.distanceTraveled) = 0.0f;
        uint customPath = mem.U32(vpp + VPP.customPath);
        if (customPath != 0)
            mem.U8(customPath + 0x200) = 0;                                                     // 0063a4be: vehicle_custom_path_t.inUse
        uint aiPath = mem.U32(vpp + VPP.aiPath);
        if (aiPath != 0)
            mem.I32(aiPath + 0x408) = 0x3ff;                                                    // 0063a4ce: path_t.owner
        mem.U32(vpp + VPP.customPath) = 0;
        mem.U32(vpp + VPP.aiPath) = 0;
        for (uint i = 0; i < 9; ++i)                                                            // origin, angles, lookPos
            mem.F32(vpp + VPP.origin + i * 4) = 0.0f;
        VehResetSwitchNodes(vpp);
    }

    void VehResetSwitchNodes(uint vpp)
    {
        for (uint n = 0; n < 2; ++n)
        {
            uint node = vpp + VPP.switchNode + n * VN.Size;
            mem.I32(node + VN.flags) = 0;
            mem.F32(node + VN.speed) = -1.0f;
            mem.F32(node + VN.lookAhead) = -1.0f;
            mem.F32(node + VN.radius) = -1.0f;
            mem.F32(node + VN.tension) = -1.0f;
            mem.U16(node + VN.name) = 0;
            mem.U16(node + VN.target) = 0;
            mem.U16(node + VN.target2) = 0;
            mem.U16(node + VN.script_linkname) = 0;
            mem.U16(node + VN.script_noteworthy) = 0;
            mem.I16(node + VN.index) = -1;
            for (uint i = 0; i < 3; ++i)
            {
                mem.F32(node + VN.origin + i * 4) = 0.0f;
                mem.F32(node + VN_dir + i * 4) = 0.0f;
                mem.F32(node + VN.angles + i * 4) = VehicleNodeInvalidAngle;
            }
            mem.F32(node + VN_length) = 0.0f;
            mem.F32(node + VN_t) = 0.0f;
            mem.I16(node + VN_nextIdx) = -1;
            mem.I16(node + VN_prevIdx) = -1;
        }
    }

    // ===== server 0061cfc0: G_VehSetUpPathPos(vpp, nodeIdx) =====
    void G_VehSetUpPathPos(uint vpp, short nodeIdx)
    {
        uint node = VP_GetNode(nodeIdx);
        mem.I16(vpp + VPP.prevIdx) = nodeIdx;
        mem.I16(vpp + VPP.nodeIdx) = nodeIdx;
        mem.I16(vpp + VPP.endOfPath) = 0;
        mem.F32(vpp + VPP.frac) = 0.0f;
        mem.F32(vpp + VPP.speed) = mem.F32(node + VN.speed);
        mem.I32(vpp + VPP.use_spline_speed) = 1;
        mem.F32(vpp + VPP.lookAhead) = mem.F32(node + VN.lookAhead);
        mem.F32(vpp + VPP.slide) = (mem.I32(node + VN.flags) & VN_FLAG_ROTATE) != 0 ? 1.0f : 0.0f;
        mem.I32(vpp + VPP.flags) = 0;
        mem.U32(vpp + VPP.customPath) = 0;
        mem.F32(vpp + VPP.manualTime) = 0.0f;
        mem.F32(vpp + VPP.width) = mem.F32(node + VN.radius);
        mem.F32(vpp + VPP.widthLookAheadFrac) = 0.0f;
        int pathType = (mem.I32(node + VN.flags) & VN_FLAG_SPLINE_START) != 0 ? PT_SPLINE : PT_OLD_SPLINE;
        mem.I32(vpp + VPP.path_type) = pathType;
        uint aiPath = mem.U32(vpp + VPP.aiPath);
        if (aiPath != 0)
            mem.I32(aiPath + 0x408) = 0x3ff;
        mem.U32(vpp + VPP.customPath) = 0;
        mem.U32(vpp + VPP.aiPath) = 0;
        for (uint i = 0; i < 3; ++i)
        {
            float o = mem.F32(node + VN.origin + i * 4);
            mem.F32(vpp + VPP.origin + i * 4) = o;
            mem.F32(vpp + VPP.lookPos + i * 4) = o;
            mem.F32(vpp + VPP.angles + i * 4) = mem.F32(node + VN.angles + i * 4);
        }
        VehResetSwitchNodes(vpp);
        if (pathType == PT_SPLINE)
        {
            mem.F32(vpp + VPP.t) = 0.0f;
            mem.I16(vpp + VPP.startNodeIdx) = nodeIdx;
            mem.F32(vpp + VPP.tot_len) = 0.0f;
            mem.I32(vpp + VPP.use_spline_speed) = 1;
            int cur = nodeIdx;
            uint curNode = node;
            if (mem.I16(curNode + VN_nextIdx) >= 0)
            {
                float totLen = 0.0f;
                do
                {
                    totLen += mem.F32(curNode + VN_length);
                    mem.F32(vpp + VPP.tot_len) = totLen;
                    cur = mem.I16(curNode + VN_nextIdx);
                    curNode = VP_GetNode(cur);
                } while (mem.I16(curNode + VN_nextIdx) >= 0);
            }
            mem.F32(vpp + VPP.tot_time) = 0.0f;
            if (mem.F32(vpp + VPP.tot_len) > 0.0f)
            {
                do
                {
                    float prevT = mem.F32(vpp + VPP.t);
                    mem.F32(vpp + VPP.tot_time) = mem.F32(vpp + VPP.tot_time) + VehFrameTime;
                    VP_Advance(vpp, VehFrameTime, mem.I32(vpp + VPP.use_spline_speed) != 0, true);
                    if (mem.F32(vpp + VPP.t) <= prevT)
                        break;
                } while (mem.F32(vpp + VPP.t) != 1.0f);
            }
            short startIdx = mem.I16(vpp + VPP.startNodeIdx);
            uint startNode = VP_GetNode(startIdx);
            mem.I16(vpp + VPP.nodeIdx) = startIdx;
            mem.F32(vpp + VPP.t) = 0.0f;
            for (uint i = 0; i < 3; ++i)
            {
                float o = mem.F32(startNode + VN.origin + i * 4);
                float a = mem.F32(startNode + VN.angles + i * 4);
                mem.F32(vpp + VPP.origin + i * 4) = o;
                mem.F32(vpp + VPP.angles + i * 4) = a;
                mem.F32(vpp + VPP.lookPos + i * 4) = o;
                mem.F32(vpp + VPP.origin_on_spline + i * 4) = o;
                mem.F32(vpp + VPP.angles_on_spline + i * 4) = a;
                mem.F32(vpp + VPP.lookPos_on_spline + i * 4) = o;
            }
        }
    }

    // ===== server 0061b3f0: GetCurrNode(vpp) =====
    uint GetCurrNode(uint vpp)
    {
        float t = mem.F32(vpp + VPP.t);
        if (t > 1.0f)
        {
            t = 1.0f;
            mem.F32(vpp + VPP.t) = 1.0f;
        }
        if (t < 0.0f)
        {
            t = 0.0f;
            mem.F32(vpp + VPP.t) = 0.0f;
        }
        uint curr = VP_GetNode(mem.I16(vpp + VPP.nodeIdx));
        short nextIdx = mem.I16(curr + VN_nextIdx);
        uint next = nextIdx >= 0 ? VP_GetNode(nextIdx) : curr;
        if (mem.F32(next + VN_t) < t)
        {
            while (true)
            {
                curr = next;
                nextIdx = mem.I16(curr + VN_nextIdx);
                if (nextIdx < 0)
                    break;
                uint cand = VP_GetNode(nextIdx);
                if (curr == cand)
                    break;
                next = cand;
                if (mem.F32(vpp + VPP.t) <= mem.F32(cand + VN_t))
                    break;
            }
        }
        if (t < mem.F32(curr + VN_t))
        {
            while (true)
            {
                short prevIdx = mem.I16(curr + VN_prevIdx);
                if (prevIdx < 0)
                    break;
                uint prev = VP_GetNode(prevIdx);
                if (prev == curr)
                    return prev;
                curr = prev;
                if (mem.F32(prev + VN_t) <= mem.F32(vpp + VPP.t))
                    return prev;
            }
        }
        return curr;
    }

    // ===== server 0061b4d0: VP_CalcPos(vpp) =====
    void VP_CalcPos(uint vpp)
    {
        uint n1 = GetCurrNode(vpp);
        short nextIdx = mem.I16(n1 + VN_nextIdx);
        uint n2 = nextIdx >= 0 ? VP_GetNode(nextIdx) : n1;
        mem.I16(vpp + VPP.nodeIdx) = (short)((n1 - VehNodesAddress) / VN.Size);
        short prevIdx = mem.I16(n1 + VN_prevIdx);
        uint n0 = prevIdx >= 0 ? VP_GetNode(prevIdx) : n1;
        short next2Idx = mem.I16(n2 + VN_nextIdx);
        uint n3 = next2Idx >= 0 ? VP_GetNode(next2Idx) : n2;

        float frac = (mem.F32(vpp + VPP.t) - mem.F32(n1 + VN_t)) / (mem.F32(n2 + VN_t) - mem.F32(n1 + VN_t));
        mem.F32(vpp + VPP.frac) = frac;
        float tension = (mem.F32(n2 + VN.tension) - mem.F32(n1 + VN.tension)) * frac + mem.F32(n1 + VN.tension);
        float f2 = frac * frac;
        float negTension = -tension;
        float f3 = f2 * frac;
        float w0 = f2 * (tension * 2.0f) + f3 * negTension + negTension * frac;
        float w1 = f2 * (tension - 3.0f) + f3 * (2.0f - tension) + frac * 0.0f + 1.0f;
        float w2 = f2 * (3.0f - tension * 2.0f) + f3 * (tension - 2.0f) + tension * frac;
        float w3 = f2 * negTension + f3 * tension + frac * 0.0f;
        // Preserve previous, current, next, next-next addition order (matches retail ZM 0x5a7185..0x5a729b).
        for (uint i = 0; i < 3; ++i)
        {
            float pos = mem.F32(n0 + VN.origin + i * 4) * w0
                + mem.F32(n1 + VN.origin + i * 4) * w1
                + mem.F32(n2 + VN.origin + i * 4) * w2
                + mem.F32(n3 + VN.origin + i * 4) * w3;
            mem.F32(vpp + VPP.origin + i * 4) = pos;
            mem.F32(vpp + VPP.origin_on_spline + i * 4) = pos;
        }
    }

    // ===== server 0061b750: VP_Advance(vpp, dt, use_spline_speed, drivePath) =====
    void VP_Advance(uint vpp, float dt, bool useSplineSpeed, bool drivePath)
    {
        float remaining = dt * mem.F32(vpp + VPP.speed);
        int iter = 0;
        if ((double)remaining <= VehSplineStepMin)
            return;
        do
        {
            float savedT = mem.F32(vpp + VPP.t);
            short savedNodeIdx = mem.I16(vpp + VPP.nodeIdx);
            float savedOx = mem.F32(vpp + VPP.origin), savedOy = mem.F32(vpp + VPP.origin + 4), savedOz = mem.F32(vpp + VPP.origin + 8);
            float savedSx = mem.F32(vpp + VPP.origin_on_spline), savedSy = mem.F32(vpp + VPP.origin_on_spline + 4), savedSz = mem.F32(vpp + VPP.origin_on_spline + 8);
            if (useSplineSpeed)
            {
                uint curr = GetCurrNode(vpp);
                short nextIdx = mem.I16(curr + VN_nextIdx);
                if (nextIdx < 0 || curr == VP_GetNode(nextIdx))
                    mem.F32(vpp + VPP.speed) = mem.F32(curr + VN.speed);
                else
                {
                    uint next = VP_GetNode(nextIdx);
                    mem.F32(vpp + VPP.speed) = ((mem.F32(vpp + VPP.t) - mem.F32(curr + VN_t))
                        / (mem.F32(next + VN_t) - mem.F32(curr + VN_t)))
                        * (mem.F32(next + VN.speed) - mem.F32(curr + VN.speed))
                        + mem.F32(curr + VN.speed);
                }
            }
            float ox = mem.F32(vpp + VPP.origin), oy = mem.F32(vpp + VPP.origin + 4), oz = mem.F32(vpp + VPP.origin + 8);
            mem.F32(vpp + VPP.t) = (dt * mem.F32(vpp + VPP.speed)) / mem.F32(vpp + VPP.tot_len) + mem.F32(vpp + VPP.t);
            VP_CalcPos(vpp);
            if (drivePath)
                return;
            iter++;
            if (iter > 5)
                return;
            float dx = mem.F32(vpp + VPP.origin) - ox;
            float dy = mem.F32(vpp + VPP.origin + 4) - oy;
            float dz = mem.F32(vpp + VPP.origin + 8) - oz;
            float moved = MathF.Sqrt(dy * dy + dx * dx + dz * dz);
            if (moved < VehSplineMinMove)
                return;
            float nextRem = remaining - moved;
            if (nextRem <= 0.0f && remaining < -nextRem && iter > 1)
            {
                mem.F32(vpp + VPP.t) = savedT;
                mem.I16(vpp + VPP.nodeIdx) = savedNodeIdx;
                mem.F32(vpp + VPP.origin) = savedOx;
                mem.F32(vpp + VPP.origin + 4) = savedOy;
                mem.F32(vpp + VPP.origin + 8) = savedOz;
                mem.F32(vpp + VPP.origin_on_spline) = savedSx;
                mem.F32(vpp + VPP.origin_on_spline + 4) = savedSy;
                mem.F32(vpp + VPP.origin_on_spline + 8) = savedSz;
            }
            remaining = nextRem;
        } while ((double)remaining > VehSplineStepMin);
    }

    // ===== server 00618f30: VP_CopyNode(from, to) =====
    void VP_CopyNode(uint from, uint to)
    {
        sl.Scr_SetString(ref mem.U16(to + VN.name), mem.U16(from + VN.name));
        sl.Scr_SetString(ref mem.U16(to + VN.target), mem.U16(from + VN.target));
        sl.Scr_SetString(ref mem.U16(to + VN.target2), mem.U16(from + VN.target2));
        sl.Scr_SetString(ref mem.U16(to + VN.script_linkname), mem.U16(from + VN.script_linkname));
        sl.Scr_SetString(ref mem.U16(to + VN.script_noteworthy), mem.U16(from + VN.script_noteworthy));
        mem.I16(to + VN.index) = mem.I16(from + VN.index);
        mem.I32(to + VN.flags) = mem.I32(from + VN.flags);
        mem.F32(to + VN.speed) = mem.F32(from + VN.speed);
        mem.F32(to + VN.lookAhead) = mem.F32(from + VN.lookAhead);
        for (uint i = 0; i < 3; ++i)
        {
            mem.F32(to + VN.origin + i * 4) = mem.F32(from + VN.origin + i * 4);
            mem.F32(to + VN_dir + i * 4) = mem.F32(from + VN_dir + i * 4);
            mem.F32(to + VN.angles + i * 4) = mem.F32(from + VN.angles + i * 4);
        }
        mem.F32(to + VN_length) = mem.F32(from + VN_length);
        mem.I16(to + VN_nextIdx) = mem.I16(from + VN_nextIdx);
        mem.I16(to + VN_prevIdx) = mem.I16(from + VN_prevIdx);
    }

    // ===== server 00619c40: VP_GetNodeLookDir(original_node, lookDir) =====
    void VP_GetNodeLookDir(uint originalNode, Span<float> lookDir)
    {
        float dist = mem.F32(originalNode + VN.lookAhead) * mem.F32(originalNode + VN.speed);
        uint node = originalNode;
        float step = dist;
        int numNodes = VehNumNodes;
        for (int i = 0; i < numNodes; )
        {
            short nextIdx = mem.I16(node + VN_nextIdx);
            i++;
            step = 1.0f;
            if (nextIdx < 0)
                break;
            float len = mem.F32(node + VN_length);
            if (len == 0.0f)
                break;
            step = dist;
            if (dist < len)
                break;
            node = VP_GetNode(nextIdx);
            dist -= len;
            step = dist;
        }
        float lx = (step * mem.F32(node + VN_dir) + mem.F32(node + VN.origin)) - mem.F32(originalNode + VN.origin);
        float ly = (mem.F32(node + VN_dir + 4) * step + mem.F32(node + VN.origin + 4)) - mem.F32(originalNode + VN.origin + 4);
        float lz = (mem.F32(node + VN_dir + 8) * step + mem.F32(node + VN.origin + 8)) - mem.F32(originalNode + VN.origin + 8);
        float length = MathF.Sqrt(lx * lx + ly * ly + lz * lz);
        if (-length >= 0.0f)
            length = 1.0f;
        float inv = 1.0f / length;
        lookDir[0] = lx * inv;
        lookDir[1] = inv * ly;
        lookDir[2] = lz * inv;
    }

    // ===== server 00619d70: VP_GetLookAheadXYZ(vpp, lookXYZ) =====
    void VP_GetLookAheadXYZ(uint vpp, Span<float> lookXYZ)
    {
        uint node = VP_GetNode(mem.I16(vpp + VPP.nodeIdx));
        float dist = mem.F32(node + VN_length) * mem.F32(vpp + VPP.frac)
            + mem.F32(vpp + VPP.lookAhead) * mem.F32(vpp + VPP.speed)
            + mem.F32(vpp + VPP.widthLookAheadFrac) * mem.F32(vpp + VPP.width);
        int numNodes = VehNumNodes;
        for (int i = 0; i < numNodes; )
        {
            short nextIdx = mem.I16(node + VN_nextIdx);
            i++;
            float len = mem.F32(node + VN_length);
            if (nextIdx < 0 || len == 0.0f)
            {
                dist = 0.0f;
                break;
            }
            if (dist < len)
                break;
            node = VP_GetNode(nextIdx);
            dist -= len;
        }
        lookXYZ[0] = dist * mem.F32(node + VN_dir) + mem.F32(node + VN.origin);
        lookXYZ[1] = mem.F32(node + VN_dir + 4) * dist + mem.F32(node + VN.origin + 4);
        lookXYZ[2] = mem.F32(node + VN_dir + 8) * dist + mem.F32(node + VN.origin + 8);
    }

    // ===== server 00619870: VP_GetSlide(vpp) =====
    float VP_GetSlide(uint vpp)
    {
        uint customPath = mem.U32(vpp + VPP.customPath);
        short currIdx, nextIdx;
        if (customPath == 0)
        {
            currIdx = mem.I16(vpp + VPP.nodeIdx);
            nextIdx = mem.I16(VP_GetNode(currIdx) + VN_nextIdx);
        }
        else
        {
            int idx = mem.I16(vpp + VPP.nodeIdx);
            currIdx = mem.I16(customPath + (uint)(idx * 2));
            nextIdx = mem.I16(customPath + (uint)((idx + 1) * 2));
        }
        bool currRot = (mem.I32(VP_GetNode(currIdx) + VN.flags) & VN_FLAG_ROTATE) != 0;
        if (nextIdx < 0)
            return currRot ? 1.0f : 0.0f;
        bool nextRot = (mem.I32(VP_GetNode(nextIdx) + VN.flags) & VN_FLAG_ROTATE) != 0;
        if (currRot && nextRot)
            return 1.0f;
        if (!currRot && nextRot)
            return mem.F32(vpp + VPP.frac);
        if (currRot && !nextRot)
            return 1.0f - mem.F32(vpp + VPP.frac);
        return 0.0f;
    }

    // ===== server 00619920: VP_GetAngles(vpp, angles) =====
    void VP_GetAngles(uint vpp, Span<float> angles)
    {
        uint customPath = mem.U32(vpp + VPP.customPath);
        short rawIdx = mem.I16(vpp + VPP.nodeIdx);
        short currIdx = customPath != 0 ? mem.I16(customPath + (uint)(rawIdx * 2)) : rawIdx;
        uint currNode = VP_GetNode(currIdx);
        int currFlags = mem.I32(currNode + VN.flags);
        short nextIdx;
        if ((currFlags & VN_FLAG_PATH_NODE) == 0)
            nextIdx = mem.I16(currNode + VN_nextIdx);
        else
        {
            short nextRaw = (short)(rawIdx + 1);
            nextIdx = customPath != 0 ? mem.I16(customPath + (uint)(nextRaw * 2)) : nextRaw;
        }
        bool currRot = (currFlags & VN_FLAG_ROTATE) != 0;
        if (nextIdx < 0)
        {
            if (!currRot)
                return;
            for (uint i = 0; i < 3; ++i)
                angles[(int)i] = mem.F32(currNode + VN.angles + i * 4);
            return;
        }
        uint nextNode = VP_GetNode(nextIdx);
        bool nextRot = (mem.I32(nextNode + VN.flags) & VN_FLAG_ROTATE) != 0;
        if (!currRot && !nextRot)
            return;
        Span<float> start = stackalloc float[3], end = stackalloc float[3];
        if (currRot)
        {
            for (uint i = 0; i < 3; ++i)
                start[(int)i] = mem.F32(currNode + VN.angles + i * 4);
        }
        else
            angles.CopyTo(start);
        if (nextRot)
        {
            for (uint i = 0; i < 3; ++i)
                end[(int)i] = mem.F32(nextNode + VN.angles + i * 4);
        }
        else
            angles.CopyTo(end);
        float frac = mem.F32(vpp + VPP.frac);
        for (int i = 0; i < 3; ++i)
        {
            float delta = VehAngleNormalize180(end[i] - start[i]);
            angles[i] = VehAngleNormalize180(delta * frac + start[i]);
        }
    }

    // ===== server 0061a380: VP_UpdatePathPos(vpp) =====
    int VP_UpdatePathPos(uint vpp)
    {
        short prevIdx = mem.I16(vpp + VPP.prevIdx);
        float savedFrac = mem.F32(vpp + VPP.frac);
        short currIdx = mem.I16(vpp + VPP.nodeIdx);
        uint origNode = VP_GetNode(currIdx);
        float frac = savedFrac;
        short finalPrev = prevIdx;
        short iterIdx = currIdx;
        int numNodes = VehNumNodes;
        Span<float> lookDir0 = stackalloc float[3], lookDir1 = stackalloc float[3];
        for (int iter = 0; iter < numNodes; )
        {
            iter++;
            origNode = VP_GetNode(iterIdx);
            short nextIdx = mem.I16(origNode + VN_nextIdx);
            frac = 0.0f;
            currIdx = iterIdx;
            finalPrev = prevIdx;
            float segLen = mem.F32(origNode + VN_length);
            if (nextIdx < 0 || segLen == 0.0f)
                break;
            uint nextNode = VP_GetNode(nextIdx);
            VP_GetNodeLookDir(origNode, lookDir0);
            VP_GetNodeLookDir(nextNode, lookDir1);
            float ox = mem.F32(vpp + VPP.origin), oy = mem.F32(vpp + VPP.origin + 4), oz = mem.F32(vpp + VPP.origin + 8);
            float d0x = ox - mem.F32(origNode + VN.origin);
            float d0y = oy - mem.F32(origNode + VN.origin + 4);
            float d0z = oz - mem.F32(origNode + VN.origin + 8);
            float d1x = mem.F32(nextNode + VN.origin) - ox;
            float d1y = mem.F32(nextNode + VN.origin + 4) - oy;
            float d1z = mem.F32(nextNode + VN.origin + 8) - oz;
            float dot0 = lookDir0[1] * d0y + lookDir0[0] * d0x + lookDir0[2] * d0z;
            float dot1 = lookDir1[1] * d1y + lookDir1[0] * d1x + lookDir1[2] * d1z;
            if (dot1 >= 0.0f)
            {
                if (dot0 >= 0.0f)
                {
                    frac = dot0 / (dot1 + dot0);
                    break;
                }
                float dirDot = mem.F32(origNode + VN_dir + 4) * d0y + mem.F32(origNode + VN_dir) * d0x + mem.F32(origNode + VN_dir + 8) * d0z;
                if (dirDot >= 0.0f)
                {
                    float distToNext = MathF.Sqrt(d1y * d1y + d1x * d1x + d1z * d1z);
                    float f = 1.0f - distToNext / segLen;
                    float clamped = f >= 1.0f ? 1.0f : f;
                    if (-f < 0.0f)
                    {
                        if (clamped > VehPathAdvanceThreshold)
                        {
                            currIdx = nextIdx;
                            savedFrac = clamped;
                            prevIdx = iterIdx;
                            mem.F32(vpp + VPP.distanceTraveled) = segLen + mem.F32(vpp + VPP.distanceTraveled);
                            frac = savedFrac;
                            finalPrev = iterIdx;
                            iterIdx = currIdx;
                            continue;
                        }
                        frac = clamped;
                        break;
                    }
                }
                frac = 0.0f;
                break;
            }
            currIdx = nextIdx;
            prevIdx = iterIdx;
            mem.F32(vpp + VPP.distanceTraveled) = segLen + mem.F32(vpp + VPP.distanceTraveled);
            frac = savedFrac;
            finalPrev = iterIdx;
            iterIdx = currIdx;
        }
        mem.I16(vpp + VPP.endOfPath) = mem.I16(origNode + VN_nextIdx) < 0 ? (short)1 : (short)0;
        uint customPath = mem.U32(vpp + VPP.customPath);
        mem.I16(vpp + VPP.prevIdx) = finalPrev;
        mem.I16(vpp + VPP.nodeIdx) = currIdx;
        mem.F32(vpp + VPP.frac) = frac;
        short curResolved = customPath != 0 ? mem.I16(customPath + (uint)(currIdx * 2)) : currIdx;
        short nextResolved = customPath != 0 ? mem.I16(customPath + (uint)((currIdx + 1) * 2)) : mem.I16(VP_GetNode(currIdx) + VN_nextIdx);
        uint curNode = VP_GetNode(curResolved);
        mem.F32(vpp + VPP.speed) = nextResolved < 0
            ? mem.F32(curNode + VN.speed)
            : (mem.F32(VP_GetNode(nextResolved) + VN.speed) - mem.F32(curNode + VN.speed)) * frac + mem.F32(curNode + VN.speed);
        mem.F32(vpp + VPP.lookAhead) = mem.I16(curNode + VN_nextIdx) < 0
            ? mem.F32(curNode + VN.lookAhead)
            : (mem.F32(VP_GetNode(nextResolved) + VN.lookAhead) - mem.F32(curNode + VN.lookAhead)) * frac + mem.F32(curNode + VN.lookAhead);
        mem.F32(vpp + VPP.slide) = VP_GetSlide(vpp);
        mem.F32(vpp + VPP.width) = nextResolved >= 0
            ? (mem.F32(VP_GetNode(nextResolved) + VN.radius) - mem.F32(curNode + VN.radius)) * frac + mem.F32(curNode + VN.radius)
            : mem.F32(curNode + VN.radius);
        return 1;
    }

    // ===== server 0061d380: G_VehUpdatePathPos(vpp) =====
    int G_VehUpdatePathPos(uint vpp)
    {
        if (mem.I16(vpp + VPP.endOfPath) != 0)
            return 0;
        short swIdx = VP_GetNodeIndex(mem.U16(vpp + VPP.switchNode + VN.name), default);
        if (swIdx >= 0)
            VP_CopyNode(vpp + VPP.switchNode, VP_GetNode(swIdx));
        Span<float> dir = stackalloc float[3];
        float dirLen;
        int pathType = mem.I32(vpp + VPP.path_type);
        if (pathType == PT_SPLINE)
        {
            if ((mem.I32(vpp + VPP.flags) & 4) == 0)
                VP_Advance(vpp, VehFrameTime, mem.I32(vpp + VPP.use_spline_speed) != 0, false);
            else
            {
                float ox = mem.F32(vpp + VPP.origin), oy = mem.F32(vpp + VPP.origin + 4), oz = mem.F32(vpp + VPP.origin + 8);
                float dx0 = mem.F32(vpp + VPP.origin_on_spline) - ox;
                float dy0 = mem.F32(vpp + VPP.origin_on_spline + 4) - oy;
                float dz0 = mem.F32(vpp + VPP.origin_on_spline + 8) - oz;
                float distSq0 = dy0 * dy0 + dx0 * dx0 + dz0 * dz0;
                VP_Advance(vpp, VehFrameTime, mem.I32(vpp + VPP.use_spline_speed) != 0, true);
                if (distSq0 > 100.0f)
                {
                    float dx1 = mem.F32(vpp + VPP.origin_on_spline) - ox;
                    float dy1 = mem.F32(vpp + VPP.origin_on_spline + 4) - oy;
                    float dz1 = mem.F32(vpp + VPP.origin_on_spline + 8) - oz;
                    float distSq1 = dy1 * dy1 + dx1 * dx1 + dz1 * dz1;
                    if (distSq1 > distSq0 + VehSplineReverseThresh2)
                        VP_Advance(vpp, -VehFrameTime, true, true);
                    else if (distSq1 < distSq0)
                        VP_Advance(vpp, VehFrameTime, true, true);
                }
            }
            float savedT = mem.F32(vpp + VPP.t);
            short savedNodeIdx = mem.I16(vpp + VPP.nodeIdx);
            float savedOx = mem.F32(vpp + VPP.origin), savedOy = mem.F32(vpp + VPP.origin + 4), savedOz = mem.F32(vpp + VPP.origin + 8);
            VP_Advance(vpp, VehSplineLookaheadTime, true, (mem.I32(vpp + VPP.flags) & 4) != 0);
            float lx = mem.F32(vpp + VPP.origin), ly = mem.F32(vpp + VPP.origin + 4), lz = mem.F32(vpp + VPP.origin + 8);
            mem.F32(vpp + VPP.lookPos) = lx;
            mem.F32(vpp + VPP.lookPos + 4) = ly;
            mem.F32(vpp + VPP.lookPos + 8) = lz;
            dir[0] = lx - savedOx;
            dir[1] = ly - savedOy;
            dir[2] = lz - savedOz;
            dirLen = MathF.Sqrt(dir[1] * dir[1] + dir[0] * dir[0] + dir[2] * dir[2]);
            float inv = 1.0f / (-dirLen >= 0.0f ? 1.0f : dirLen);
            dir[0] *= inv;
            dir[1] *= inv;
            dir[2] *= inv;
            mem.F32(vpp + VPP.t) = savedT;
            mem.I16(vpp + VPP.nodeIdx) = savedNodeIdx;
            mem.F32(vpp + VPP.origin) = savedOx;
            mem.F32(vpp + VPP.origin + 4) = savedOy;
            mem.F32(vpp + VPP.origin + 8) = savedOz;
            mem.F32(vpp + VPP.origin_on_spline) = savedOx;
            mem.F32(vpp + VPP.origin_on_spline + 4) = savedOy;
            mem.F32(vpp + VPP.origin_on_spline + 8) = savedOz;
            if ((mem.F32(vpp + VPP.speed) * 0.5f) / mem.F32(vpp + VPP.tot_len) + mem.F32(vpp + VPP.t) >= 1.0f)
                mem.I16(vpp + VPP.endOfPath) = 1;
        }
        else
        {
            if (mem.U32(vpp + VPP.customPath) != 0)
                throw Trap(0x00619af0, "VP_GetLookAheadXYZCustom: vehicle custom paths are not ported");
            Span<float> lookPos = stackalloc float[3];
            VP_GetLookAheadXYZ(vpp, lookPos);
            mem.F32(vpp + VPP.lookPos) = lookPos[0];
            mem.F32(vpp + VPP.lookPos + 4) = lookPos[1];
            mem.F32(vpp + VPP.lookPos + 8) = lookPos[2];
            dir[0] = lookPos[0] - mem.F32(vpp + VPP.origin);
            dir[1] = lookPos[1] - mem.F32(vpp + VPP.origin + 4);
            dir[2] = lookPos[2] - mem.F32(vpp + VPP.origin + 8);
            dirLen = MathF.Sqrt(dir[1] * dir[1] + dir[0] * dir[0] + dir[2] * dir[2]);
            float inv = 1.0f / (-dirLen >= 0.0f ? 1.0f : dirLen);
            dir[0] *= inv;
            dir[1] *= inv;
            dir[2] *= inv;
        }
        if (dirLen <= 0.0f)
            mem.I16(vpp + VPP.endOfPath) = 1;
        else
        {
            Span<float> angles = stackalloc float[3];
            GscVmMath.vectoangles(dir, angles);
            for (int i = 0; i < 3; ++i)
            {
                angles[i] = VehAngleNormalize180(angles[i]);
                mem.F32(vpp + VPP.angles + (uint)i * 4) = angles[i];
            }
            if (pathType != PT_SPLINE)
            {
                float step = mem.F32(vpp + VPP.speed) * VehFrameTime;
                for (int i = 0; i < 3; ++i)
                    mem.F32(vpp + VPP.origin + (uint)i * 4) = dir[i] * step + mem.F32(vpp + VPP.origin + (uint)i * 4);
                if (mem.U32(vpp + VPP.customPath) != 0)
                    throw Trap(0x00619e40, "VP_UpdatePathPosCustom: vehicle custom paths are not ported");
                VP_UpdatePathPos(vpp);
            }
            VP_GetAngles(vpp, angles);
            for (int i = 0; i < 3; ++i)
                mem.F32(vpp + VPP.angles + (uint)i * 4) = angles[i];
        }
        short swIdx2 = VP_GetNodeIndex(mem.U16(vpp + VPP.switchNode + VN.name), default);
        if (swIdx2 >= 0)
            VP_CopyNode(vpp + VPP.switchNode + VN.Size, VP_GetNode(swIdx2));
        return 1;
    }
}
