using Ferrite.Managed;
using T6.Content.LuiCod;

// retail-search: the pure half of the retail public-match search (PartyRetailSearch.cs, PartyMatchmaking.cs retail arms), behind T6RetailWire.Enabled. Needs no install.
// Covers: the MatchMakingQuery of Session_SetupMatchMakingQuery 00850ae0 (map packs, the empty search with a parking playlist, the team size, the ignore sentinel) and its engine
// query (the keys the OnlineDemonware plugin reads); the QoS payload parser 00850f30; the retail attribute names in PartyProber_AddHost; the retail rules of the result filter;
// and that with the gate off the Ferrite query is unchanged.
internal static class RetailSearchCommand
{
    static int failures_;
    static int checks_;

    static void Check(bool condition, string label)
    {
        ++checks_;
        if (condition) return;
        ++failures_;
        Console.Error.WriteLine("FAIL: " + label);
    }

    static T6OnlineSession Host(int id, int members, int max, params OnlineAttribute[] attributes) =>
        new(new OnlineSessionId("DEMONWARE", [(byte)id, 1, 2, 3]), null, null, OnlineSessionKind.Match, members, max, null, false, attributes);

    public static int Run()
    {
        failures_ = checks_ = 0;
        T6SessionMapping.BuildHashOverride = "testbuild";
        try
        {
            Query();
            Qos();
            Prober();
            Gate();
            Wad();
        }
        finally
        {
            T6SessionMapping.BuildHashOverride = null;
        }
        Console.WriteLine(failures_ == 0 ? $"PASS retail-search: {checks_} checks" : $"FAIL retail-search: {failures_} of {checks_} checks failed");
        return failures_ == 0 ? 0 : 1;
    }

    static void Query()
    {
        var input = new T6RetailQueryInputs { PlaylistId = 5, DesiredMapPacks = 0x1e, PlaylistVersion = 77, PartyMembers = 3, AverageSkill = 12.5f, SkillWeight = 0.25f };
        var query = T6RetailMatchQuery.Setup(input);
        Check(query.ShowInMatchmaking == 1 && query.NetcodeVersion == 2091, "query: show in matchmaking 1, netcode 2091");
        Check(query.MapPacks == (0x1e & 0x7fffffff), "query: the desired packs and (searchSessionMapPackFlags | 6)");
        Check(query.PlaylistNumber == 5 && query.PlaylistVersion == 77 && query.TeamSize == 3 && query.IsEmpty == 0, "query: playlist, version, team size = the members, not empty");
        Check(query.Skill == 12.5f && query.SkillWeight == 0.25f, "query: skill and its weight");

        input.SearchSessionMapPackFlags = 0x10;
        Check(T6RetailMatchQuery.Setup(input).MapPacks == (0x1e & (0x10 | 6)), "query: the dvar mask is or-ed with the base packs 6");
        input.BaseMapPacks = T6RetailQueryInputs.ZombiesBaseMapPackFlags;
        Check(T6RetailMatchQuery.Setup(input).MapPacks == (0x1e & (0x10 | 2)), "query: the Zombies base packs are 2 (t6zm 007a9f30), not 6");
        input.BaseMapPacks = T6RetailQueryInputs.BaseMapPackFlags;
        input.SearchSessionMapPackFlags = T6RetailQueryInputs.Ignore;
        input.SearchSessionIgnoreMapPacks = true;
        Check(T6RetailMatchQuery.Setup(input).MapPacks == T6RetailQueryInputs.Ignore, "query: searchSessionIgnoreMapPacks sends no map packs");
        input.SearchSessionIgnoreMapPacks = false;

        input.PartyMembers = 0;
        Check(T6RetailMatchQuery.Setup(input).TeamSize == 1, "query: the team size is at least 1");

        input.PlaylistNumberOffset = 1000;
        Check(T6RetailMatchQuery.Setup(input).PlaylistNumber == 1005, "query: a Zombies search sends playlist + 1000 (t6zm 00851770)");
        input.PlaylistNumberOffset = 0;
        input.SearchEmpty = true;
        input.ParkingPlaylist = 9;
        var parked = T6RetailMatchQuery.Setup(input);
        Check(parked.PlaylistNumber == 9 && parked.MapPacks == T6RetailQueryInputs.Ignore && parked.TeamSize == 1 && parked.IsEmpty == 1,
              "query: an empty search looks in the parking playlist, ignores the packs, team size 1");
        input.ParkingPlaylist = 0;
        var empty = T6RetailMatchQuery.Setup(input);
        Check(empty.PlaylistNumber == 5 && empty.MapPacks == (0x1e & 0x7fffffff) && empty.TeamSize == 1 && empty.IsEmpty == 1, "query: an empty search without a parking playlist keeps the playlist and the packs");

        input.SearchEmpty = false;
        input.PartyMembers = 2;
        input.Geo[0] = 4;
        input.GeoWeight[0] = 0.5f;
        var engine = T6RetailMatchQuery.Setup(input).ToSessionQuery("bucket");
        string[] keys = engine.Filters.Select(f => f.Value.Key).ToArray();
        string[] expected = ["show_in_matchmaking", "netcode_version", "map_packs", "playlist_version", "playlist_number", "is_empty", "team_size", "skill", "skill_weight", "geo_1",
                             "geo_1_weight", "geo_2_weight", "geo_3_weight", "geo_4_weight"];
        Check(keys.SequenceEqual(expected), "engine query: the plugin's keys, the ignored geo tiers 2..4 are not sent: " + string.Join(",", keys));
        Check(engine.MinOpenSlots == 2 && engine.MaxResults == 50 && engine.Bucket == "bucket", "engine query: free slots = the team size, 50 results (0059f120)");
        Check(engine.Filters.All(f => f.Value.Searchable), "engine query: every value is a searchable attribute");
        Check(engine.Filters.First(f => f.Value.Key == "skill").Value.DoubleValue == 12.5, "engine query: the skill is a double");
        Check(engine.Filters.First(f => f.Value.Key == "geo_1").Value.IntValue == 4, "engine query: a geo tier that is set is sent");
    }

    static byte[] Payload(int protocol, bool isMp, bool migrating, int slots, int maxLocal, bool guests, bool ending, bool loading, bool dedicated, ulong xuid)
    {
        var w = new T6PartyMsg(32, retail: true);
        w.WriteBits((ulong)protocol, 16);
        w.WriteBit(isMp);
        w.WriteBit(migrating);
        w.WriteBits((ulong)slots, 6);
        w.WriteBits((ulong)maxLocal, 3);
        w.WriteBit(guests);
        w.WriteBit(ending);
        w.WriteBit(loading);
        w.WriteBit(dedicated);
        w.WriteBits(xuid & 0xffffffffUL, 32);
        w.WriteBits(xuid >> 32, 32);
        var raw = new byte[16];
        w.Bytes.CopyTo(raw);
        return raw;
    }

    static void Qos()
    {
        byte[] raw = Payload(0x82b, true, false, 17, 4, true, true, false, true, 0x0110000112345678UL);
        Check(T6RetailQosPayload.TryParse(raw, out var p), "qos payload: parses");
        Check(p.Protocol == 0x82b && p.IsMp && !p.IsMigrating && p.NumAvailableSlots == 17 && p.MaxLocalPlayersAllowed == 4 && p.AllowGuests && p.IsMatchEnding && !p.IsLoading && p.IsDedicated &&
              p.Xuid == 0x0110000112345678UL, "qos payload: every field");
        Check(T6RetailQosPayload.TryParseHex(Convert.ToHexString(raw), out var again) && again == p, "qos payload: the hex attribute form");
        Check(!T6RetailQosPayload.TryParse(Payload(0x82a, true, false, 1, 1, false, false, false, false, 1), out _), "qos payload: a protocol mismatch is refused (QoS protocol version mismatch!)");
        Check(!T6RetailQosPayload.TryParse(raw.AsSpan(0, 12), out _), "qos payload: a size other than 0x10 is refused");
        Check(!T6RetailQosPayload.TryParseHex("zz", out _), "qos payload: a bad hex text is refused");
    }

    static void Prober()
    {
        using var gate = T6RetailWire.Override(true);
        var prober = new T6Prober(new T6ProbeDvars(), new T6SessionHistory(), zombies: false, minPlayers: 0, ownMapPacks: 6);
        var host = Host(1, 3, 18, OnlineAttribute.OfInt64("map_packs", 6), OnlineAttribute.OfDouble("skill", 7.5), OnlineAttribute.OfInt64("geo_1", 1), OnlineAttribute.OfInt64("geo_4", 4));
        Check(prober.AddHost(host) == T6ProbeAdd.Added, "AddHost (retail keys): added");
        var added = prober.Hosts[0];
        Check(added.MapPacks == 6 && added.Skill == 7.5f && added.Geo1 == 1 && added.Geo4 == 4 && added.NumPublicSlots == 18 && added.OccupiedPublicSlots == 3, "AddHost (retail keys): map_packs, skill, geo_1..4, the slots");
        Check(prober.AddHost(Host(2, 1, 18, OnlineAttribute.OfInt64("map_packs", 0x10))) == T6ProbeAdd.MapPacks, "AddHost (retail keys): packs we do not own are ignored");
        Check(T6SessionAttr.MapPacks == "map_packs" && T6SessionAttr.Geo(3) == "geo_3", "attribute names: the retail ones under the gate");
    }

    static byte[] Deflate(byte[] data)
    {
        using var output = new MemoryStream();
        using (var zlib = new System.IO.Compression.ZLibStream(output, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(data);
        return output.ToArray();
    }

    // A synthetic online WAD as LiveStorage_ProcessOnlineWAD 007f12b0 reads it: 16 byte header (magic, ?, count, minimum feature version), 44 byte entries (32 byte name, big endian
    // compressed size, uncompressed size, offset), the zlib entries.
    static byte[] MakeWad(bool bigEndianHeader, uint minimum, params (string Name, string Text)[] entries)
    {
        var blobs = entries.Select(e => Deflate(System.Text.Encoding.Latin1.GetBytes(e.Text))).ToArray();
        int directoryEnd = 16 + 44 * entries.Length;
        var file = new List<byte>(new byte[directoryEnd]);
        void Put(int at, uint value, bool big)
        {
            for (int i = 0; i < 4; ++i)
                file[at + i] = (byte)(value >> ((big ? 3 - i : i) * 8));
        }
        Put(0, 0x543377ab, bigEndianHeader);
        Put(8, (uint)entries.Length, bigEndianHeader);
        Put(12, minimum, bigEndianHeader);
        int offset = directoryEnd;
        for (int i = 0; i < entries.Length; ++i)
        {
            int at = 16 + 44 * i;
            var name = System.Text.Encoding.Latin1.GetBytes(entries[i].Name);
            for (int k = 0; k < name.Length; ++k)
                file[at + k] = name[k];
            Put(at + 32, (uint)blobs[i].Length, true);
            Put(at + 36, (uint)entries[i].Text.Length, true);
            Put(at + 40, (uint)offset, true);
            offset += blobs[i].Length;
        }
        foreach (var blob in blobs)
            file.AddRange(blob);
        return file.ToArray();
    }

    static void Wad()
    {
        const string playlists = "version 77\n// playlists\n";
        foreach (bool big in new[] { true, false })
        {
            byte[] file = MakeWad(big, 5, ("playlists_mp.info", playlists), ("leagues.info", "x"));
            Check(T6RetailWad.TryParse(file, out var wad, out string error) && wad is not null, $"wad ({(big ? "big" : "little")} endian header): parses ({error})");
            if (wad is null)
                continue;
            Check(wad.Entries.Count == 2 && wad.MinimumFeatureVersion == 5, "wad: two entries, the minimum feature version from word 12");
            Check(wad.Find("PLAYLISTS_MP.INFO") is { } p && System.Text.Encoding.Latin1.GetString(p.Data) == playlists, "wad: the entry is found case insensitively and inflated");
        }
        byte[] good = MakeWad(true, 1, ("a", "hello"));
        Check(!T6RetailWad.TryParse(good.AsSpan(0, 10), out _, out _), "wad: a file shorter than the header is refused");
        var badMagic = (byte[])good.Clone();
        badMagic[0] ^= 0xff;
        Check(!T6RetailWad.TryParse(badMagic, out _, out _), "wad: a wrong magic is refused");
        var badOffset = (byte[])good.Clone();
        badOffset[16 + 43] = 0;   // the entry's offset low byte: now inside the directory
        Check(!T6RetailWad.TryParse(badOffset, out _, out string offsetError) && offsetError.Contains("invalid entry directory"), "wad: an offset inside the directory is refused");
        var badStream = (byte[])good.Clone();
        badStream[^1] ^= 0xff;
        badStream[^2] ^= 0xff;
        Check(!T6RetailWad.TryParse(badStream, out _, out string streamError) && streamError.Contains("Could not decompress"), "wad: a corrupt zlib stream is refused");
        Check(T6RetailOnlineData.WadFileName(false) == "online_tu17_mp_english.wad" && T6RetailOnlineData.WadFileName(true) == "online_tu17_zm_english.wad", "wad: the file names (007f0ab0)");

        // s_ffotdVersion from the FFOTD's settings cfg (live 2026-12-04: MP 147 cfg line 1 "ffotdversion 11", ZM "ffotdversion 1").
        Check(T6RetailOnlineData.ParseFfotdVersionCommand("ffotdversion 11\nmaxNumAvatarOffers 32\nexec dvar_defaults.cfg\n") == 11, "ffotd: version command (MP cfg)");
        Check(T6RetailOnlineData.ParseFfotdVersionCommand("ffotdversion 1\r\nui_inGameStoreVisible 1\r\n") == 1, "ffotd: version command (CRLF)");
        Check(T6RetailOnlineData.ParseFfotdVersionCommand("  FFOTDVersion \"7\"\n") == 7, "ffotd: command name is case-insensitive, quoted argument");
        Check(T6RetailOnlineData.ParseFfotdVersionCommand("ffotdversion abc\n") == 0, "ffotd: atoi of a non-number is 0");
        Check(T6RetailOnlineData.ParseFfotdVersionCommand("set ffotdversion_x 3\nexec blackbox.cfg\n") == null, "ffotd: no command, no version");

        // FFOTD chunks (007f19b0): "ffotd_tu17_mp_147.ff.00", footer "SKID", BE timestamp, BE total size, chunk count, chunk index.
        Check(T6RetailFfotd.FileName(false) == "ffotd_tu17_mp_147.ff" && T6RetailFfotd.ChunkName(T6RetailFfotd.FileName(false), 1) == "ffotd_tu17_mp_147.ff.01", "ffotd: the chunk names");
        byte[] Chunk(byte[] body, uint stamp, uint total, int count, int index)
        {
            var bytes = new byte[body.Length + 16];
            body.CopyTo(bytes, 0);
            "SKID"u8.CopyTo(bytes.AsSpan(body.Length));
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(body.Length + 4), stamp);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(body.Length + 8), total);
            bytes[body.Length + 14] = (byte)count;
            bytes[body.Length + 15] = (byte)index;
            return bytes;
        }
        var ffotd = new T6RetailFfotd();
        Check(ffotd.Accept(Chunk([1, 2, 3], 9, 5, 2, 0)) && !ffotd.Complete, "ffotd: the first chunk is taken");
        Check(!ffotd.Accept(Chunk([4, 5], 10, 5, 2, 1)), "ffotd: a mismatched timestamp is refused");
        Check(ffotd.Accept(Chunk([4, 5], 9, 5, 2, 1)) && ffotd.Complete && ffotd.Data.SequenceEqual(new byte[] { 1, 2, 3, 4, 5 }), "ffotd: the second chunk completes the file");
        Check(!new T6RetailFfotd().Accept(Chunk([1], 9, 5, 2, 1)), "ffotd: a first chunk that is not index 0 is refused");
        Check(!new T6RetailFfotd().Accept(new byte[20]), "ffotd: a chunk without the SKID footer is refused");
        // The layout seen live (wire size 43600 = 43584 body + footer): the footer words are little endian on PC (_BigLong is the identity, Swap_Init 00706ad0), so the
        // total size bytes 40 AA 00 00 are 0xAA40 = 43584, not 0x40AA0000.
        var live = new byte[43600];
        "SKID"u8.CopyTo(live.AsSpan(43584));
        live[43584 + 8] = 0x40;
        live[43584 + 9] = 0xAA;
        live[43584 + 14] = 1;
        var one = new T6RetailFfotd();
        Check(one.Accept(live) && one.Complete && one.Data.Length == 43584, "ffotd: the footer's total size is little endian (40 AA 00 00 = 43584)");
    }

    static void Gate()
    {
        var criteria = new T6MatchCriteria
        {
            Zombies = false,
            BuildHash = "b",
            PlaylistVersion = 1,
            PlaylistNumber = 5,
            RetailQuery = () => T6RetailMatchQuery.Setup(new T6RetailQueryInputs { PlaylistId = 5, PlaylistVersion = 1, PartyMembers = 1 }),
        };
        var ferrite = T6MatchQuery.Build(criteria, OnlineSearchDistance.Far);
        Check(ferrite.Filters.Select(f => f.Value.Key).SequenceEqual(new[] { "netcode", "plver", "plnum", "showmm" }) && ferrite.Distance == OnlineSearchDistance.Far,
              "gate off: the Ferrite query is built even when a retail query is set");
        Check(T6SessionAttr.MapPacks == "mappacks" && T6SessionAttr.Geo(1) == "geo1", "gate off: the Ferrite attribute names");
        var other = new OnlineUserId("FAKE", [8], "other");
        var full = new T6OnlineSession(new OnlineSessionId("FAKE", [1]), other, null, OnlineSessionKind.Match, 11, 12, null, false, []);
        Check(T6MatchQuery.RejectReason(criteria, full, null) is null, "gate off: a lobby with room for one is accepted");
        var party = new T6MatchCriteria { PartySize = 2, RetailQuery = criteria.RetailQuery };
        Check(T6MatchQuery.RejectReason(party, full, null) is not null, "gate off: no room for a party of two");
        using (T6RetailWire.Override(true))
        {
            var retail = T6MatchQuery.Build(criteria, OnlineSearchDistance.Far);
            Check(retail.Filters.Any(f => f.Value.Key == "playlist_number") && retail.Distance == OnlineSearchDistance.Worldwide, "gate on: the retail query is built");
            Check(T6MatchQuery.RejectReason(party, full, null) is null, "gate on: the free slots are the host's verdict (the server filtered by team size)");
            Check(T6MatchQuery.RejectReason(party, new T6OnlineSession(new OnlineSessionId("FAKE", [1]), null, null, OnlineSessionKind.Party, 1, 12, null, false, []), null) is not null,
                  "gate on: a session of another kind is not a host");
        }
    }
}
