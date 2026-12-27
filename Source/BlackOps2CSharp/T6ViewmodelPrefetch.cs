using System.Text;
using Ferrite.Managed;

namespace T6.Game;

/// <summary>
/// View model residency before use: the Ferrite form of retail's precache rule.
/// <para>
/// Retail never loads a weapon at equip. CG_RegisterGraphics (t6mp, recovered source part24 004556e0) registers, at cgame
/// init, every registered item (CG_RegisterItems over CS_ITEMS, cg_weapons 004b9810 -> CG_RegisterWeapon 004b85a0) and every
/// server-precached model (configstrings 0x437.., XModelPrecache_FastFile; later changes through CG_ConfigStringModified 00495280),
/// so the hands CG_GetHandViewmodel (004b9390) picks and every gunXModel / attachment model the view DObj composes are resident
/// from map load. The server registers the whole weapon table at level init (G_SetupWeaponDef 0062d2e0 -> BG_LoadWeaponTable
/// 008725a0 with G_RegisterWeapon 0059bc10), and script precacheItem / precacheModel are accepted only while the level
/// initializes (Scr_PrecacheItem 005dbdb0, Scr_PrecacheModel 005dbca0). Afterwards G_GetWeaponForName_Internal (0062d390) only
/// finds registered weapons, so a script can give nothing that is not already resident (Scr_VerifyWeaponIndex 005cddd0:
/// "script may need to call PreCacheItem"), and G_SpawnItem (0059bda0) only spawns registered pickups.
/// </para>
/// <para>
/// Ferrite keeps no zone resident: a view model is a set of skeletal assets loaded on demand, each costing conversion, geometry and
/// GPU material residency, and a hands part is published per (hands model, weapon animation set). Holding all 164 registered mp_raid
/// weapons for every hands model is not affordable, so this policy keeps retail's guarantee -- resident before it can be equipped --
/// for every weapon the local player can equip next, through budgeted Ferrite preload bundles (World.AssetManager), each source in
/// its own preload class, all below the presentation's on-demand requests (AsyncLoadPriority.High):
/// <list type="bullet">
/// <item>held: every weapon in the predicted playerState's heldWeapons (the loadout at spawn, script giveweapon, killstreak
/// grants, pickups), with its held model, both ADS compositions and the alt-mode source; acquired the frame it appears.</item>
/// <item>class loadouts: the primary and secondary of every class the local client can choose (the server's getloadoutweapon
/// composition over this client's CAC), refreshed while the local player can pick a class, so a spawn's weapons are resident
/// before the class is chosen. New hands reach these bundles only once the held weapons are resident: they are the next
/// life's, and must not compete with the loadout that was just granted.</item>
/// <item>world items: the weapon of every ET_ITEM in the client's snapshot (pickups).</item>
/// <item>precached items: every weapon registered outside the weapon table (the script precacheItem set: killstreak, care package
/// and objective weapons a script gives and switches to in one frame). The least likely set, so it starts once the player has
/// spawned (the hands are known) and the held and class bundles are resident, and never competes with the loadout for the
/// loading workers.</item>
/// </list>
/// Hands are part of a view part's identity and the server picks them at spawn (setviewmodel), so before the first spawn the
/// hands-independent parts (gun, attachments) are prefetched and the hands part follows once the playerState names the hands.
/// Bundles are released when their weapon stops being a candidate and all of them at the world boundary (map change), where
/// retail drops the zones; the presentation's own asynchronous request stays the fallback for anything not resident.
/// </para>
/// </summary>
internal sealed class T6ViewmodelPrefetch : IDisposable
{
    internal enum Source { Held, ClassLoadout, WorldItem, PrecachedItem }

    internal readonly record struct PreloadClass(string Name, int Priority, ulong BudgetBytes);

    const ulong MiB = 1UL << 20;
    // Priorities order the sources below the presentation's on-demand request of the equipped weapon (AsyncLoadPriority.High).
    internal static readonly PreloadClass HeldClass = new("t6.viewmodel.held", 90, 768 * MiB);
    internal static readonly PreloadClass ClassLoadoutClass = new("t6.viewmodel.class", 80, 768 * MiB);
    internal static readonly PreloadClass WorldItemClass = new("t6.viewmodel.world", 60, 256 * MiB);
    internal static readonly PreloadClass PrecachedItemClass = new("t6.viewmodel.precached", 40, 512 * MiB);

    internal static PreloadClass ClassOf(Source source) => source switch
    {
        Source.Held => HeldClass,
        Source.ClassLoadout => ClassLoadoutClass,
        Source.WorldItem => WorldItemClass,
        _ => PrecachedItemClass,
    };

    /// <summary>The engine's preload bundles (World.AssetManager), abstracted for the headless policy tests.</summary>
    internal interface ISink
    {
        void DefineClass(PreloadClass preloadClass);
        AssetBundleAdmission Load(ulong bundleId, string preloadClass, IReadOnlyList<string> identities, Action<AssetBundleAck> onLoaded);
        void Release(ulong bundleId);
    }

    /// <summary>World.AssetManager as the sink: one skeletal-mesh bundle per candidate.</summary>
    internal sealed class WorldSink(World world) : ISink
    {
        public void DefineClass(PreloadClass preloadClass) =>
            world.AssetManager.DefinePreloadClass(preloadClass.Name, preloadClass.Priority, preloadClass.BudgetBytes);
        public AssetBundleAdmission Load(ulong bundleId, string preloadClass, IReadOnlyList<string> identities,
            Action<AssetBundleAck> onLoaded) =>
            world.AssetManager.LoadBundle(bundleId, 1, preloadClass, identities.Select(AssetPath.SkeletalMesh), onLoaded).Admission;
        public void Release(ulong bundleId) => world.AssetManager.ReleaseBundle(bundleId);
    }

    /// <summary>A candidate: the composition inputs of one weapon from one source (both ADS compositions are one bundle).</summary>
    internal readonly record struct Candidate(Source Source, uint Weapon, string? Hands, int Model, uint LastAltModeSwitch);

    /// <summary>What the client knows this frame. <see cref="ClassWeapons"/>: the class loadout weapons (null keeps the last
    /// prediction); <see cref="PrecachedItems"/>: the registered weapons outside the weapon table (null until level init ended).</summary>
    internal readonly record struct Inputs(T6PlayerState? Player, string? Hands, IReadOnlyList<uint>? ClassWeapons,
        IReadOnlyList<uint> WorldItems, IReadOnlyList<uint>? PrecachedItems);

    sealed class Bundle(Candidate candidate, ulong id, int parts)
    {
        public readonly Candidate Candidate = candidate;
        public readonly ulong Id = id;
        public readonly int Parts = parts;
        public bool Completed;
    }

    readonly T6ZoneWeaponDefs defs;
    readonly ISink sink;
    readonly Action<string> log;
    readonly Dictionary<Candidate, Bundle> live = [];
    readonly HashSet<Candidate> refused = [];
    readonly HashSet<Candidate> empty = [];
    IReadOnlyList<uint> classWeapons = [];
    IReadOnlyList<uint> precachedItems = [];
    bool precachedStarted;
    string? classHands;
    bool disposed;

    public T6ViewmodelPrefetch(T6ZoneWeaponDefs defs, ISink sink, Action<string> log)
    {
        this.defs = defs;
        this.sink = sink;
        this.log = log;
        foreach (var preloadClass in new[] { HeldClass, ClassLoadoutClass, WorldItemClass, PrecachedItemClass })
            sink.DefineClass(preloadClass);
    }

    /// <summary>The bundles held now (tests and diagnostics).</summary>
    internal IReadOnlyCollection<Candidate> Held => live.Keys;
    /// <summary>The candidates whose class budget refused them (retried after a release in the same class).</summary>
    internal IReadOnlyCollection<Candidate> Refused => refused;

    public void Update(in Inputs inputs)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        // Nothing the policy reads changed since the last call (inputs and bundle completions): skip the per-frame rebuild of
        // the candidate lists and sets. A bundle's completion is the only asynchronous input and bumps completedGeneration.
        ulong fingerprint = Fingerprint(inputs);
        if (hasLastUpdate && fingerprint == lastFingerprint && completedGeneration == lastCompletedGeneration) return;
        hasLastUpdate = true;
        lastFingerprint = fingerprint;
        lastCompletedGeneration = completedGeneration;
        if (inputs.ClassWeapons is { } predicted && !predicted.SequenceEqual(classWeapons))
        {
            classWeapons = predicted;
            log($"view model prefetch: class loadouts ({predicted.Count}): {string.Join(", ", predicted.Select(Name))}.");
        }
        if (inputs.PrecachedItems is { } precached) precachedItems = precached;
        // Tiers: the held weapons first; the class loadouts take new hands and the precached items start only once every held
        // candidate is resident (or refused / without view parts), so the next life never competes with this one's loadout.
        var held = HeldCandidates(inputs);
        bool heldResident = held.All(Settled);
        if (heldResident) classHands = inputs.Hands;
        var classes = classWeapons.Select(weapon => new Candidate(Source.ClassLoadout, weapon, classHands, 0, 0)).ToList();
        precachedStarted |= held.Count != 0 && heldResident && classHands != null && classes.All(Settled);
        var desired = new List<Candidate>();
        var seen = new HashSet<Candidate>();
        void Add(Candidate candidate)
        {
            if ((candidate.Weapon & 0xff) is 0 or 0xff || (candidate.Weapon & 0xff) > (uint)defs.LastParsedWeaponIndex) return;
            if (seen.Add(candidate)) desired.Add(candidate);
        }
        held.ForEach(Add);
        classes.ForEach(Add);
        foreach (uint weapon in inputs.WorldItems) Add(new(Source.WorldItem, weapon, inputs.Hands, 0, 0));
        if (precachedStarted)
            foreach (uint weapon in precachedItems) Add(new(Source.PrecachedItem, weapon, inputs.Hands, 0, 0));
        var wanted = desired.ToHashSet();
        // Release first, so the freed budget admits this frame's new candidates of the same class.
        foreach (var candidate in live.Keys.Where(candidate => !wanted.Contains(candidate)).ToArray())
        {
            sink.Release(live[candidate].Id);
            live.Remove(candidate);
            refused.RemoveWhere(other => other.Source == candidate.Source);
        }
        refused.IntersectWith(wanted);
        foreach (var candidate in desired)
        {
            if (live.ContainsKey(candidate) || refused.Contains(candidate) || empty.Contains(candidate)) continue;
            string[] identities = Identities(candidate);
            if (identities.Length == 0)
            {
                empty.Add(candidate);
                continue;
            }
            ulong id = BundleId(candidate);
            var bundle = new Bundle(candidate, id, identities.Length);
            var admission = sink.Load(id, ClassOf(candidate.Source).Name, identities, ack => Loaded(bundle, ack));
            if (admission == AssetBundleAdmission.Admitted) live.Add(candidate, bundle);
            else
            {
                refused.Add(candidate);
                log($"view model prefetch: {ClassOf(candidate.Source).Name} refused {Name(candidate.Weapon)} ({admission}); " +
                    "it loads when equipped.");
            }
        }
    }

    bool hasLastUpdate;
    ulong lastFingerprint;
    int completedGeneration, lastCompletedGeneration;

    // FNV-1a over every input Update reads: the held weapons (weapon, model), the alt-mode switch source, the hands and the
    // three weapon lists. Allocation free.
    static ulong Fingerprint(in Inputs inputs)
    {
        ulong hash = 0xcbf29ce484222325UL;
        void Mix(ulong value)
        {
            hash ^= value;
            hash *= 0x100000001b3UL;
        }
        void MixList(IReadOnlyList<uint>? list)
        {
            if (list is null) { Mix(0xffffffffffUL); return; }
            Mix((ulong)list.Count);
            for (int i = 0; i < list.Count; ++i) Mix(list[i]);
        }
        Mix(inputs.Hands is null ? 0UL : 1UL);
        if (inputs.Hands is { } hands)
            foreach (char c in hands) Mix(c);
        if (inputs.Player is { } ps)
        {
            Mix(ps.LastWeaponAltModeSwitch);
            foreach (var held in ps.HeldWeapons)
            {
                Mix(held.Weapon);
                Mix((ulong)(uint)held.Model);
            }
        }
        else Mix(0xfffffffffeUL);
        MixList(inputs.ClassWeapons);
        MixList(inputs.WorldItems);
        MixList(inputs.PrecachedItems);
        return hash;
    }

    // A candidate needs no more loading: its bundle completed, the budget refused it, or it has no view parts.
    bool Settled(Candidate candidate) =>
        (live.TryGetValue(candidate, out var bundle) && bundle.Completed) || refused.Contains(candidate) || empty.Contains(candidate) ||
        (candidate.Weapon & 0xff) is 0 or 0xff || (candidate.Weapon & 0xff) > (uint)defs.LastParsedWeaponIndex;

    // The held weapons in slot order, with their held model; an alt mode once per weapon it can be switched to from.
    List<Candidate> HeldCandidates(in Inputs inputs)
    {
        var candidates = new List<Candidate>();
        if (inputs.Player is not { } ps) return candidates;
        foreach (var held in ps.HeldWeapons)
        {
            uint weapon = held.Weapon;
            if ((weapon & 0xff) == 0) continue;
            if (defs.Def(weapon).inventoryType != T6InventoryType.WEAPINVENTORY_ALTMODE)
            {
                candidates.Add(new(Source.Held, weapon, inputs.Hands, held.Model, 0));
                continue;
            }
            // An alt mode shows the attachments of the weapon it is switched to from (lastWeaponAltModeSwitch): the held
            // weapons whose alt chain reaches it, and the current switch source.
            foreach (uint source in AltModeSources(ps, weapon))
                candidates.Add(new(Source.Held, weapon, inputs.Hands, held.Model, source));
        }
        return candidates;
    }

    IEnumerable<uint> AltModeSources(T6PlayerState ps, uint altMode)
    {
        var sources = new List<uint>();
        foreach (var held in ps.HeldWeapons)
        {
            uint weapon = held.Weapon;
            if ((weapon & 0xff) == 0 || weapon == altMode) continue;
            uint next = weapon;
            for (int step = 0; step < 8; ++step)
            {
                next = T6BgWeapons.GetAltWeapon(defs, next);
                if ((next & 0xff) == 0 || next == weapon) break;
                if (next == altMode)
                {
                    sources.Add(weapon);
                    break;
                }
            }
        }
        if ((ps.LastWeaponAltModeSwitch & 0xff) != 0 && !sources.Contains(ps.LastWeaponAltModeSwitch))
            sources.Add(ps.LastWeaponAltModeSwitch);
        if (sources.Count == 0) sources.Add(0);
        return sources;
    }

    /// <summary>The skeletal identities a candidate's view DObj uses, hip and ADS.</summary>
    internal string[] Identities(Candidate candidate)
    {
        var hip = T6WeaponViewParts.Build(defs, new(candidate.Weapon, candidate.Hands, candidate.Model, false, candidate.LastAltModeSwitch));
        var ads = T6WeaponViewParts.Build(defs, new(candidate.Weapon, candidate.Hands, candidate.Model, true, candidate.LastAltModeSwitch));
        return [.. hip.Identities.Concat(ads.Identities).Distinct(StringComparer.Ordinal)];
    }

    void Loaded(Bundle bundle, AssetBundleAck ack)
    {
        if (disposed || !live.TryGetValue(bundle.Candidate, out var current) || !ReferenceEquals(current, bundle)) return;
        bundle.Completed = true;
        ++completedGeneration;
        log($"view model prefetch: {ClassOf(bundle.Candidate.Source).Name} {Name(bundle.Candidate.Weapon)} " +
            $"{(bundle.Candidate.Hands is null ? "without hands" : bundle.Candidate.Hands)}: {ack.Status}, " +
            $"{ack.LoadedCount}/{ack.AssetCount} parts, {ack.ResidentBytes / (double)MiB:F1} MiB.");
    }

    string Name(uint weapon) => defs.Variant(weapon).szInternalName ?? $"weapon {weapon:x}";

    /// <summary>A stable 64-bit bundle id per candidate (FNV-1a over its composition inputs).</summary>
    internal static ulong BundleId(Candidate candidate)
    {
        string key = $"{(int)candidate.Source}|{candidate.Weapon:x8}|{candidate.Hands}|{candidate.Model}|{candidate.LastAltModeSwitch:x8}";
        ulong hash = 0xcbf29ce484222325UL;
        foreach (byte b in Encoding.UTF8.GetBytes(key))
        {
            hash ^= b;
            hash *= 0x100000001b3UL;
        }
        return hash;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        foreach (var bundle in live.Values) sink.Release(bundle.Id);
        live.Clear();
        refused.Clear();
    }
}
