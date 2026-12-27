using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;

namespace T6.Game;

// Benchmark-only selection of a genuine map-authored point. Coordinates in the
// request identify the authored record; they are never used as arbitrary spawn vectors.
internal static class T6ProfileSpawnFixture
{
    internal readonly record struct Point(string Classname, Vector3 Origin, Vector3 Angles)
    {
        internal string Fingerprint(string map) => $"{map}|{Classname}|{Vector(Origin)}|{Vector(Angles)}";
    }
    internal static string Vector(Vector3 v) => string.Join(',',
        v.X.ToString("R", CultureInfo.InvariantCulture), v.Y.ToString("R", CultureInfo.InvariantCulture),
        v.Z.ToString("R", CultureInfo.InvariantCulture));
    static Vector3 ParseVector(string value)
    {
        string[] parts = value.Split([',', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 3) throw new InvalidOperationException("Profile spawn vector requires three finite coordinates.");
        float[] values = parts.Select(x => float.Parse(x, CultureInfo.InvariantCulture)).ToArray();
        if (values.Any(x => !float.IsFinite(x))) throw new InvalidOperationException("Profile spawn vector is non-finite.");
        return new(values[0], values[1], values[2]);
    }
    internal static Point[] Authored(string text)
    {
        List<Point> points = [];
        foreach (Match record in Regex.Matches(text, @"\{[^}]*\}"))
        {
            var fields = Regex.Matches(record.Value, "\"([^\"]+)\"\\s+\"([^\"]*)\"")
                .ToDictionary(x => x.Groups[1].Value, x => x.Groups[2].Value, StringComparer.Ordinal);
            if (!fields.TryGetValue("classname", out string? classname) ||
                !classname.StartsWith("mp_tdm_spawn", StringComparison.Ordinal)) continue;
            if (!fields.TryGetValue("origin", out string? origin))
                throw new InvalidOperationException("Authored TDM spawn has no origin.");
            Vector3 angles = fields.TryGetValue("angles", out string? a) ? ParseVector(a) :
                fields.TryGetValue("angle", out string? yaw) ? new(0, float.Parse(yaw, CultureInfo.InvariantCulture), 0) : Vector3.Zero;
            if (!float.IsFinite(angles.Y)) throw new InvalidOperationException("Authored TDM spawn yaw is non-finite.");
            points.Add(new(classname, ParseVector(origin), angles));
        }
        return points.ToArray();
    }
    // A real class spawn may not be armed yet: the normal ClientSpawn clears
    // weapons and the gametype equips them afterward. Identify gameplay by the
    // assigned playing team and the script's chosen authored TDM spawn position.
    internal static bool IsGameplaySpawn(int sessionState, int team, Vector3 scriptOrigin,
        IReadOnlyList<Vector3> placedAuthoredOrigins) => sessionState == 0 && team is 1 or 2 &&
            placedAuthoredOrigins.Count(x => x == scriptOrigin) == 1;
    internal static Point Resolve(string request, string map, IReadOnlyList<Point> authored)
    {
        string[] parts = request.Split('|');
        if (parts.Length != 4 || !string.Equals(parts[0], map, StringComparison.Ordinal))
            throw new InvalidOperationException("Profile spawn request has wrong map or invalid fingerprint; use map|classname|x,y,z|pitch,yaw,roll.");
        var requested = new Point(parts[1], ParseVector(parts[2]), ParseVector(parts[3]));
        Point[] matches = authored.Where(x => x == requested).ToArray();
        if (matches.Length != 1)
            throw new InvalidOperationException($"Profile spawn fingerprint matches {matches.Length} authored TDM points; exactly one is required.");
        return matches[0];
    }
}

internal sealed partial class T6ServerGame
{
    bool profileSpawnFixtureUsed, profileSpawnFixtureDeferredLogged;
    void ApplyProfileSpawnFixture(uint player, Span<float> origin, Span<float> angles)
    {
        string? request = Environment.GetEnvironmentVariable("T6_PROFILE_SPAWN");
        if (string.IsNullOrEmpty(request) || profileSpawnFixtureUsed) return;
        // The rendered fixture owns only the ordinary loopback human in slot zero.
        // Bot/higher-slot spawns retain the script's choice and do not consume this one-shot.
        if (mem.I32(player + GE.s_number) != 0) return;
        if (Environment.GetEnvironmentVariable("T6_PROFILE_AUTOJOIN") != "1" ||
            !svs_clients[0].isLocalAddress || svs_clients[0].bIsTestClient || svs_clients[0].state != CS_ACTIVE)
            throw new InvalidOperationException("Profile spawn requires the opt-in normal local human gameplay fixture.");
        var authored = T6ProfileSpawnFixture.Authored(Encoding.Latin1.GetString(CM_EntityString()));
        if (request == MapName + "|list")
        {
            foreach (var point in authored)
                Com_Printf(0, $"profile fixture: authoredSpawn={point.Fingerprint(MapName)}\n");
            Com_Printf(0, "profile fixture: spawn discovery only; no view pin was applied\n");
            profileSpawnFixtureUsed = true;
            return;
        }
        var chosen = T6ProfileSpawnFixture.Resolve(request, MapName, authored);
        List<uint> live = [];
        List<Vector3> placedAuthoredOrigins = [];
        for (int slot = T6GameMemory.MAX_CLIENTS; slot < level_num_entities; ++slot)
        {
            uint ent = T6GameMemory.Ent(slot);
            if (mem.U8(ent + GE.r_inuse) == 0) continue;
            string classname = S(sl.SL_ConvertToString(mem.U16(ent + GE.classname)));
            if (!classname.StartsWith("mp_tdm_spawn", StringComparison.Ordinal)) continue;
            Vector3 placedOrigin = new(mem.F32(ent + GE.r_currentOrigin), mem.F32(ent + GE.r_currentOrigin + 4),
                mem.F32(ent + GE.r_currentOrigin + 8));
            Vector3 placedAngles = new(mem.F32(ent + GE.r_currentAngles), mem.F32(ent + GE.r_currentAngles + 4),
                mem.F32(ent + GE.r_currentAngles + 8));
            if (authored.Any(x => x.Classname == classname && x.Origin.X == placedOrigin.X &&
                x.Origin.Y == placedOrigin.Y && x.Angles == placedAngles))
                placedAuthoredOrigins.Add(placedOrigin);
            if (classname != chosen.Classname) continue;
            // placespawnpoint traces vertically to the floor: the live Z may differ
            // from the authored record. X/Y and authored angles must remain exact.
            if (mem.F32(ent + GE.r_currentOrigin) == chosen.Origin.X &&
                mem.F32(ent + GE.r_currentOrigin + 4) == chosen.Origin.Y &&
                mem.F32(ent + GE.r_currentAngles) == chosen.Angles.X &&
                mem.F32(ent + GE.r_currentAngles + 4) == chosen.Angles.Y &&
                mem.F32(ent + GE.r_currentAngles + 8) == chosen.Angles.Z)
                live.Add(ent);
        }
        if (live.Count != 1)
            throw new InvalidOperationException($"Profile spawn fingerprint has {live.Count} placed live entities; exactly one is required.");
        var originalOrigin = new Vector3(origin[0], origin[1], origin[2]);
        var originalAngles = new Vector3(angles[0], angles[1], angles[2]);
        uint client = mem.U32(player + GE.client);
        int sessionState = mem.I32(client + GC.sess);
        int team = mem.I32(client + GC.sess_cs + GL.clientState_s.team);
        if (!T6ProfileSpawnFixture.IsGameplaySpawn(sessionState, team, originalOrigin, placedAuthoredOrigins))
        {
            if (!profileSpawnFixtureDeferredLogged)
            {
                profileSpawnFixtureDeferredLogged = true;
                Com_Printf(0, $"profile fixture: authored spawn pin deferred sessionState={sessionState} team={team} " +
                    $"pmtype={mem.I32(client + GL.playerState_s.pm_type)} originalOrigin={T6ProfileSpawnFixture.Vector(originalOrigin)}; " +
                    "awaiting normal assigned-team spawn at one uniquely placed authored TDM point\n");
            }
            return;
        }
        uint spawn = live[0];
        for (int axis = 0; axis < 3; ++axis)
        {
            origin[axis] = mem.F32(spawn + GE.r_currentOrigin + (uint)axis * 4);
            angles[axis] = mem.F32(spawn + GE.r_currentAngles + (uint)axis * 4);
            if (!float.IsFinite(origin[axis]) || !float.IsFinite(angles[axis]))
                throw new InvalidOperationException("Profile spawn live entity has non-finite vectors.");
        }
        profileSpawnFixtureUsed = true;
        Com_Printf(0, $"profile fixture: selectedAuthoredSpawn={chosen.Fingerprint(MapName)} entity={mem.I32(spawn + GE.s_number)} " +
            $"sessionState={sessionState} team={team} originalAuthoredMatches=1 request={request} originalOrigin={T6ProfileSpawnFixture.Vector(originalOrigin)} originalAngles={T6ProfileSpawnFixture.Vector(originalAngles)} " +
            $"placedOrigin={T6ProfileSpawnFixture.Vector(new(origin[0], origin[1], origin[2]))} placedAngles={T6ProfileSpawnFixture.Vector(new(angles[0], angles[1], angles[2]))}\n");
    }
}
