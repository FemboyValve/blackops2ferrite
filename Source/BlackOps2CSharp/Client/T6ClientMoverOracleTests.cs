using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Text.Json;

namespace T6.Game;

// Z-10c: the client's carrying movers and the CS_SLOWMOTION lerps against retail. The rows (Tests/ViewOracle/Data/
// client_mover.json) are t6zm routines run alone in unicorn by Tests/ViewOracle/client_mover_oracle.py:
//   * CG_UpdateMoverRecord 004eddf0 over snapshot pairs (the 900-byte mover_info_t after each), against
//     T6ClientMoverRecords.UpdateMoverRecord (T6ServerGame.MoverInfo's init / add_record);
//   * BG_AdjustPositionForMover 00655d90, handler 0, with and without angles, and AdjustMovers 0042a670, handler 0 (the
//     pose it leaves on the centity), with and without a record;
//   * Com_SetSlowMotion 00670fb0, Com_Frame's Com_UpdateSlowMotion 0088b304..0088b395, the view time-scale lerp 004d3bf0 and
//     CG_ParseTimeScale 004b9750 over g_slowmoCommon / com_codeTimeScale / com_frameTime, and a setslowmotion timeline;
//   * F-Z10C: 00655d90 / 0042a670 over a centity that left the snapshot (prevState and record kept, see Departed).
// Every value is compared bit for bit.
internal static class T6ClientMoverOracleTests
{
    static float F(JsonElement e) => BitConverter.UInt32BitsToSingle(e.GetUInt32());
    static Vector3 V(JsonElement e) => new(F(e[0]), F(e[1]), F(e[2]));
    static uint B(float v) => BitConverter.SingleToUInt32Bits(v);
    static bool Same(ReadOnlySpan<float> v, JsonElement e) => B(v[0]) == e[0].GetUInt32() && B(v[1]) == e[1].GetUInt32() && B(v[2]) == e[2].GetUInt32();
    static bool Same(Vector3 v, JsonElement e) => Same([v.X, v.Y, v.Z], e);

    static JsonDocument Oracle()
    {
        for (string? directory = Directory.GetCurrentDirectory(); directory != null; directory = Path.GetDirectoryName(directory))
            foreach (string relative in new[] { "Tests/ViewOracle/Data/client_mover.json",
                "projects/BlackOps2CSharp/Tests/ViewOracle/Data/client_mover.json" })
            {
                string candidate = Path.Combine(directory, relative);
                if (File.Exists(candidate)) return JsonDocument.Parse(File.ReadAllText(candidate));
            }
        throw new FileNotFoundException("Missing the client_mover oracle (Tests/ViewOracle/client_mover_oracle.py).");
    }

    static T6MissilePresentation.Trajectory Trajectory(JsonElement e) => new((byte)e.GetProperty("type").GetInt32(),
        unchecked((int)e.GetProperty("time").GetUInt32()), e.GetProperty("duration").GetInt32(), V(e.GetProperty("base")), V(e.GetProperty("delta")));

    // mover_info_t: 32 records of origin, angles, time (0x1c each), m_last_record at +0x380.
    static bool SameRecord(T6ServerGame.MoverInfo info, JsonElement words)
    {
        for (int r = 0; r < T6ServerGame.MoverInfo.RecordCount; ++r)
        {
            for (int k = 0; k < 3; ++k)
            {
                if (B(info.Origins[r * 3 + k]) != words[r * 7 + k].GetUInt32()) return false;
                if (B(info.Angles[r * 3 + k]) != words[r * 7 + 3 + k].GetUInt32()) return false;
            }
            if (unchecked((uint)info.Times[r]) != words[r * 7 + 6].GetUInt32()) return false;
        }
        return unchecked((uint)info.LastRecord) == words[0x380 / 4].GetUInt32();
    }

    static float NoGravity(string dvar) => throw new InvalidOperationException($"the oracle rows hold no gravity trajectory ({dvar})");

    [HudSuite("client-mover-oracle")]
    static void ClientMovers(T6HudRig rig)
    {
        using var oracle = Oracle();
        var root = oracle.RootElement;

        int steps = 0, adjusts = 0, movers = 0;
        foreach (var sequence in root.GetProperty("sequences").EnumerateArray())
        {
            T6ServerGame.MoverInfo? info = null;
            foreach (var step in sequence.GetProperty("steps").EnumerateArray())
            {
                info = T6ClientMoverRecords.UpdateMoverRecord(info, step.GetProperty("linked").GetBoolean(),
                    V(step.GetProperty("poseOrigin")), V(step.GetProperty("poseAngles")),
                    Trajectory(step.GetProperty("prevPos")), Trajectory(step.GetProperty("prevApos")),
                    Trajectory(step.GetProperty("nextPos")), Trajectory(step.GetProperty("nextApos")),
                    unchecked((int)step.GetProperty("snapTime").GetUInt32()), unchecked((int)step.GetProperty("nextTime").GetUInt32()), NoGravity);
                rig.Check(SameRecord(info, step.GetProperty("record")), $"004eddf0 step {steps}: the client record CG_UpdateMoverRecord leaves");
                Vector3 prevPos = V(step.GetProperty("prevPos").GetProperty("base")), prevApos = V(step.GetProperty("prevApos").GetProperty("base"));
                foreach (var adjust in step.GetProperty("adjust").EnumerateArray())
                {
                    Span<float> origin = [F(adjust.GetProperty("origin")[0]), F(adjust.GetProperty("origin")[1]), F(adjust.GetProperty("origin")[2])];
                    Span<float> angles = [F(adjust.GetProperty("anglesIn")[0]), F(adjust.GetProperty("anglesIn")[1]), F(adjust.GetProperty("anglesIn")[2])];
                    bool withAngles = adjust.GetProperty("angles").GetBoolean();
                    T6ClientMoverRecords.AdjustPositionForMover(info, prevPos, prevApos, unchecked((int)adjust.GetProperty("fromTime").GetUInt32()),
                        unchecked((int)adjust.GetProperty("toTime").GetUInt32()), origin, withAngles ? angles : Span<float>.Empty);
                    rig.Check(Same(origin, adjust.GetProperty("originOut")) && Same(angles, adjust.GetProperty("anglesOut")),
                        $"00655d90 handler 0, step {steps} ({(withAngles ? "full matrices" : "origin only")}): the carried origin and angles");
                    adjusts++;
                }
                foreach (var mover in step.GetProperty("movers").EnumerateArray())
                {
                    var pose = T6ClientMoverRecords.AdjustedMoverPose(info, prevPos, unchecked((int)mover.GetProperty("time").GetUInt32()));
                    rig.Check(Same(pose.Origin, mover.GetProperty("origin")) && Same(pose.Angles, mover.GetProperty("angles")),
                        $"0042a670 handler 0, step {steps}: the pose AdjustMovers leaves on the mover");
                    movers++;
                }
                steps++;
            }
        }
        rig.Check(steps >= 300 && adjusts >= 1200 && movers >= 900, $"the mover rows ({steps} steps, {adjusts} adjustments, {movers} mover poses)");

        int bare = 0;
        foreach (var row in root.GetProperty("noRecord").EnumerateArray())
        {
            Vector3 prevPos = V(row.GetProperty("prevPos").GetProperty("base")), prevApos = V(row.GetProperty("prevApos").GetProperty("base"));
            Span<float> origin = [F(row.GetProperty("origin")[0]), F(row.GetProperty("origin")[1]), F(row.GetProperty("origin")[2])];
            Span<float> angles = [F(row.GetProperty("anglesIn")[0]), F(row.GetProperty("anglesIn")[1]), F(row.GetProperty("anglesIn")[2])];
            bool withAngles = row.GetProperty("angles").GetBoolean();
            T6ClientMoverRecords.AdjustPositionForMover(null, prevPos, prevApos, 5, 900, origin, withAngles ? angles : Span<float>.Empty);
            rig.Check(Same(origin, row.GetProperty("originOut")) && Same(angles, row.GetProperty("anglesOut")),
                $"00655d90 handler 0 without a record, row {bare}: prevState's pose at both times");
            var pose = T6ClientMoverRecords.AdjustedMoverPose(null, prevPos, 777);
            rig.Check(Same(pose.Origin, row.GetProperty("moverOrigin")) && Same(pose.Angles, row.GetProperty("moverAngles")),
                $"0042a670 handler 0 without a record, row {bare}: prevState.pos.trBase for the origin and the angles");
            bare++;
        }

        Departed(rig, root);

        var slow = root.GetProperty("slowMotion");
        int rows = 0;
        foreach (var row in slow.GetProperty("set").EnumerateArray())
        {
            var s = Load(row.GetProperty("before"));
            s.SetSlowMotion(F(row.GetProperty("start")), F(row.GetProperty("end")), row.GetProperty("deltaMsec").GetInt32());
            rig.Check(SameState(s, row.GetProperty("after"), out string why), $"00670fb0 row {rows}: Com_SetSlowMotion ({why})");
            rows++;
        }
        rows = 0;
        foreach (var row in slow.GetProperty("update").EnumerateArray())
        {
            var s = Load(row.GetProperty("before"));
            s.UpdateSlowMotion(row.GetProperty("msec").GetInt32());
            rig.Check(SameState(s, row.GetProperty("after"), out string why), $"0088b304 row {rows}: Com_UpdateSlowMotion ({why})");
            rows++;
        }
        rows = 0;
        foreach (var row in slow.GetProperty("view").EnumerateArray())
        {
            var s = Load(row.GetProperty("before"));
            float result = s.ViewFrameSeconds(F(row.GetProperty("seconds")));
            rig.Check(B(result) == row.GetProperty("result").GetUInt32() && SameState(s, row.GetProperty("after"), out string why),
                $"004d3bf0 row {rows}: the view time-scale lerp ({result})");
            rows++;
        }
        rows = 0;
        foreach (var row in slow.GetProperty("parse").EnumerateArray())
        {
            var s = Load(row.GetProperty("before"));
            string text = string.Create(CultureInfo.InvariantCulture,
                $"{row.GetProperty("startTime").GetInt32()} {row.GetProperty("ms").GetInt32()} {F(row.GetProperty("start")):R} {F(row.GetProperty("end")):R}");
            s.CG_ParseTimeScale(text, row.GetProperty("cgTime").GetInt32());
            bool same = SameState(s, row.GetProperty("after"), out string why);
            rig.Check(s.CgSlowMotionModified == (row.GetProperty("modified").GetInt32() != 0) && same,
                $"004b9750 row {rows}: CG_ParseTimeScale '{text}' ({why})");
            rows++;
        }
        var timeline = slow.GetProperty("timeline");
        var line = Load(timeline.GetProperty("start"));
        line.CG_ParseTimeScale(timeline.GetProperty("configstring").GetString()!, timeline.GetProperty("cgTime").GetInt32());
        int frame = 0;
        bool timelineSame = true;
        float firstScale = 0, lastScale = 0;
        foreach (var row in timeline.GetProperty("frames").EnumerateArray())
        {
            int msec = row.GetProperty("msec").GetInt32();
            line.FrameTime = unchecked(line.FrameTime + msec);
            line.UpdateSlowMotion(msec);
            float result = line.ViewFrameSeconds(F(row.GetProperty("seconds")));
            timelineSame &= B(result) == row.GetProperty("result").GetUInt32() && SameState(line, row.GetProperty("after"), out _);
            if (frame++ == 0) firstScale = line.CodeTimeScale;
            lastScale = line.CodeTimeScale;
        }
        rig.Check(timelineSame && firstScale < 1.0f && lastScale == 0.3f,
            $"setslowmotion(1, 0.3, 0.5) parsed, then {frame} frames: the code and view scales lerp 1 -> 0.3 as retail ({firstScale} .. {lastScale})");
    }

    // F-Z10C: a centity that left the snapshot. The kept prevState comes from T6ClientMotion (admitted with the entity in two
    // snapshots, then a third without it), the record from the replayed CG_UpdateMoverRecord steps; retail ran
    // BG_AdjustPositionForMover / AdjustMovers over the slot as CG_TransitionSnapshot / CG_ShutdownEntity leave it.
    const int DepartedMover = 37;
    static void Departed(T6HudRig rig, JsonElement root)
    {
        int rows = 0, adjusts = 0, poses = 0, bare = 0;
        int pos = GL.LerpEntityState.pos + GL.trajectory_t.trBase, apos = GL.LerpEntityState.apos + GL.trajectory_t.trBase;
        foreach (var row in root.GetProperty("departed").EnumerateArray())
        {
            var steps = row.GetProperty("steps").EnumerateArray().ToArray();
            T6ServerGame.MoverInfo? info = null;
            if (row.GetProperty("recorded").GetBoolean())
                foreach (var step in steps)
                    info = T6ClientMoverRecords.UpdateMoverRecord(info, false, default, default,
                        Trajectory(step.GetProperty("prevPos")), Trajectory(step.GetProperty("prevApos")),
                        Trajectory(step.GetProperty("nextPos")), Trajectory(step.GetProperty("nextApos")),
                        unchecked((int)step.GetProperty("snapTime").GetUInt32()), unchecked((int)step.GetProperty("nextTime").GetUInt32()), NoGravity);
            else bare++;
            var last = steps[^1];
            var motion = new T6ClientMotion();
            bool zeroed = !motion.TryCentPreviousVector(DepartedMover, pos, out _);
            motion.AdmitSnapshot(DepartedSnapshot(unchecked((int)last.GetProperty("snapTime").GetUInt32()), last.GetProperty("prevPos"), last.GetProperty("prevApos")));
            motion.AdmitSnapshot(DepartedSnapshot(unchecked((int)last.GetProperty("nextTime").GetUInt32()), last.GetProperty("nextPos"), last.GetProperty("nextApos")));
            motion.AdmitSnapshot(DepartedSnapshot(unchecked((int)last.GetProperty("nextTime").GetUInt32() + 50), null, null));
            bool kept = motion.TryCentPreviousVector(DepartedMover, pos, out Vector3 prevPos) & motion.TryCentPreviousVector(DepartedMover, apos, out Vector3 prevApos);
            rig.Check(zeroed && kept, $"departed row {rows}: the slot is zero before any snapshot and keeps its prevState after it left");
            foreach (var adjust in row.GetProperty("adjust").EnumerateArray())
            {
                Span<float> origin = [F(adjust.GetProperty("origin")[0]), F(adjust.GetProperty("origin")[1]), F(adjust.GetProperty("origin")[2])];
                Span<float> angles = [F(adjust.GetProperty("anglesIn")[0]), F(adjust.GetProperty("anglesIn")[1]), F(adjust.GetProperty("anglesIn")[2])];
                bool withAngles = adjust.GetProperty("angles").GetBoolean();
                T6ClientMoverRecords.AdjustPositionForMover(info, prevPos, prevApos, unchecked((int)adjust.GetProperty("fromTime").GetUInt32()),
                    unchecked((int)adjust.GetProperty("toTime").GetUInt32()), origin, withAngles ? angles : Span<float>.Empty);
                rig.Check(Same(origin, adjust.GetProperty("originOut")) && Same(angles, adjust.GetProperty("anglesOut")),
                    $"00655d90 handler 0, departed row {rows} ({(info is null ? "no record" : "kept record")}): the kept centity carries as retail");
                adjusts++;
            }
            foreach (var mover in row.GetProperty("movers").EnumerateArray())
            {
                var pose = T6ClientMoverRecords.AdjustedMoverPose(info, prevPos, unchecked((int)mover.GetProperty("time").GetUInt32()));
                rig.Check(Same(pose.Origin, mover.GetProperty("origin")) && Same(pose.Angles, mover.GetProperty("angles")),
                    $"0042a670 handler 0, departed row {rows}: the pose AdjustMovers leaves on the kept centity");
                poses++;
            }
            rows++;
        }
        rig.Check(rows >= 32 && bare >= 8 && adjusts >= 192 && poses >= 96,
            $"the departed rows ({rows} centities, {bare} without a record, {adjusts} adjustments, {poses} mover poses)");
    }

    // A movement-entity snapshot holding the departed mover with these lerp pos / apos trajectories (null: without it).
    static ServerSnapshot DepartedSnapshot(int time, JsonElement? pos, JsonElement? apos)
    {
        using var data = new MemoryStream();
        using (var writer = new BinaryWriter(data, System.Text.Encoding.UTF8, true))
        {
            writer.Write(1); writer.Write(pos is null ? 0 : 1);
            if (pos is { } p && apos is { } a)
            {
                byte[] image = new byte[GL.entityState_s.Size];
                BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(GL.entityState_s.number), DepartedMover);
                WriteTrajectory(image, GL.entityState_s.lerp + GL.LerpEntityState.pos, p);
                WriteTrajectory(image, GL.entityState_s.lerp + GL.LerpEntityState.apos, a);
                writer.Write(DepartedMover); writer.Write(1); writer.Write(image.Length); writer.Write(image);
            }
        }
        return new() { ServerTime = time, PlayerState = new byte[GL.playerState_s.Size], MatchState = new byte[GL.MatchState.Size],
            ClientStates = [], Extensions = new Dictionary<string, byte[]> { [T6ServerGame.MovementEntityStateExtension] = data.ToArray() } };
    }

    static void WriteTrajectory(byte[] image, int at, JsonElement tr)
    {
        image[at + GL.trajectory_t.trType] = (byte)tr.GetProperty("type").GetInt32();
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(at + GL.trajectory_t.trTime), tr.GetProperty("time").GetUInt32());
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(at + GL.trajectory_t.trDuration), tr.GetProperty("duration").GetInt32());
        for (int k = 0; k < 3; ++k)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(at + GL.trajectory_t.trBase + 4 * k), tr.GetProperty("base")[k].GetUInt32());
            BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(at + GL.trajectory_t.trDelta + 4 * k), tr.GetProperty("delta")[k].GetUInt32());
        }
    }

    static T6SlowMotion Load(JsonElement e) => new()
    {
        Enable = e.GetProperty("enable").GetInt32() != 0, Type = e.GetProperty("type").GetInt32(),
        DelayMsec = unchecked((int)(uint)e.GetProperty("delayMsec").GetInt64()),
        StartTimescale = F(e.GetProperty("startTimescale")), EndTimescale = F(e.GetProperty("endTimescale")),
        StartMsec = unchecked((int)e.GetProperty("startMsec").GetUInt32()), EndMsec = unchecked((int)e.GetProperty("endMsec").GetUInt32()),
        ViewTimescale = F(e.GetProperty("viewTimescale")), ViewEnable = e.GetProperty("viewEnable").GetInt32() != 0,
        ViewType = e.GetProperty("viewType").GetInt32(),
        ViewStartTimescale = F(e.GetProperty("viewStartTimescale")), ViewEndTimescale = F(e.GetProperty("viewEndTimescale")),
        ViewStartMsec = unchecked((int)e.GetProperty("viewStartMsec").GetUInt32()), ViewEndMsec = unchecked((int)e.GetProperty("viewEndMsec").GetUInt32()),
        CodeTimeScale = F(e.GetProperty("codeTimeScale")), FrameTime = unchecked((int)e.GetProperty("frameTime").GetUInt32()),
    };

    static bool SameState(T6SlowMotion s, JsonElement e, out string why)
    {
        var expected = Load(e);
        var differ = new List<string>();
        void Is<T>(string name, T a, T b) where T : IEquatable<T> { if (!a.Equals(b)) differ.Add($"{name} {a} != {b}"); }
        Is("enable", s.Enable, expected.Enable); Is("type", s.Type, expected.Type); Is("delayMsec", s.DelayMsec, expected.DelayMsec);
        Is("startTimescale", B(s.StartTimescale), B(expected.StartTimescale)); Is("endTimescale", B(s.EndTimescale), B(expected.EndTimescale));
        Is("startMsec", s.StartMsec, expected.StartMsec); Is("endMsec", s.EndMsec, expected.EndMsec);
        Is("viewTimescale", B(s.ViewTimescale), B(expected.ViewTimescale)); Is("viewEnable", s.ViewEnable, expected.ViewEnable);
        Is("viewType", s.ViewType, expected.ViewType);
        Is("viewStartTimescale", B(s.ViewStartTimescale), B(expected.ViewStartTimescale)); Is("viewEndTimescale", B(s.ViewEndTimescale), B(expected.ViewEndTimescale));
        Is("viewStartMsec", s.ViewStartMsec, expected.ViewStartMsec); Is("viewEndMsec", s.ViewEndMsec, expected.ViewEndMsec);
        Is("codeTimeScale", B(s.CodeTimeScale), B(expected.CodeTimeScale)); Is("frameTime", s.FrameTime, expected.FrameTime);
        why = differ.Count == 0 ? "same" : string.Join(", ", differ);
        return differ.Count == 0;
    }
}
