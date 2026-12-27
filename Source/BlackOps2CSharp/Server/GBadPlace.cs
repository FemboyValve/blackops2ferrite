using System.Numerics;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

// ============================================================================
// Bad places (actor_badplace.obj / pathnode.obj): g_badplaces (256 badplace_t of 0x2c), the pended queue the frame
// drains into it (gPendendBadPlaces, _pendedBadPlace of 0x2c, gPendedBadPlaceCount), the free-pending flags, the link
// counts a bad place raises (pathlink_s.ubBadPlaceCount[5], pathnode_dynamic_t.hasBadPlaceLink at node+0x70) and every
// consumer the zombies AI reaches: the A* link cost (x100, T6PathRoute), the lookahead cylinder test, the goal check of
// Actor_SetupFindPathToGoal and the path trim of Actor_BadPlacesChanged.
//
// Retail (verified in both t6zm.exe and t6mp.exe, read-only): neither image has a builtin row for badplace_cylinder /
// badplace_brush / badplace_arc / badplace_delete (the names exist only in the GSC compiler's const-string list,
// gConstStrList t6zm 00d63478..00d63488), and nothing but Path_UpdateBadPlaces itself writes gPendedBadPlaceCount
// (t6zm 02e04dc8: four references, all in 005a7a70; it only resets it to 0). The dedicated server (CoDMPServer, the
// E:/GitHub/BlackOps2 map) has no writer either. So in every retail build the queue stays empty, g_badplaces stays
// zero, no link count moves, and a script call to a badplace_* name resolves as any other unknown function does
// (GscObjResolve's script arm; no builtin is bound). The machinery below is the retail code over that state; the
// pended queue is fed only by the test seam (TestPendBadPlace), which stands where the stripped writer stood.
//
// Addresses: the managed game space keeps the t6mp addresses of shared owners (g_badplaces 02e2c8c8, free-pending
// 02e2c7c8, queue 02e29bc8, count 02e2f4c8; t6zm 02e021c8 / 02e020c8 / 02dff4c8 / 02e04dc8). Routines cite t6zm first.
// ============================================================================

internal sealed partial class T6ServerGame
{
    const uint BadPlacePendingAddress = 0x02e29bc8;      // gPendendBadPlaces[256] (t6zm 02dff4c8)
    const uint BadPlaceFreePendingAddress = 0x02e2c7c8;  // gFreePendingBadPlaces[256] (t6zm 02e020c8)
    const uint BadPlacesAddress = 0x02e2c8c8;            // g_badplaces[256] (t6zm 02e021c8)
    const uint BadPlacePendedCountAddress = 0x02e2f4c8;  // gPendedBadPlaceCount (t6zm 02e04dc8)
    const int BadPlaceCount = 0x100, BadPlaceSize = 0x2c;

    // badplace_t: endtime +0, pingTime +4, name (scr_string) +8, type +0xa (1 arc, 2 brush, 3 arc, 4 limited-depth arc),
    // teamflags +0xb, depth +0xc, parms +0x10 (badplace_arc_t: origin +0, radius +0xc, halfheight +0x10, angle0 +0x14,
    // angle1 +0x18; badplace_brush_t: volume (gentity_t*) +0). _pendedBadPlace: params +0 (0x1c), name +0x1c,
    // duration +0x20, teamflags +0x24, type +0x28.
    const uint BP_endtime = 0x0, BP_pingTime = 0x4, BP_name = 0x8, BP_type = 0xa, BP_teamflags = 0xb, BP_depth = 0xc,
        BP_parms = 0x10;

    bool badPlacesMapped_;

    void BadPlaces_Map()
    {
        if (badPlacesMapped_) return;
        mem.MapGlobal(BadPlacePendingAddress, (int)(BadPlacePendedCountAddress + 4 - BadPlacePendingAddress),
            "gPendendBadPlaces / gFreePendingBadPlaces / g_badplaces / gPendedBadPlaceCount");
        badPlacesMapped_ = true;
    }

    static uint BadPlace(int index) => BadPlacesAddress + (uint)(index * BadPlaceSize);

    // ===== t6mp 0054de00 (t6zm 006c55e0): Path_ClearBadPlaces, the tail of the G_InitGame g_path clear 004af550 =====
    void Path_ClearBadPlaces()
    {
        BadPlaces_Map();
        mem.Clear(BadPlacesAddress, BadPlaceCount * BadPlaceSize);
    }

    // ===== t6mp 00569420 (t6zm 00443c00): Path_ShutdownBadPlaces =====
    // Each slot's name is released (Scr_SetString(&name, 0), t6zm 005b68f0), then the table is cleared.
    void Path_ShutdownBadPlaces()
    {
        BadPlaces_Map();
        for (int i = 0; i < BadPlaceCount; ++i)
            sl.Scr_SetString(ref mem.U16(BadPlace(i) + BP_name), 0);
        mem.Clear(BadPlacesAddress, BadPlaceCount * BadPlaceSize);
    }

    /// <summary>TEST SEAM: appends a record to the pended queue (gPendendBadPlaces[gPendedBadPlaceCount++]), the state the
    /// retail writer that both shipped images stripped would leave. <paramref name="parms"/> is the 0x1c-byte
    /// badplace_parms_t.</summary>
    internal void TestPendBadPlace(uint name, int duration, int teamflags, int type, ReadOnlySpan<byte> parms)
    {
        BadPlaces_Map();
        int count = mem.I32(BadPlacePendedCountAddress);
        if ((uint)count >= BadPlaceCount) throw new InvalidOperationException("pended bad-place queue full");
        uint record = BadPlacePendingAddress + (uint)(count * BadPlaceSize);
        parms[..0x1c].CopyTo(mem.Bytes(record, 0x1c));
        mem.U32(record + 0x1c) = name;
        mem.I32(record + 0x20) = duration;
        mem.I32(record + 0x24) = teamflags;
        mem.I32(record + 0x28) = type;
        mem.I32(BadPlacePendedCountAddress) = count + 1;
    }

    // ===== t6zm 005a7a70 (t6mp 0053e700): Path_UpdateBadPlaces, the tail of G_RunFrame (t6zm 006b7675 / t6mp 006966e5) =====
    // Frees the slots flagged last frame (their counts -1, type 0, name released), drains the pended queue into new
    // slots (counts +1, depth 10, pingTime now) and tells the actors, flags the slots past their endtime for the next
    // frame, and re-checks the fleeing actors when any slot was freed.
    void Path_UpdateBadPlaces()
    {
        BadPlaces_Map();
        bool freed = false;
        for (int i = 0; i < BadPlaceCount; ++i)
        {
            uint slot = BadPlace(i);
            byte type = mem.U8(slot + BP_type);
            if (mem.U8(BadPlaceFreePendingAddress + (uint)i) == 0 || type == 0) continue;
            int teamflags = mem.U8(slot + BP_teamflags);
            switch (type)
            {
                case 1:
                case 3:
                    Path_UpdateArcBadPlaceCount(slot + BP_parms, teamflags, -1);                  // 005a7aab 0059b060
                    break;
                case 2:
                    Path_UpdateBrushBadPlaceCount(mem.U32(slot + BP_parms), teamflags, -1);      // 005a7abf 00575aa0
                    break;
                case 4:
                    Path_UpdateLimitedDepthArcBadPlaceCount(slot + BP_parms, teamflags, -1,
                        mem.I32(slot + BP_depth));                                              // 005a7ad7 006bf6b0
                    break;
            }
            mem.U8(slot + BP_type) = 0;
            sl.Scr_SetString(ref mem.U16(slot + BP_name), 0);                                   // 005a7ae9 005b68f0
            freed = true;
        }
        mem.Clear(BadPlaceFreePendingAddress, BadPlaceCount);                                  // 005a7b12
        for (int i = 0; i < mem.I32(BadPlacePendedCountAddress); ++i)                           // re-read each pass (005a7bd5)
        {
            uint record = BadPlacePendingAddress + (uint)(i * BadPlaceSize);
            int teamflags = mem.I32(record + 0x24), type = mem.I32(record + 0x28);
            uint slot = Path_AllocBadPlace(mem.U32(record + 0x1c), mem.I32(record + 0x20));    // 005a7b40 008fc650
            if (slot == 0) continue;
            mem.U8(slot + BP_teamflags) = (byte)teamflags;
            mem.U8(slot + BP_type) = (byte)type;
            mem.Bytes(record, 0x1c).CopyTo(mem.Bytes(slot + BP_parms, 0x1c));
            mem.I32(slot + BP_pingTime) = level_time;
            mem.I32(slot + BP_depth) = 10;
            switch (type & 0xff)
            {
                case 1:
                case 3:
                    Path_UpdateArcBadPlaceCount(slot + BP_parms, teamflags & 0xff, 1);           // 005a7ba7
                    break;
                case 2:
                    Path_UpdateBrushBadPlaceCount(mem.U32(slot + BP_parms), teamflags & 0xff, 1); // 005a7bba
                    break;
                case 4:
                    Path_UpdateLimitedDepthArcBadPlaceCount(slot + BP_parms, teamflags & 0xff, 1, 10); // 005a7bcd
                    break;
            }
        }
        if (mem.I32(BadPlacePendedCountAddress) != 0)
        {
            Actor_BadPlacesChanged();                                                           // 005a7bee 004d67b0
            mem.I32(BadPlacePendedCountAddress) = 0;
        }
        int now = level_time;
        for (int i = 0; i < BadPlaceCount; ++i)                                                 // 005a7c10..005a7c2e
        {
            uint slot = BadPlace(i);
            if (mem.U8(slot + BP_type) != 0 && mem.I32(slot + BP_endtime) < now)
                mem.U8(BadPlaceFreePendingAddress + (uint)i) = 1;
        }
        if (freed) Actor_BadPlace_UpdateFleeingActors();                                        // 005a7c3a 008fc790
    }

    // ===== t6zm 008fc650 (t6mp 008fde30): Path_AllocBadPlace(name, duration @EDX) =====
    // A named bad place flags its namesake for freeing. endtime = now + duration; a duration <= 0 means forever for a
    // named one and is a script error for an anonymous one. The first empty slot is taken; with none, the type-3 slot
    // ending soonest (slot 0 when there is none) is flagged for freeing and reused.
    uint Path_AllocBadPlace(uint name, int duration)
    {
        if (name != 0)
        {
            for (int i = 0; i < BadPlaceCount; ++i)
            {
                if (mem.U16(BadPlace(i) + BP_name) != name) continue;
                mem.U8(BadPlaceFreePendingAddress + (uint)i) = 1;                               // 008fc67b
                break;
            }
        }
        int now = level_time;
        int endtime = duration + now;
        if (duration <= 0)
        {
            if (name == 0)
            {
                GscVm.Scr_Error(inst, "anonymous bad places must have a duration", false);      // 008fc69e 006a09c0
                return 0;
            }
            endtime = 0x7fffffff;
        }
        int index = -1;
        for (int i = 0; i < BadPlaceCount; ++i)
            if (mem.U8(BadPlace(i) + BP_type) == 0) { index = i; break; }
        if (index < 0)
        {
            int best = 0x7fffffff;
            index = 0;
            for (int i = 0; i < BadPlaceCount; ++i)                                             // 008fc6e6..008fc748
            {
                uint slot = BadPlace(i);
                int left = mem.I32(slot + BP_endtime) - now;
                if (left < best && mem.U8(slot + BP_type) == 3) { index = i; best = left; }
            }
            mem.U8(BadPlaceFreePendingAddress + (uint)index) = 1;                               // 008fc74f
        }
        uint taken = BadPlace(index);
        sl.Scr_SetString(ref mem.U16(taken + BP_name), name);                                   // 008fc767 005b68f0
        mem.I32(taken + BP_endtime) = endtime;
        return taken;
    }

    // ===== t6zm 0090cf70 (t6mp 0090ed70): Path_UpdateBadPlaceCountForLink(link @ESI, teamflags, delta @EDI) =====
    // Each team bit set moves ubBadPlaceCount[team] by delta, clamped to 0..255.
    static void Path_UpdateBadPlaceCountForLink(XMemory zone, uint link, int teamflags, int delta)
    {
        for (int team = 0; team < 5; ++team)
        {
            if ((teamflags & (1 << team)) == 0) continue;
            int value = zone.U8(link + (uint)L.pathlink_s.ubBadPlaceCount + (uint)team) + delta;
            value = value >= 0xff ? 0xff : value > 0 ? value : 0;
            zone.Span(link + (uint)L.pathlink_s.ubBadPlaceCount + (uint)team, 1)[0] = (byte)value;
        }
    }

    // ===== t6zm 0044ab70 (t6mp 00408d30): PointToLineSegmentDistSq2D(point, start, end) =====
    // Returned on the x87 stack (53-bit precision control): beyond either end the squared distance to it with the
    // differences taken by FSUB from the floats; between them the SSE perpendicular vector squared by FMUL.
    static double PointToLineSegmentDistSq2D(float px, float py, float ax, float ay, float bx, float by)
    {
        float ex = bx - ax, ey = by - ay, rx = px - ax, ry = py - ay;
        float dot = ry * ey + rx * ex;
        if (0f > dot)
        {
            double x = (double)px - ax, y = (double)py - ay;
            return x * x + y * y;
        }
        float lengthSq = ey * ey + ex * ex;
        if (dot > lengthSq)
        {
            double x = (double)px - bx, y = (double)py - by;
            return x * x + y * y;
        }
        float t = -(dot / lengthSq);
        float qy = ey * t + ry, qx = t * ex + rx;
        return (double)qy * qy + (double)qx * qx;
    }

    // ===== t6zm 0062b190 (t6mp 00698580): IsPosInsideArc(pos, posRadius, origin, radius, angle0, angle1, halfheight) =====
    // The horizontal test squares (dist - posRadius) against radius^2 (so a point deep past the centre by more than
    // radius is outside too), then the height band, then the yaw of pos about origin (atan2 * 180 * 1/pi, +360 when
    // negative, AngleNormalize360 t6zm 00580250) strictly between angle0 and angle1 (wrapping when angle1 <= angle0).
    static bool IsPosInsideArc(Vector3 pos, float posRadius, Vector3 origin, float radius, float angle0, float angle1,
        float halfheight)
    {
        float dx = pos.X - origin.X, dy = pos.Y - origin.Y;
        float dist = MathF.Sqrt(dy * dy + dx * dx);
        float inverse = 1f / (-dist >= 0f ? 1f : dist);
        float edge = dist - posRadius;
        float dirX = inverse * dx, dirY = dy * inverse;
        if (edge * edge > radius * radius) return false;
        if (origin.Z - halfheight > pos.Z) return false;
        if (pos.Z > origin.Z + halfheight) return false;
        float yaw = 0f;
        if (!(dirY == 0f && dirX == 0f))
        {
            float a = (float)T6Sse2Atan2.Atan2((double)dirY, (double)dirX);                    // 0062b264 00a6e5d8
            a *= 180f;
            a *= BitConverter.Int32BitsToSingle(0x3ea2f983);
            yaw = (a >= 0f ? 0f : 360f) + a;
        }
        float normalized = T6GrenadeMath.AngleNormalize360(yaw);                                // 0062b297 00580250
        if (angle1 > angle0) return angle1 > normalized && normalized > angle0;
        return angle1 > normalized || normalized > angle0;
    }

    bool BadPlace_ContainsArc(uint slot, Vector3 pos) => IsPosInsideArc(pos, 15f, ReadVector(slot + BP_parms),
        mem.F32(slot + BP_parms + 0xc), mem.F32(slot + BP_parms + 0x14), mem.F32(slot + BP_parms + 0x18),
        mem.F32(slot + BP_parms + 0x10));

    // ===== t6zm 004c4810: Actor_BadPlace_IsPointInAnyBadPlace(point) =====
    // Types 1 / 3 / 4: IsPosInsideArc with a 15-unit point radius (c81c18); type 2: SV_EntityContact(point, point, volume).
    bool Actor_BadPlace_IsPointInAnyBadPlace(uint point)
    {
        if (!badPlacesMapped_) return false;                                                    // the table is zero until mapped
        Vector3 position = ReadVector(point);
        for (int i = 0; i < BadPlaceCount; ++i)
        {
            uint slot = BadPlace(i);
            switch (mem.U8(slot + BP_type))
            {
                case 1:
                case 3:
                case 4:
                    if (BadPlace_ContainsArc(slot, position)) return true;                      // 004c4877 0062b190
                    break;
                case 2:
                    float[] p = [position.X, position.Y, position.Z];
                    if (SV_EntityContact(p, p, mem.U32(slot + BP_parms))) return true;          // 004c4887 005f31f0
                    break;
            }
        }
        return false;
    }

    // ===== t6zm 004b39d0 (t6mp 007050f0): Path_CheckLineSegmentIntersectsAnyBadPlaceCylinder(start, end, teamflags) =====
    // Only full cylinders (type 1, angle0 0, angle1 360) of the team bits; a vertical segment never hits. The segment
    // must reach the height band, and the 2D distance from the axis to it (x87) be under radius + 30 (rounded to float).
    bool Path_CheckLineSegmentIntersectsAnyBadPlaceCylinder(Vector3 start, Vector3 end, int teamflags)
    {
        if (start.X == end.X && start.Y == end.Y) return false;
        if (!badPlacesMapped_) return false;
        for (int i = 0; i < BadPlaceCount; ++i)
        {
            uint slot = BadPlace(i), arc = slot + BP_parms;
            if (mem.U8(slot + BP_type) != 1 || (mem.U8(slot + BP_teamflags) & (byte)teamflags) == 0) continue;
            if (!(mem.F32(arc + 0x14) == 0f) || !(mem.F32(arc + 0x18) == 360f)) continue;
            float z = mem.F32(arc + 8), halfheight = mem.F32(arc + 0x10);
            float top = halfheight + z, bottom = z - halfheight;
            if (start.Z > top && end.Z > top) continue;
            if (bottom > start.Z && bottom > end.Z) continue;
            float reach = (float)((double)mem.F32(arc + 0xc) + 30.0);                           // fadd bdaf44, fstp m32
            double distSq = PointToLineSegmentDistSq2D(mem.F32(arc), mem.F32(arc + 4), start.X, start.Y, end.X, end.Y);
            if ((double)reach * reach > distSq) return true;
        }
        return false;
    }

    // ===== t6zm 0059b060 (t6mp 00683d90): Path_UpdateArcBadPlaceCount(arc, teamflags, delta) =====
    // Every link of every node in use (g_path.actualNodeCount) near the arc that crosses it moves its counts; a node with
    // an affected link recomputes hasBadPlaceLink (+0x70) from all five counts of all its links.
    void Path_UpdateArcBadPlaceCount(uint arc, int teamflags, int delta)
    {
        XMemory zone = Database.Memory;
        float ox = mem.F32(arc), oy = mem.F32(arc + 4), oz = mem.F32(arc + 8);
        float radius = mem.F32(arc + 0xc), halfheight = mem.F32(arc + 0x10);
        float angle0 = mem.F32(arc + 0x14), angle1 = mem.F32(arc + 0x18);
        Actor_YawVectors(angle0, out _, out Vector3 right0);                                    // 0059b082 006a9af0
        Actor_YawVectors(angle1, out _, out Vector3 right1);                                    // 0059b09b
        float n0x = -right0.X, n0y = -right0.Y;
        float d1 = ox * right1.X + oy * right1.Y;
        float d0 = oy * n0y + ox * n0x;
        float span = angle1 - angle0;
        if (0f > span) span += 360f;
        bool narrow = 180f > span;
        Actor_YawVectors(span * 0.5f + angle0, out Vector3 middle, out _);                      // 0059b15b
        // sinf (t6zm 00a6dec4, the CRT's SSE2 float sine: evaluated in double, rounded once)
        float k = (float)Math.Sin((double)(span * BitConverter.Int32BitsToSingle(0x3c0efa35)));
        k /= span;
        k *= BitConverter.Int32BitsToSingle(0x4298c9eb);
        k *= radius;
        float cx = middle.X * k + ox, cy = middle.Y * k + oy;
        float radiusSq = radius * radius, heightSq = halfheight * halfheight;
        float outer = radius + 256f, tall = halfheight + 128f;
        float outerSq = outer * outer, tallSq = tall * tall;
        uint nodes = PathNodes;
        for (int n = 0; n < pathActualNodeCount_; ++n)
        {
            uint node = PathNodeAt(nodes, n);
            float nx = zone.F32(node + 0x18), ny = zone.F32(node + 0x1c), nz = zone.F32(node + 0x20);
            float dz = nz - oz, dx = nx - ox, dy = ny - oy;
            float distSq = dy * dy + dx * dx;
            if (distSq >= outerSq) continue;
            if (dz * dz >= tallSq) continue;
            float centroidSq = (cy - ny) * (cy - ny) + (cx - nx) * (cx - nx);
            bool affected = false;
            int linkCount = zone.U16(node + (uint)L.pathnode_constant_t.totalLinkCount);
            uint links = zone.U32(node + (uint)L.pathnode_constant_t.Links);
            for (int j = 0; j < linkCount; ++j)
            {
                uint link = links + (uint)(j * L.pathlink_s.Size);
                uint other = PathNodeAt(nodes, zone.U16(link + (uint)L.pathlink_s.nodeNum));
                float px = zone.F32(other + 0x18), py = zone.F32(other + 0x1c), pz = zone.F32(other + 0x20);
                float otherDz = pz - oz;
                float otherDistSq = (py - oy) * (py - oy) + (px - ox) * (px - ox);
                double segment = PointToLineSegmentDistSq2D(cx, cy, nx, ny, px, py);             // 0059b360 0044ab70
                if (segment + (double)BitConverter.Int32BitsToSingle(0x3c23d70a) > centroidSq) continue;
                if (dz >= halfheight) { if (otherDz >= halfheight) continue; }
                else if (-halfheight >= dz && -halfheight >= otherDz) continue;
                if (distSq > radiusSq && otherDistSq > radiusSq)
                {
                    // Both ends outside the radius: does the segment cross the circle inside the height band?
                    float ex = px - nx, ey = py - ny, ez = pz - nz;
                    float b = -(ey * dy + ex * dx);
                    if (0f >= b) continue;
                    float a = ey * ey + ex * ex;
                    float disc = b * b - (distSq - radiusSq) * a;
                    if (0f >= disc) continue;
                    float root = MathF.Sqrt(disc), inverse = 1f / a;
                    float t1 = (b - root) * inverse;
                    if (t1 >= 1f) continue;
                    float z1 = ez * t1 + dz;
                    if (z1 * z1 > heightSq)
                    {
                        float t2 = (root + b) * inverse;
                        if (t2 >= 1f) continue;
                        float z2 = ez * t2 + dz;
                        if (z2 * z2 > heightSq && z2 * z1 >= 0f) continue;
                    }
                }
                if (!(angle0 == 0f && angle1 == 360f))
                {
                    float s0n = (n0y * ny + n0x * nx) - d0, s0o = (py * n0y + px * n0x) - d0;
                    float s1n = (right1.Y * ny + right1.X * nx) - d1, s1o = (right1.Y * py + right1.X * px) - d1;
                    bool count = false;
                    if (!narrow)
                        count = !(0f > s0n) || !(0f > s0o);
                    else if (0f > s0n && 0f > s0o)
                        continue;
                    if (!count && 0f > s1n && 0f > s1o) continue;
                }
                affected = true;
                Path_UpdateBadPlaceCountForLink(zone, link, teamflags, delta);                  // 0059b5ab 0090cf70
            }
            if (!affected) continue;
            bool any = false;
            for (int j = 0; j < linkCount && !any; ++j)
                for (uint team = 0; team < 5; ++team)
                    if (zone.U8(links + (uint)(j * L.pathlink_s.Size) + (uint)L.pathlink_s.ubBadPlaceCount + team) != 0)
                    {
                        any = true;
                        break;
                    }
            zone.Span(node + 0x70, 1)[0] = any ? (byte)1 : (byte)0;                             // hasBadPlaceLink
        }
    }

    // ===== t6zm 00575aa0 (t6mp 0049e760): Path_UpdateBrushBadPlaceCount(brushEnt, teamflags, delta) =====
    void Path_UpdateBrushBadPlaceCount(uint brushEnt, int teamflags, int delta) =>
        throw Trap(0x00575aa0, "Path_UpdateBrushBadPlaceCount (Path_NodesInCylinder + SV_EntityContact) is not ported: " +
            "no retail writer queues a brush bad place");

    // ===== t6zm 006bf6b0 (t6mp 00708040): Path_UpdateLimitedDepthArcBadPlaceCount(arc, teamflags, delta, depth) =====
    void Path_UpdateLimitedDepthArcBadPlaceCount(uint arc, int teamflags, int delta, int depth) =>
        throw Trap(0x006bf6b0, "Path_UpdateLimitedDepthArcBadPlaceCount (Path_CheckForInwardLinks flood) is not ported: " +
            "no retail writer queues a limited-depth bad place");

    // ===== t6zm 006381d0: Path_IsBadPlaceLink(nodeFrom, nodeTo, team) =====
    // A typed node's link to nodeTo, if any, answers its ubBadPlaceCount[team] != 0.
    bool Path_IsBadPlaceLink(int nodeFrom, int nodeTo, int team)
    {
        XMemory zone = Database.Memory;
        uint node = PathNodeAt(PathNodes, nodeFrom);
        if (zone.I32(node) == 0) return false;
        int count = zone.U16(node + (uint)L.pathnode_constant_t.totalLinkCount);
        uint links = zone.U32(node + (uint)L.pathnode_constant_t.Links);
        for (int i = 0; i < count; ++i)
        {
            uint link = links + (uint)(i * L.pathlink_s.Size);
            if (zone.U16(link + (uint)L.pathlink_s.nodeNum) != nodeTo) continue;
            return zone.U8(link + (uint)L.pathlink_s.ubBadPlaceCount + (uint)team) != 0;
        }
        return false;
    }

    // ===== t6zm 004b85e0 (t6mp 0056bfb0): Path_TrimToBadPlaceLink(path @ECX, team @EDX) =====
    // From the goal end down, the first point pair whose link is bad for the team (team clamped to 3) trims the path
    // to it (Path_TrimLastNodes 008ff330, keeping the goal position).
    void Path_TrimToBadPlaceLink(uint path, int team)
    {
        if (team > 3) team = 3;
        for (int i = mem.I16(path + 0x380) - 2; i >= 0; --i)
        {
            int to = mem.I32(path + (uint)(i * 0x1c) + 0x18), from = mem.I32(path + (uint)((i + 1) * 0x1c) + 0x18);
            if (to < 0 || from < 0) continue;
            if (!Path_IsBadPlaceLink(from, to, team)) continue;                                 // 004b8620 006381d0
            Path_TrimLastNodes(path, i + 1, true);                                              // 004b863a 008ff330
            return;
        }
    }

    // ===== t6zm 004d67b0: Actor_BadPlacesChanged =====
    // Every actor with a path, not of species 1 and not in state 6, trims its path to the first bad link for its team.
    void Actor_BadPlacesChanged()
    {
        foreach (uint actor in Actor_EventActors(-1).ToArray())                                 // 005f49e0 / 004e37f0
        {
            uint path = actor + 0x540;
            if (!(mem.I16(path + 0x380) > 0)) continue;                                         // 0061a7e0
            if (mem.I32(actor + 0xc) == 1) continue;                                            // 004f9830
            if (mem.I32(actor + 0x10 + mem.U32(actor + 0x40) * 4) == 6) continue;
            Path_TrimToBadPlaceLink(path, mem.I32(mem.U32(actor + 8) + 4));                     // 004d67f5 004b85e0
        }
    }

    // ===== t6zm 008fc790 (t6mp 008fdf70): Actor_BadPlace_UpdateFleeingActors =====
    // A fleeing actor (state 4) keeps aiBadPlace (+0x9b4) only while a roll under badPlaceAwareness * 32767 passes and
    // its origin (arcs, 15-unit radius) or its bounds (brush, SV_EntityContact of r.mins / r.maxs) are in a bad place.
    void Actor_BadPlace_UpdateFleeingActors()
    {
        foreach (uint actor in Actor_EventActors(-1).ToArray())
        {
            if (mem.I32(actor + 0x10 + mem.U32(actor + 0x40) * 4) != 4) continue;
            float roll = GameRand();                                                            // 008fc7be 0053ad80
            if (roll > mem.F32(actor + 0x53c) * 32767f)
            {
                mem.I32(actor + 0x9b4) = 0;
                continue;
            }
            uint ent = mem.U32(actor + 4);
            bool inside = false;
            for (int i = 0; i < BadPlaceCount && !inside; ++i)
            {
                uint slot = BadPlace(i);
                switch (mem.U8(slot + BP_type))
                {
                    case 1:
                    case 3:
                    case 4:
                        inside = BadPlace_ContainsArc(slot, ReadVector(ent + GE.r_currentOrigin)); // 008fc839 006d3160
                        break;
                    case 2:
                        inside = SV_EntityContact([mem.F32(ent + GE.r_mins), mem.F32(ent + GE.r_mins + 4), mem.F32(ent + GE.r_mins + 8)],
                            [mem.F32(ent + GE.r_maxs), mem.F32(ent + GE.r_maxs + 4), mem.F32(ent + GE.r_maxs + 8)],
                            mem.U32(slot + BP_parms));                                          // 008fc856 005f31f0
                        break;
                }
            }
            if (!inside) mem.I32(actor + 0x9b4) = 0;
        }
    }
}
