using T6.Content.Loader;

namespace T6.Content;

/// <summary>
/// Map entities from clipMap_t.mapEnts (spec §7). The entity string is read as G_SpawnEntitiesFromString
/// (0x005f4910) reads it: G_ParseSpawnVars (0x0059c810) over G_EntityParseToken (0x0059c780, Com_ParseExt with line
/// breaks allowed) yields '{' then "key" "value" pairs until '}'; the first block is worldspawn. Emitted: worldspawn
/// (plus level_name), one player_start, then every G_IsSpawnPoint (0x00679d00) entity; the start's and the spawn
/// points' origins are converted from T6 foot positions to the PlayerStart convention (PlayerStartOrigin).
/// </summary>
internal static class T6WorldEntities
{
    /// <summary>G_EntityParseToken copies at most 0x3ff characters of a token (buffer[0x3ff] = 0).</summary>
    const int MaxTokenLength = 0x3FF;

    public static void Add(LoadedZone zone, uint clipMap, string mapName, T6World world, T6WorldStats stats, bool inspection = false,
        T6WorldSourceComposition? composition = null)
    {
        uint mapEnts = zone.U32(clipMap + L.clipMap_t.mapEnts);
        if (mapEnts == 0)
            throw new InvalidDataException("clipMap has no mapEnts");
        uint text = zone.U32(mapEnts + L.MapEnts.entityString);
        if (text == 0)
            throw new InvalidDataException("mapEnts has no entity string");
        stats.SourceEntityText = zone.String(text);
        var entities = Parse(stats.SourceEntityText);
        if (entities.Count == 0)
            throw new InvalidDataException("SpawnEntities: no entities");
        stats.SourceBaseEntitiesParsed = entities.Count;
        stats.SourceEntityClassnames = entities.GroupBy(Classname, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        stats.ComposedSourceEntityText = stats.SourceEntityText;
        if (composition is not null)
        {
            // G_EntityParseToken (t6zm 004e0a50..004e0ac1) reaches the addon only
            // after the base source ends, once. Preserve all authored addon blocks,
            // including its worldspawn, without replacing or deduplicating entities.
            var addonEntities = Parse(composition.EntityText);
            entities.AddRange(addonEntities);
            stats.SourceAddonEntityText = composition.EntityText;
            stats.SourceAddonName = composition.AddonName;
            stats.SourceAddonDefiningZone = composition.DefiningZone;
            stats.SourceAddonEntitiesParsed = addonEntities.Count;
            if (composition.EntityText.Length != 0)
                stats.ComposedSourceEntityText += "\n" + composition.EntityText;
        }
        stats.EntitiesParsed = entities.Count;
        stats.ComposedSourceEntityClassnames = entities.GroupBy(Classname, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

        var worldspawn = entities[0].ToDictionary(StringComparer.OrdinalIgnoreCase);
        worldspawn["level_name"] = mapName;
        world.Entities.Add(worldspawn);
        if (inspection)
        {
            stats.PlayerStartSource = "none (static inspection)";
            return;
        }

        var spawns = entities.Skip(1).Where(e => IsSpawnPoint(Classname(e))).ToList();
        stats.SpawnEntities = spawns.Count;

        var start =
            spawns.FirstOrDefault(e => Classname(e).StartsWith("mp_tdm_spawn", StringComparison.OrdinalIgnoreCase))
            ?? spawns.FirstOrDefault(e => Classname(e).Equals("mp_dm_spawn", StringComparison.OrdinalIgnoreCase))
            ?? spawns.FirstOrDefault()
            ?? entities.Skip(1).FirstOrDefault(e => Classname(e).Equals("mp_global_intermission", StringComparison.OrdinalIgnoreCase));
        if (start is null)
            throw new InvalidDataException("map has no spawn point and no mp_global_intermission");
        if (!start.TryGetValue("origin", out string? origin))
            throw new InvalidDataException($"{Classname(start)} has no origin");
        var playerStart = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["classname"] = "player_start",
            ["origin"] = PlayerStartOrigin(origin),
        };
        if (start.TryGetValue("angles", out string? angles))
            playerStart["angles"] = angles;
        // The chosen start precedes the spawn points: Ferrite projects every spawn-class entity ("*_spawn" included)
        // into a PlayerStart row in entity order, and at equal priority the lowest order wins.
        world.Entities.Add(playerStart);
        stats.PlayerStartSource = Classname(start);

        // Spawn points keep every key; their origin moves to Ferrite's PlayerStart convention like the start's, since
        // Ferrite reads each of them as a PlayerStart transform.
        foreach (var spawn in spawns)
        {
            var emitted = new Dictionary<string, string>(spawn, StringComparer.OrdinalIgnoreCase);
            if (spawn.TryGetValue("origin", out string? spawnOrigin))
                emitted["origin"] = PlayerStartOrigin(spawnOrigin);
            world.Entities.Add(emitted);
        }
    }

    /// <summary>
    /// A T6 spawn point's origin is a foot position: ClientSpawn (0x00577260) copies the spawn origin straight into
    /// ps.origin / r.currentOrigin with bounds mins (-15,-15,0) .. maxs (15,15,playerMaxs.z = 70) (bg_pmove playerMins
    /// 0x00ab6c50 / playerMaxs 0x00ab6c5c), so the origin is the bottom of the player hull. A Ferrite PlayerStart is an
    /// OPlayerStart: its location is the centre of its own editor capsule, which stands on the authored floor point
    /// (Ferrite.Managed.PlayerStart.FromFloorPoint). Retail's GScr_PlaceSpawnPoint (0x005e14b0: capsule trace up 128,
    /// then down 262144, onto the floor) is gametype script behaviour and runs in the project's GameMode.
    /// </summary>
    static string PlayerStartOrigin(string origin)
    {
        var parts = origin.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var values = new float[3];
        if (parts.Length != 3 || !Enumerable.Range(0, 3).All(i => float.TryParse(parts[i],
                System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out values[i])
                && float.IsFinite(values[i])))
            throw new InvalidDataException($"spawn origin '{origin}' is not three finite numbers");
        var start = global::Ferrite.Managed.PlayerStart.FromFloorPoint(new(values[0], values[1], values[2]));
        return string.Join(' ', parts[0], parts[1], start.Z.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
    }

    static string Classname(IReadOnlyDictionary<string, string> entity) =>
        entity.TryGetValue("classname", out string? name) ? name : "";

    /// <summary>
    /// G_IsSpawnPoint (0x00679d00), I_strnicmp lengths as retail passes them: mp_dm_spawn and mp_uspawn_point
    /// whole-string, the others as prefixes of their own length.
    /// </summary>
    static bool IsSpawnPoint(string classname)
    {
        static bool Whole(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
        static bool Prefix(string prefix, string s) => s.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        return Whole("mp_dm_spawn", classname) || Prefix("mp_wager_spawn", classname) || Prefix("mp_tdm_spawn", classname)
            || Prefix("mp_ctf_spawn", classname) || Prefix("mp_dom_spawn", classname) || Prefix("mp_sab_spawn", classname)
            || Prefix("mp_sd_spawn", classname) || Prefix("mp_twar_spawn", classname) || Whole("mp_uspawn_point", classname);
    }

    /// <summary>
    /// The block structure of G_ParseSpawnVars. Keys keep their first value, as G_SpawnString (0x0059ca40) returns
    /// the first case-insensitive match.
    /// </summary>
    internal static List<IReadOnlyDictionary<string, string>> Parse(string text)
    {
        var entities = new List<IReadOnlyDictionary<string, string>>();
        int cursor = 0;
        while (NextToken(text, ref cursor) is { } open)
        {
            if (open != "{")
                throw new InvalidDataException($"G_ParseSpawnVars: found {open} when expecting {{");
            var entity = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            while (true)
            {
                string key = NextToken(text, ref cursor) ?? throw new InvalidDataException("G_ParseSpawnVars: EOF without closing brace");
                if (key == "}")
                    break;
                string value = NextToken(text, ref cursor) ?? throw new InvalidDataException("G_ParseSpawnVars: EOF without closing brace");
                if (value == "}")
                    throw new InvalidDataException("G_ParseSpawnVars: closing brace without data");
                entity.TryAdd(key, value);
            }
            entities.Add(entity);
        }
        return entities;
    }

    /// <summary>
    /// Com_ParseExt (0x00706190) with line breaks allowed: skips bytes that are below '!' as signed chars (so
    /// 0x80-0xFF too) and // or /* */ comments; a quoted string ends at '"' or end of text, with \" and \\ unescaped
    /// and any other backslash kept; anything else is read as a run of bytes above ' '. Null at end of text.
    /// </summary>
    static string? NextToken(string text, ref int cursor)
    {
        static bool Blank(char c) => c < '!' || c >= 0x80;
        while (true)
        {
            while (cursor < text.Length && Blank(text[cursor]))
                ++cursor;
            if (cursor >= text.Length)
                return null;
            if (text[cursor] == '/' && cursor + 1 < text.Length && text[cursor + 1] == '/')
            {
                while (cursor < text.Length && text[cursor] != '\n')
                    ++cursor;
                continue;
            }
            if (text[cursor] == '/' && cursor + 1 < text.Length && text[cursor + 1] == '*')
            {
                int end = text.IndexOf("*/", cursor + 2, StringComparison.Ordinal);
                cursor = end < 0 ? text.Length : end + 2;
                continue;
            }
            break;
        }
        var token = new System.Text.StringBuilder();
        if (text[cursor] == '"')
        {
            ++cursor;
            while (cursor < text.Length && text[cursor] != '"')
            {
                char c = text[cursor++];
                if (c == '\\' && cursor < text.Length && (text[cursor] == '"' || text[cursor] == '\\'))
                    c = text[cursor++];
                if (token.Length < MaxTokenLength)
                    token.Append(c);
            }
            if (cursor < text.Length)
                ++cursor;
        }
        else
        {
            while (cursor < text.Length && !Blank(text[cursor]))
            {
                if (token.Length < MaxTokenLength)
                    token.Append(text[cursor]);
                ++cursor;
            }
        }
        return token.ToString();
    }
}
