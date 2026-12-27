using T6.Content;
using T6.Content.Loader;

namespace T6.Game;

// SND-BANK: soundexists (t6zm 00848920 -> 004c7510) and soundgetplaybacktime (t6mp 00849e30 -> 004796a0) answered from the process's
// loaded sound banks (T6SndDatabaseSession: SND_BankAliasLookup, SND_AssetBankFindEntry / FindLoaded, SND_AssetBankGetLengthMs).
// A listen host's databases (mp_raid, zm_transit) load with a client sound owner, so DB_WaitForLoadingBanks leaves every bank READY
// after each zone; the builtins are then called through the rig and compared with values derived independently from the asset data:
// the alias list found by NAME (not the hash index) in the newest bank that may answer, its variants' streamed TOC rows read again
// from the installed .sabs files and the resident rows from the bank's loadedAssets, each length frames * 1000 / rate + 500 / + 250.
internal static class T6SndAliasQueryTests
{
    [HudSuite("sound-alias-queries")]
    static void CheckSoundAliasQueries(T6HudRig rig)
    {
        string install = rig.Game.Database.InstallRoot;
        string language = T6ContentPlugin.LocalizationLanguage(install, out _) ?? "english";

        // ---- a dedicated server (SND_ShouldInit 0): no session, the bank table empty -> 0 / -1 ----
        using (var server = new XAssetDatabase(Path.GetTempPath(), "english"))
        using (var sound = new T6SndClientLifetime(server, dedicated: 1, noSound: false))
        {
            var queries = new T6SndProcessAliases(server);
            uint hash = T6SndHash.SND_HashName("zmb_spawn_powerup"u8);
            rig.Check(sound.Session == null && !queries.HasAliasList(hash) && queries.GetPlaybackTimeMilliseconds(hash) == -1,
                "dedicated: no sound session, soundexists 0 and soundgetplaybacktime -1 for every alias");
        }

        var mp = CheckLevel(rig, install, language, T6ModeProfile.Multiplayer, "mp_raid",
            present: ["wpn_grenade_explode", "mpl_flag_pickup_plr", "uin_alert_lockon_start"],
            absent: ["zmb_spawn_powerup", "wpn_no_such_alias_snd_bank", "mpl_flag_pickup_plr_x"]);
        var zm = CheckLevel(rig, install, language, T6ModeProfile.Zombies, "zm_transit",
            present: ["zmb_spawn_powerup", "zmb_powerup_grabbed", "zmb_full_ammo", "zmb_insta_kill_loop", "zmb_double_point_loop",
                "vox_plr_0_powerup_insta_0", "vox_plr_0_powerup_insta_2"],
            // _zm_spawner::get_number_variants stops at the first missing variant: player 0's insta-kill grab VO has 3.
            absent: ["mpl_flag_pickup_plr", "zmb_spawn_powerup_99", "vox_plr_0_powerup_insta_3", "vox_no_such_alias_snd_bank_0"]);
        rig.Check(mp.Streamed + zm.Streamed != 0 && mp.Resident + zm.Resident != 0,
            $"the aliases reach both lanes (streamed + 500: {mp.Streamed + zm.Streamed} variants, resident + 250: {mp.Resident + zm.Resident})");
    }

    static (int Streamed, int Resident) CheckLevel(T6HudRig rig, string install, string language, T6ModeProfile profile, string map, string[] present, string[] absent)
    {
        using var database = new XAssetDatabase(install, language, profile);
        using var sound = new T6SndClientLifetime(database, dedicated: 0, noSound: false);
        database.LoadStartupZones();
        if (profile.IsZombies)
            database.LoadZombiesLevelFastFiles(map, "zsurvival");
        else
            database.LoadLevelFastFiles(map);
        var session = sound.Session!;
        var slots = session.Registry.Slots.Take(session.Registry.BankCount).ToArray();
        rig.Check(session.SourceInitialized, $"{map}: the listen host's sound system is initialised (driver globals registered)");
        rig.Check(slots.Length != 0 && slots.All(bank => bank is { SourceState: 7 }),
            $"{map}: DB_WaitForLoadingBanks left every one of the {slots.Length} registered banks READY ({string.Join(" ", session.Banks.Errors)})");

        // The independent derivation's data: each bank's aliases by name and its loaded TOC rows, each streamed lane's .sabs TOC.
        var banks = slots.Select(asset => (Asset: asset!, Bank: T6SndBank.Capture(asset!.Memory, asset.Header, new HashSet<uint>()))).ToArray();
        var streamedTocs = banks.Select(b => b.Bank.Streamed is { } request ? T6SndBank.CaptureExternal(database, request, new HashSet<uint>()).Entries : []).ToArray();

        int streamedHits = 0, residentHits = 0;
        (bool Exists, int Time) Derive(string name)
        {
            T6SndBank.AliasList? list = null;
            for (int b = banks.Length - 1; b >= 0 && list == null; --b)
            {
                var hit = banks[b].Bank.Aliases.FirstOrDefault(l => string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase));
                if (hit != null && (banks[b].Asset.SourceState == 7 || (hit.Variants[0].Flags0 & 0x18000) == 0x10000))
                    list = hit;
            }
            if (list == null)
                return (false, -1);
            int best = -1;
            foreach (var variant in list.Variants.Take(64))
            {
                if (variant.AssetId == 0)
                    return (list.Variants.Count != 0, 0);
                var streamed = streamedTocs.SelectMany(toc => toc).Where(e => e.Id == variant.AssetId).Select(e => (T6SndBank.Entry?)e).FirstOrDefault();
                var loaded = banks.SelectMany(b => b.Bank.InlineEntries).Where(e => e.Id == variant.AssetId && e.Offset != uint.MaxValue)
                    .Select(e => (T6SndBank.Entry?)e).FirstOrDefault();
                static int Length(T6SndBank.Entry e) => (int)(unchecked(e.Frames * 1000u) / T6SndBank.FrameRate(e.RateIndex));
                int time = streamed is { } s ? Length(s) + 500 : loaded is { } l ? Length(l) + 250 : -1;
                streamedHits += streamed.HasValue ? 1 : 0;
                residentHits += !streamed.HasValue && loaded.HasValue ? 1 : 0;
                if (time > best)
                    best = time;
            }
            return (list.Variants.Count != 0, best);
        }

        var saved = rig.Game.SoundAliases;
        rig.Game.SoundAliases = new T6SndProcessAliases(database);
        try
        {
            foreach (string name in present.Concat(absent))
            {
                var (exists, time) = Derive(name);
                rig.CheckEqual(exists, present.Contains(name), $"{map}: '{name}' {(exists ? "is" : "is not")} an alias of the loaded banks (by name)");
                rig.CheckResult(rig.CallFn(0x00849e00, name), $"int:{(exists ? 1 : 0)}", $"{map}: soundexists(\"{name}\")");
                rig.CheckResult(rig.CallFn(0x00849e00, name.ToUpperInvariant()), $"int:{(exists ? 1 : 0)}", $"{map}: soundexists folds case (SND_HashName tolower)");
                rig.CheckResult(rig.CallFn(0x00849e30, name), $"int:{time}", $"{map}: soundgetplaybacktime(\"{name}\") = {time}");
                Console.WriteLine($"  {map}: {name}: soundexists {(exists ? 1 : 0)}, soundgetplaybacktime {time}");
            }
            rig.CheckResult(rig.CallFn(0x00849e00, ""), "int:0", $"{map}: soundexists of the empty name");
            Console.WriteLine($"  {map}: variants found streamed (+ 500) {streamedHits}, resident (+ 250) {residentHits}");
        }
        finally
        {
            rig.Game.SoundAliases = saved;
        }
        return (streamedHits, residentHits);
    }
}
