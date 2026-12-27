using System.Buffers.Binary;
using System.Diagnostics;
using System.Numerics;
using System.Text;
using Ferrite.Managed;
using T6.Content.Loader;

namespace T6.Game;

/// <summary>
/// Live client audio playback engine backed by Ferrite's <see cref="WorldAudio"/> subsystem.
/// Resolves BO2 sound aliases, variants, secondary chains, driver globals, and PCM16/FLAC16
/// payloads from <see cref="T6SndDatabaseSession"/> and drives Ferrite's native spatializer
/// (Steam Audio HRTF, world-geometry occlusion/transmission, distance attenuation, reverb presets,
/// mix snapshots, voice categories, and priority stealing).
/// </summary>
internal sealed partial class T6ClientAudioEngine : IDisposable
{
    const int MaxCachedSamples = 512;
    const int MaxExternalImportsPerFrame = 4;
    static readonly long ExternalLoadTimeoutTicks = (long)(Stopwatch.Frequency * 0.25);

    internal sealed class PendingPlayRequest
    {
        public required uint AliasHash;
        public required T6SndBank.Alias Alias;
        public required int Entity;
        public required Vector3 Position;
        public required float VolumeStart;
        public required bool Force2D;
        public required bool FollowEntity;
        public required bool IsUi;
        public required int Depth;
        public required bool ForceLoop;
        public string? CategoryOverride;
        public required int FadeInMs;
        public required int SecondaryId;
        public required long Timestamp;
        public Action<int>? OnStarted;
    }

    internal sealed class CompletedExternalLoad
    {
        public required uint AssetId;
        public required uint AssetType;
        public required long Generation;
        public required T6SndBank.Sample? Sample;
        public required PendingPlayRequest[] Requests;
    }

    internal sealed class ExternalSampleLoader : IDisposable
    {
        const int MaxPendingRequestsPerAsset = 4;
        sealed class InFlight
        {
            public required Task<T6SndBank.Sample?> ReadTask;
            public required Task TrackingTask;
            public required long Generation;
            public readonly List<PendingPlayRequest> Requests = [];
        }

        readonly object loadGate = new();
        readonly Dictionary<uint, InFlight> pendingExternalLoads = [];
        readonly System.Collections.Concurrent.ConcurrentQueue<CompletedExternalLoad> completedQueue = new();
        CancellationTokenSource cts = new();
        long generation;
        bool disposed;

        internal int PendingCount { get { lock (loadGate) return pendingExternalLoads.Count; } }
        internal CancellationToken Token { get { lock (loadGate) return cts.Token; } }

        internal bool TryAttachToPending(uint assetId, PendingPlayRequest request)
        {
            lock (loadGate)
            {
                if (disposed) return true;
                if (!pendingExternalLoads.TryGetValue(assetId, out var inFlight))
                    return false;
                if (inFlight.Requests.Count < MaxPendingRequestsPerAsset)
                    inFlight.Requests.Add(request);
                return true;
            }
        }

        internal bool TryTrack(uint assetId, uint assetType, Task<T6SndBank.Sample?> readTask, PendingPlayRequest request)
        {
            lock (loadGate)
            {
                if (disposed) return false;
                if (pendingExternalLoads.TryGetValue(assetId, out var existing))
                {
                    if (existing.Requests.Count < MaxPendingRequestsPerAsset)
                        existing.Requests.Add(request);
                    return true;
                }
                long gen = generation;
                var inFlight = new InFlight
                {
                    ReadTask = readTask,
                    TrackingTask = Task.CompletedTask,
                    Generation = gen,
                };
                inFlight.Requests.Add(request);
                pendingExternalLoads[assetId] = inFlight;
                inFlight.TrackingTask = readTask.ContinueWith(t =>
                {
                    T6SndBank.Sample? sample = t.IsCompletedSuccessfully ? t.Result : null;
                    PendingPlayRequest[]? snapshot = null;
                    lock (loadGate)
                    {
                        if (pendingExternalLoads.TryGetValue(assetId, out var current) && ReferenceEquals(current, inFlight))
                        {
                            pendingExternalLoads.Remove(assetId);
                            if (!disposed && gen == generation)
                                snapshot = current.Requests.ToArray();
                        }
                    }
                    if (snapshot is not null)
                    {
                        completedQueue.Enqueue(new CompletedExternalLoad
                        {
                            AssetId = assetId,
                            AssetType = assetType,
                            Generation = gen,
                            Sample = sample,
                            Requests = snapshot,
                        });
                    }
                }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            return true;
        }

        internal int DrainCompleted(int maxCount, Action<CompletedExternalLoad> onCompleted)
        {
            int processed = 0;
            while (processed < maxCount && completedQueue.TryDequeue(out var item))
            {
                long currentGen;
                lock (loadGate)
                {
                    if (disposed) return processed;
                    currentGen = generation;
                }
                if (item.Generation != currentGen)
                    continue;
                onCompleted(item);
                ++processed;
            }
            return processed;
        }

        internal void Reset()
        {
            CancellationTokenSource oldCts;
            Task[] tasks;
            lock (loadGate)
            {
                if (disposed) return;
                ++generation;
                oldCts = cts;
                cts = new CancellationTokenSource();
                tasks = pendingExternalLoads.Values.Select(v => v.TrackingTask).ToArray();
                pendingExternalLoads.Clear();
            }
            try { oldCts.Cancel(); } catch { }
            if (tasks.Length > 0)
            {
                try { Task.WhenAll(tasks).GetAwaiter().GetResult(); } catch { }
            }
            while (completedQueue.TryDequeue(out _)) { }
            oldCts.Dispose();
        }

        public void Dispose()
        {
            CancellationTokenSource oldCts;
            Task[] tasks;
            lock (loadGate)
            {
                if (disposed) return;
                disposed = true;
                ++generation;
                oldCts = cts;
                tasks = pendingExternalLoads.Values.Select(v => v.TrackingTask).ToArray();
                pendingExternalLoads.Clear();
            }
            try { oldCts.Cancel(); } catch { }
            if (tasks.Length > 0)
            {
                try { Task.WhenAll(tasks).GetAwaiter().GetResult(); } catch { }
            }
            while (completedQueue.TryDequeue(out _)) { }
            oldCts.Dispose();
        }
    }
    // g_snd.voice lane count (retail 0x44); allocation is SND_FindFreeVoice, see FindFreeVoiceLocked.
    const int RetailVoiceCount = T6SndSpatialPolicy.VoiceCount;
    // DCONSTcg_hudLegacySplitscreenScale (2.0f): the authored distMin/distMax/distReverbMax scale.
    const float RetailDistanceScale = 2f;
    // g_snd.gameState sfx, music, voice, cinematic and master scales (SND_COMMAND_SET_GAME_STATE, read by SND_GetBaseLevel
    // every update): the profile's snd_menu_* values, 1 without a profile. The master is the engine master volume.
    T6SndVoiceMath.VolumeScales gameScales = new(1f, 1f, 1f, 1f, 1f);
    // An engine emitter falloff that stays at 1 (to 1e-6) within any map: the gain carries the retail distance curve.
    static readonly AudioAttenuation NeutralAttenuation = new(0f, 1e9f);
    const int MaxSecondaryDepth = 4;
    const int FrontendMusicEntityNum = 0x80ffe;
    const int UiEntityNum = 0x80fff;
    const int WorldEntityNum = 0x3fe;

    sealed class ActiveVoice
    {
        public required AudioVoice Voice;
        public AudioStream? Stream;
        public required int PlaybackId;
        // NOT RETAIL diagnostic (T6_AUDIO_STOP_TRACE): when the voice started.
        public long StartTick = Environment.TickCount64;
        public required int Slot;
        public required uint AliasHash;
        // Retail g_snd.voice lane (SND_FindFreeVoice) and the alias that occupies it.
        public required int VoiceIndex;
        public required T6SndBank.Alias Alias;
        // Retail SndVoice.globalPriority, refreshed every frame as SND_UpdateVoice does.
        public float GlobalPriority;
        // Played without a source position (force2D): the priority volume is taken at the listener.
        public bool PriorityAtListener;
        public required int Entity;
        public uint Flags0;
        public int GroupIndex;
        public required bool Is3D;
        // Source channels: a voice of more than two takes its gain outside the voice batch.
        public uint Channels;
        public required bool IsUi;
        public required bool IsLoop;
        // SndVoice.looptime (T6SndLoopLifetime): the g_snd.looptime of the voice's start or last continuation.
        public long LoopTime;
        // A loop whose owner keeps its lifetime (the entity loop pump, the emitters, music, the weapon
        // loops): SNDL_UpdateLoopingSounds' general walk and SND_ContinueLoopingSound's general match leave it to that owner.
        // Only the primary voice is held; its secondary chain lives while the held primary does (PrimaryPlaybackId).
        public bool LoopHeld;
        // Started with the port's forced decoder loop (an owner-held loop or its secondary), whatever the alias bit.
        public bool LoopForced;
        // The voice whose SND_PlaySoundAlias played this one as its secondary, else -1.
        public int PrimaryPlaybackId = -1;
        // SndVoice.paused: paused with the game (alias flags0 bit 5) by SND_PauseSounds or at its start.
        public bool Paused;
        public required bool FollowEntity;
        public Vector3 LastPosition;
        public float BaseGain;
        public float CurrentGain;
        public float TargetGain;
        public float GainRatePerSec;
        public bool StopOnFadeZero;
        public float BasePitch;
        public float CurrentPitch;
        public float TargetPitch;
        public float PitchRatePerSec;
        public Action? OnComplete;
        // Retail SndVoice level / pitch state (T6ClientAudioEngine.Ducks.cs): the SND_GetBaseLevel and SND_GetPitch inputs
        // re-evaluated every frame, the fade / script_fade / script_pitch faders, the duck link and the secondary voice.
        public RetailVoiceState Retail = null!;
    }

    sealed class EntityLoopEntry
    {
        public required int Entity;
        public required uint AliasHash;
        public required int PlaybackId;
        public long LastPumpedFrame;
        public bool FadingOut;
    }

    sealed class EmitterEntry
    {
        public required uint AliasHash;
        public required Vector3 Start;
        public required Vector3 End;
        public required bool IsLine;
        public required int Slot;            // the row of g_snd.loopEmitters / lineEmitters (its sound handle)
        public int PlaybackId = -1;          // the voice the row holds while in range, -1 for none
        public float? RangeSq;               // (head distReverbMax * 2)^2 once the alias list resolved
    }

    sealed class CachedSample
    {
        public required AudioSample Sample;
        public required byte EntryLooping;   // the asset bank entry's looping byte (+0x12)
        public long LastUsedTick;
    }

    readonly WorldAudio audio;
    readonly T6SndDatabaseSession session;
    readonly Action<string> log;
    readonly object gate = new();
    readonly Dictionary<uint, CachedSample> sampleCache = [];
    readonly Dictionary<uint, T6SndAliasSelection> aliasSelectors = [];
    readonly Dictionary<int, ActiveVoice> activeVoices = [];
    // Retail g_snd.voice lanes: a lane is busy while it holds a voice or is reserved by a start in progress.
    readonly ActiveVoice?[] voiceLanes = new ActiveVoice?[RetailVoiceCount];
    readonly bool[] voiceLaneReserved = new bool[RetailVoiceCount];
    // Ferrite exposes one listener; it is lane 0 of retail's four, with the single-listener path.
    readonly T6SndSpatialPolicy.Listener[] priorityListeners = new T6SndSpatialPolicy.Listener[4];
    // g_snd.curveMagnitudeIsZero: the decompile has no writer of this array, so it stays zero-initialised.
    static readonly bool[] RetailCurveMagnitudeIsZero = new bool[64];
    readonly Dictionary<int, EntityLoopEntry> entityLoops = [];
    readonly List<EmitterEntry> activeEmitters = [];
    readonly Dictionary<string, AudioCategory> categories = new(StringComparer.OrdinalIgnoreCase);
    readonly AudioVoice[] pauseGroupBuffer = new AudioVoice[64];
    // The sound alias CRT fallback: a stream of the match seed (T6SessionRandom), not an unseeded Random.
    readonly T6SessionRandom.Stream random = new(T6SessionRandom.AudioAlias);
    readonly T6SndAliasSelection.RandomState randomState;
    readonly AudioCapabilities capabilities;
    readonly ExternalSampleLoader externalLoader = new();
    internal bool AsyncExternalLoadingEnabled { get; set; } = true;

    ActiveVoice? frontendMusic;
    string? frontendMusicAlias;
    bool underwaterSnapshotActive;
    float previousAdsFrac = -1f;
    bool shellshockSoundActive;   // cg.shellshockSoundActive
    int nextPlaybackId = 1;
    long voiceLoopTime;   // g_snd.looptime of the general looping-voice walk (T6SndLoopLifetime)
    bool sndPaused;       // g_snd.paused
    int sndPauseTime;     // g_snd.pausetime
    long cacheTick;
    long frameCounter;
    long lastFrameTimestamp;
    int bankAssetsRetired;
    bool disposed;

    internal bool IsAvailable { get; }

    internal T6ClientAudioEngine(WorldAudio audio, T6SndDatabaseSession session, Action<string> log)
    {
        this.audio = audio ?? throw new ArgumentNullException(nameof(audio));
        this.session = session ?? throw new ArgumentNullException(nameof(session));
        this.log = log ?? throw new ArgumentNullException(nameof(log));
        randomState = new(0, () => random.Next(0, 0x8000));
        lastFrameTimestamp = Stopwatch.GetTimestamp();

        var capsResult = audio.GetCapabilities();
        if (!capsResult.Succeeded || (capsResult.Value.Features & AudioFeatures.ResidentImport) == 0)
        {
            log($"T6 audio: Ferrite Engine.Audio unavailable ({capsResult.Status}); playback disabled.");
            return;
        }

        capabilities = capsResult.Value;
        IsAvailable = true;

        if ((capabilities.Features & AudioFeatures.VoiceCategories) != 0)
        {
            foreach (string name in new[] { "effects", "music", "dialogue", "ambient", "ui", "cinematic" })
            {
                var cat = audio.Categories.TryGet(name);
                if (cat.Succeeded)
                    categories[name] = cat.Value;
            }
        }

        session.AttachPlayback(OnBankRetirement);
        log($"T6 audio: initialized on Ferrite Engine.Audio ({capabilities.OutputSampleRate} Hz, features: {capabilities.Features}, categories: {categories.Count}).");
    }

    internal int PlayOneShot(T6ClientAudioContext.OneShot request) =>
        PlayOneShotInternal(request, onComplete: null);

    internal void PlayWithNotify(T6ClientAudioContext.OneShot request, Action onComplete)
    {
        int id = PlayOneShotInternal(request, onComplete);
        if (id < 0)
            onComplete();
    }

    int PlayOneShotInternal(T6ClientAudioContext.OneShot request, Action? onComplete)
    {
        if (!IsAvailable || disposed || request.Alias == 0)
            return -1;
        // Entity 0x80fff is used by both player footsteps (with a real 3D origin; 1P aliases
        // have Flags0&2 == 0 so they play 2D, 3P aliases have Flags0&2 != 0 so they spatialize)
        // and UI one-shots. Never force 2D or isUi here; let the alias's 3D flag decide.
        bool followEntity = request.Entity is >= 0 and < 1024 && request.Entity != WorldEntityNum;
        int fadeInMs = request.FadeMilliseconds > 0 ? request.FadeMilliseconds : 0;
        return PlayAliasHash(request.Alias, request.Entity, request.Position, request.Volume,
            force2D: false, followEntity: followEntity, isUi: false, depth: 0,
            fadeInMs: fadeInMs, onComplete: onComplete);
    }

    internal void PlayRandom(uint aliasHash, Vector3 position)
    {
        if (!IsAvailable || disposed || aliasHash == 0) return;
        PlayAliasHash(aliasHash, WorldEntityNum, position, 1f, force2D: false, followEntity: false, isUi: false, depth: 0);
    }

    // PlayBattleChatter / CheckBattleChatter: T6ClientAudioEngine.BattleChatter.cs (cg_BattleChatters).

    internal int PlayByName(string? aliasName, Vector3? position = null, int entity = WorldEntityNum,
        float volume = 1f, bool force2D = false, bool isUi = false, bool forceLoop = false, int fadeInMs = 0)
    {
        if (!IsAvailable || disposed || string.IsNullOrEmpty(aliasName))
            return -1;
        uint hash = T6SndEmitterCommands.HashName(Encoding.Latin1.GetBytes(aliasName));
        if (hash == 0) return -1;
        bool followEntity = !force2D && !isUi && entity is >= 0 and < 1024 && entity != WorldEntityNum;
        return PlayAliasHash(hash, entity, position ?? Vector3.Zero, volume,
            force2D: force2D || !position.HasValue, followEntity: followEntity, isUi: isUi, depth: 0,
            forceLoop: forceLoop, fadeInMs: fadeInMs);
    }

    internal static bool TryParseLocalSoundAliasHash(string? aliasText, out uint aliasHash)
    {
        if (!string.IsNullOrEmpty(aliasText) &&
            int.TryParse(aliasText, System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out int signedHash))
        {
            aliasHash = unchecked((uint)signedHash);
            return true;
        }
        aliasHash = 0;
        return false;
    }

    internal static int ResolveAnnouncerGroupIndex(T6SndDriverCapture.Driver? driver)
    {
        if (driver is null) return -1;
        // Retail SND_InitAfterGlobals (snd_init_client.cpp:448-452): last matching "grp_announcer" group wins.
        int result = -1;
        for (int i = 0; i < driver.Groups.Count; ++i)
        {
            if (string.Equals(driver.Groups[i].Name, "grp_announcer", StringComparison.OrdinalIgnoreCase))
                result = i;
        }
        return result;
    }

    // Retail LocalSound (t6mp 00496530, source_part84.cpp:1530-1555):
    // CG_PlaySound(localClientNum, cg->nextSnap->ps.clientNum, NULL, 0, false, 1.0f, id).
    internal int PlayLocalSoundHash(int clientEntity, uint aliasHash, float volume = 1f)
    {
        if (!IsAvailable || disposed || aliasHash == 0) return -1;
        return PlayAliasHash(aliasHash, clientEntity, Vector3.Zero, volume,
            force2D: true, followEntity: false, isUi: false, depth: 0);
    }

    // Retail LocalSoundStop (t6mp 004965c0, source_part84.cpp:1562-1595):
    // SND_COMMAND_STOP_ALIAS for (CG_SndEntHandle(lcn, ps.clientNum), id).
    internal void StopLocalSoundHash(int clientEntity, uint aliasHash)
    {
        if (!IsAvailable || disposed || aliasHash == 0) return;
        StopEntitySounds(clientEntity, aliasHash);
    }

    internal void PlayEntitySoundAlias(int entity, byte[]? aliasBytes)
    {
        if (!IsAvailable || disposed || aliasBytes is null || aliasBytes.Length == 0) return;
        uint hash = T6SndEmitterCommands.HashName(aliasBytes);
        if (hash == 0) return;
        PlayAliasHash(hash, entity, Vector3.Zero, 1f, force2D: true, followEntity: false, isUi: false, depth: 0);
    }

    internal void PlayLocalSound(string? aliasName)
    {
        if (string.IsNullOrEmpty(aliasName)) return;
        if (TryParseLocalSoundAliasHash(aliasName, out uint hash))
        {
            PlayLocalSoundHash(0, hash);
            return;
        }
        PlayByName(aliasName, position: null, entity: UiEntityNum, volume: 1f, force2D: true, isUi: true);
    }

    internal void StopLocalSound(string? aliasName)
    {
        if (!IsAvailable || disposed || string.IsNullOrEmpty(aliasName)) return;
        if (TryParseLocalSoundAliasHash(aliasName, out uint hash))
        {
            StopByAliasHash(hash);
            return;
        }
        uint nameHash = T6SndEmitterCommands.HashName(Encoding.Latin1.GetBytes(aliasName));
        if (nameHash == 0) return;
        StopByAliasHash(nameHash);
    }

    internal void PlayUiSound(int localClientNum, byte[]? aliasBytes)
    {
        if (!IsAvailable || disposed || aliasBytes is null || aliasBytes.Length == 0) return;
        uint hash = T6SndEmitterCommands.HashName(aliasBytes);
        if (hash == 0) return;
        PlayAliasHash(hash, UiEntityNum, Vector3.Zero, 1f, force2D: true, followEntity: false, isUi: true, depth: 0);
    }

    internal bool SetFrontendMusic(byte[]? aliasBytes, bool logFailure)
    {
        if (!IsAvailable || disposed) return false;
        string name = aliasBytes is null || aliasBytes.Length == 0
            ? ""
            : Encoding.Latin1.GetString(aliasBytes).TrimEnd('\0');
        lock (gate)
        {
            if (frontendMusic is not null && string.Equals(frontendMusicAlias, name, StringComparison.OrdinalIgnoreCase))
                return true;
            if (frontendMusic is { } previous)
            {
                StopLoopChainLocked(previous.PlaybackId);
                frontendMusic = null;
            }
            frontendMusicAlias = name;
        }
        if (string.IsNullOrEmpty(name)) return true;
        uint hash = T6SndEmitterCommands.HashName(Encoding.Latin1.GetBytes(name));
        if (hash == 0) return false;
        int id = PlayAliasHash(hash, FrontendMusicEntityNum, Vector3.Zero, 1f, force2D: true, followEntity: false,
            isUi: true, depth: 0, forceLoop: true, categoryOverride: "music",
            onStarted: startedId =>
            {
                lock (gate)
                {
                    if (!disposed && string.Equals(frontendMusicAlias, name, StringComparison.OrdinalIgnoreCase) &&
                        activeVoices.TryGetValue(startedId, out var voice))
                    {
                        if (frontendMusic is { } prev && prev.PlaybackId != startedId)
                            StopLoopChainLocked(prev.PlaybackId);
                        frontendMusic = voice;
                    }
                    else if (activeVoices.TryGetValue(startedId, out var stale))
                    {
                        StopLoopChainLocked(stale.PlaybackId);
                    }
                }
            });
        if (id > 0)
        {
            lock (gate)
            {
                if (activeVoices.TryGetValue(id, out var voice))
                    frontendMusic = voice;
            }
            log($"T6 audio: started front-end music '{name}'.");
            return true;
        }
        if (logFailure)
            log($"T6 audio: could not start front-end music '{name}'.");
        return false;
    }

    // The weapon fire sounds (CG_WeaponFireSingle / CG_SndWeaponFire, the autosim and the weapon loops) are
    // T6ClientWeaponSounds.cs, played through T6ClientAudioEngine.WeaponSounds.cs.

    internal void PlayWeaponNotetrack(string notifyName, uint weapon, IT6WeaponDefs defs, XAssetDatabase database)
    {
        if (!IsAvailable || disposed || string.IsNullOrEmpty(notifyName)) return;
        // 1. Direct retail sndnt#<alias> prefix (cg_ents_mp.cpp:1343).
        if (notifyName.StartsWith("sndnt#", StringComparison.OrdinalIgnoreCase))
        {
            string alias = notifyName.Substring(6);
            if (!string.IsNullOrEmpty(alias))
                PlayByName(alias, position: null, entity: UiEntityNum, volume: 1f, force2D: true, isUi: false);
            return;
        }
        // 2. WeaponDef.notetrackSoundMapKeys[0..19] -> notetrackSoundMapValues[0..19].
        if ((weapon & 0xff) == 0 || (weapon & 0xff) >= defs.LastParsedWeaponIndex + 1)
            return;
        var def = defs.Def(weapon);
        if (def.notetrackSoundMapKeys == 0 || def.notetrackSoundMapValues == 0)
            return;
        var memory = database.Memory;
        for (uint i = 0; i < 20; ++i)
        {
            ushort keyId = memory.U16(def.notetrackSoundMapKeys + i * 2);
            if (keyId == 0) continue;
            string? key = database.ScriptString(keyId);
            if (!string.Equals(key, notifyName, StringComparison.OrdinalIgnoreCase))
                continue;
            ushort valId = memory.U16(def.notetrackSoundMapValues + i * 2);
            if (valId == 0) return;
            string? alias = database.ScriptString(valId);
            if (!string.IsNullOrEmpty(alias))
                PlayByName(alias, position: null, entity: UiEntityNum, volume: 1f, force2D: true, isUi: false);
            return;
        }
    }

    internal void PlayWhizby(Vector3 shotStart, Vector3 shotEnd, string? whizbyAlias, string? crackAlias, bool underwater)
    {
        if (!IsAvailable || disposed) return;
        if (!IsFiniteVector(shotStart) || !IsFiniteVector(shotEnd)) return;
        var listenerResult = audio.GetListener();
        if (!listenerResult.Succeeded) return;
        Vector3 listenerPos = listenerResult.Value.Position;
        Vector3 seg = shotEnd - shotStart;
        float lenSq = seg.LengthSquared();
        if (lenSq < 1f) return;
        float t = Math.Clamp(Vector3.Dot(listenerPos - shotStart, seg) / lenSq, 0f, 1f);
        if (t <= 0.01f || t >= 0.99f) return;
        Vector3 closest = shotStart + seg * t;
        float dist = Vector3.Distance(listenerPos, closest);
        const float MaxWhizbyRadius = 240f; // ~6 meters in BO2 inches
        if (dist > MaxWhizbyRadius) return;

        string whiz = !string.IsNullOrEmpty(whizbyAlias)
            ? whizbyAlias
            : (underwater ? T6CgMediaSounds.UnderwaterWhizby : T6CgMediaSounds.BulletWhizby);
        PlayByName(whiz, closest, WorldEntityNum, 1f, force2D: false, isUi: false);
        if (!string.IsNullOrEmpty(crackAlias))
            PlayByName(crackAlias, closest, WorldEntityNum, 1f, force2D: false, isUi: false);
    }

    internal void PumpEntityLoop(int entity, uint aliasHash, Vector3 position, short fadeMs)
    {
        if (!IsAvailable || disposed || aliasHash == 0) return;
        long frame = frameCounter;
        lock (gate)
        {
            if (entityLoops.TryGetValue(entity, out var existing))
            {
                if (existing.AliasHash == aliasHash && activeVoices.TryGetValue(existing.PlaybackId, out var voice))
                {
                    existing.LastPumpedFrame = frame;
                    MoveVoiceLocked(voice, position);
                    if (fadeMs < 0 && !existing.FadingOut)
                    {
                        existing.FadingOut = true;
                        FadeLoopChainLocked(existing.PlaybackId, -fadeMs);
                    }
                    return;
                }
                // The previous loop alias is no longer requested: it ends as an uncontinued loop.
                ReleaseLoopLocked(existing.PlaybackId);
                entityLoops.Remove(entity);
            }
            // SNDL_PlayLoops -> SND_PlaySoundAlias -> SND_ContinueLoopingSound: the loop sound continues the voice of this
            // looping alias already on the entity, e.g. the one playloopsound's CG_PlaySoundWithHandle started this frame,
            // which the pump now owns (a second voice would never be stopped).
            foreach (var voice in activeVoices.Values)
            {
                if (voice.LoopHeld || voice.AliasHash != aliasHash || voice.Entity != entity ||
                    !T6SndLoopLifetime.IsLoopingAlias(voice.Flags0)) continue;
                voice.LoopHeld = true;   // its secondary chain follows it (UpdateLoopingSoundsLocked)
                var adopted = new EntityLoopEntry { Entity = entity, AliasHash = aliasHash, PlaybackId = voice.PlaybackId, LastPumpedFrame = frame };
                entityLoops[entity] = adopted;
                if (fadeMs < 0)
                {
                    adopted.FadingOut = true;
                    FadeLoopChainLocked(voice.PlaybackId, -fadeMs);
                }
                else
                    ContinueLoopingVoiceLocked(voice, position, fadeMs);
                return;
            }
        }

        if (fadeMs < 0) return;
        int id = PlayAliasHash(aliasHash, entity, position, 1f, force2D: false, followEntity: true, isUi: false,
            depth: 0, forceLoop: true, fadeInMs: fadeMs,
            onStarted: startedId =>
            {
                lock (gate)
                {
                    if (!disposed && !entityLoops.ContainsKey(entity) && frameCounter - frame <= 15 &&
                        activeVoices.ContainsKey(startedId))
                    {
                        entityLoops[entity] = new EntityLoopEntry
                        {
                            Entity = entity,
                            AliasHash = aliasHash,
                            PlaybackId = startedId,
                            LastPumpedFrame = frameCounter,
                        };
                    }
                    else
                    {
                        ReleaseLoopLocked(startedId);
                    }
                }
            });
        if (id > 0)
        {
            lock (gate)
            {
                entityLoops[entity] = new EntityLoopEntry
                {
                    Entity = entity,
                    AliasHash = aliasHash,
                    PlaybackId = id,
                    LastPumpedFrame = frame,
                };
            }
        }
    }

    // The end of an entity loop sound (stoploopsound, EV_SLIDE_STOP, a finished stopping fade). Retail only changes what the
    // entity pumps: without a fade the loop is no longer requested and SNDL_UpdateLoopingSounds fades it over the alias
    // fadeOut next sound frame; with one, CG_PlaySound(loopSoundId, -ms) reaches SND_PlaySoundAlias, which continues the
    // looping voice of that alias on the entity with the negative fade (SND_ContinueLoopingSound_Internal) and starts
    // nothing. No other sound on the entity is touched.
    internal void StopEntityLoop(int entity, uint aliasHash, short fadeMs)
    {
        if (!IsAvailable || disposed) return;
        int ms = Math.Abs((int)fadeMs);
        lock (gate)
        {
            if (entityLoops.TryGetValue(entity, out var loop) && (aliasHash == 0 || loop.AliasHash == aliasHash))
            {
                if (ms <= 0 || !activeVoices.ContainsKey(loop.PlaybackId))
                {
                    ReleaseLoopLocked(loop.PlaybackId);
                    entityLoops.Remove(entity);
                }
                else
                {
                    loop.FadingOut = true;
                    FadeLoopChainLocked(loop.PlaybackId, ms);
                }
                return;
            }
            if (ms <= 0 || aliasHash == 0) return;
            foreach (var voice in activeVoices.Values.ToArray())
                if (!voice.LoopHeld && voice.AliasHash == aliasHash && voice.Entity == entity &&
                    T6SndLoopLifetime.IsLoopingAlias(voice.Flags0))
                    FadeLoopChainLocked(voice.PlaybackId, ms);
        }
    }

    // An owner stops requesting its held loop: the voice becomes an uncontinued loop, which the next SNDL_UpdateLoopingSounds
    // fades over its alias fadeOut (or stops), with its secondary chain.
    // SND_UpdateVoice's 3D branch runs for every voice whose alias has flags0 bit 1 (snd.cpp 2397), whatever its asset's
    // channel count: Snd_Pan3d pans it from its position and a stereo asset is fixed up (SND_FixupStereoPan, snd.cpp
    // 2523-2526); distanceAttenuation comes from its position too. A request played without a position (force2D) is not.
    static bool Positional(ActiveVoice voice) => !voice.PriorityAtListener && (voice.Alias.Flags0 & 2) != 0;

    // The voice's sound position moves (its entity, a loop pump, a line emitter's nearest point). An engine emitter voice
    // (mono, Is3D) is moved in the engine; any positional voice keeps the position its distance attenuation reads.
    void MoveVoiceLocked(ActiveVoice voice, Vector3 position)
    {
        if (!IsFiniteVector(position) || Vector3.DistanceSquared(position, voice.LastPosition) <= 0.01f) return;
        if (voice.Is3D)
        {
            if (voice.Voice.SetPosition(position) == AudioStatus.Success)
                voice.LastPosition = position;
        }
        else if (Positional(voice))
            voice.LastPosition = position;
    }

    void ReleaseLoopLocked(int playbackId)
    {
        if (!activeVoices.TryGetValue(playbackId, out var voice)) return;
        voice.LoopHeld = false;
        voice.LoopTime = voiceLoopTime - 1;
    }

    static bool PausesWithGame(uint flags0) => T6SndLoopLifetime.PausesWithGame(flags0);

    // SND_PauseSounds (007c2230) / SND_UnpauseSounds (007c22c0) on a g_snd.paused change.
    void SetSoundPausedLocked(bool paused)
    {
        if (paused == sndPaused) return;
        bool useGroup = Has(AudioFeatures.SyncGroups);
        int groupCount = 0;
        if (paused)
        {
            foreach (var voice in activeVoices.Values)
            {
                if (!PausesWithGame(voice.Flags0) || voice.Paused) continue;
                voice.Paused = true;
                if (voice.Voice.IsDisposed) continue;
                if (useGroup)
                {
                    pauseGroupBuffer[groupCount++] = voice.Voice;
                    if (groupCount == pauseGroupBuffer.Length)
                        FlushPauseGroupLocked(ref groupCount, paused: true);
                }
                else
                    voice.Voice.Pause();
            }
            if (groupCount > 0)
                FlushPauseGroupLocked(ref groupCount, paused: true);
            sndPauseTime = sndTime;
        }
        else
        {
            int pausedMs = unchecked(sndTime - sndPauseTime);
            foreach (var voice in activeVoices.Values)
            {
                if (!voice.Paused) continue;
                voice.Paused = false;
                voice.Retail.StartTime = unchecked(voice.Retail.StartTime + pausedMs);
                if (voice.Voice.IsDisposed) continue;
                if (useGroup)
                {
                    pauseGroupBuffer[groupCount++] = voice.Voice;
                    if (groupCount == pauseGroupBuffer.Length)
                        FlushPauseGroupLocked(ref groupCount, paused: false);
                }
                else
                    voice.Voice.Resume();
            }
            if (groupCount > 0)
                FlushPauseGroupLocked(ref groupCount, paused: false);
            // The in-use ducks that do not update while paused move their start and end times by the pause.
            foreach (var duck in ducks.Slots)
                if (duck.InUse != 0 && duck.Duck is { UpdateWhilePaused: 0 })
                {
                    duck.StartTime = T6SndLoopLifetime.ShiftDuckTime(duck.StartTime, pausedMs);
                    duck.EndTime = T6SndLoopLifetime.ShiftDuckTime(duck.EndTime, pausedMs);
                }
            sndPauseTime = 0;
        }
        sndPaused = paused;
    }

    void FlushPauseGroupLocked(ref int count, bool paused)
    {
        var span = pauseGroupBuffer.AsSpan(0, count);
        var status = audio.PauseGroup(span, paused);
        if (status != AudioStatus.Success)
        {
            foreach (var v in span)
                if (!v.IsDisposed)
                    _ = paused ? v.Pause() : v.Resume();
        }
        Array.Clear(pauseGroupBuffer, 0, count);
        count = 0;
    }

    // An owner-held loop ends with its secondary chain (RetailVoiceState.SecondaryPlaybackId): retail's owner requests the
    // primary every frame and SND_PlaySoundAlias requests the secondary with it, so when the owner stops asking both end.
    void StopLoopChainLocked(int playbackId)
    {
        foreach (var voice in LoopChainLocked(playbackId).ToArray())
            StopVoiceLocked(voice, invokeComplete: false);
    }

    void FadeLoopChainLocked(int playbackId, int fadeOutMs)
    {
        foreach (var voice in LoopChainLocked(playbackId).ToArray())
            ApplyFadeOutLocked(voice, fadeOutMs);
    }

    internal void SetEntityLoopState(int entity, uint aliasHash, float attenuation, float pitch, float attenRate, float pitchRate)
    {
        if (!IsAvailable || disposed) return;
        float clampedAtten = float.IsFinite(attenuation) ? Math.Clamp(attenuation, 0f, 4f) : 1f;
        float clampedPitch = float.IsFinite(pitch) && pitch > 0.01f ? Math.Clamp(pitch, 0.05f, 4f) : 1f;
        lock (gate)
        {
            foreach (var v in activeVoices.Values)
            {
                if (v.Entity != entity) continue;
                if (aliasHash != 0 && v.AliasHash != aliasHash) continue;
                float targetGain = v.BaseGain * clampedAtten;
                float targetPitch = v.BasePitch * clampedPitch;
                if (attenRate > 0f && float.IsFinite(attenRate))
                {
                    v.TargetGain = targetGain;
                    v.GainRatePerSec = attenRate * v.BaseGain;
                }
                else
                {
                    v.CurrentGain = v.TargetGain = targetGain;
                    v.GainRatePerSec = 0f;
                    ApplyRetailLevelLocked(v);
                }
                if (pitchRate > 0f && float.IsFinite(pitchRate))
                {
                    v.TargetPitch = targetPitch;
                    v.PitchRatePerSec = pitchRate;
                }
                else
                {
                    v.CurrentPitch = v.TargetPitch = targetPitch;
                    v.PitchRatePerSec = 0f;
                    ApplyRetailLevelLocked(v);
                }
            }
        }
    }

    // SetReverb / DeactivateReverb: the env-effect priority slots, T6ClientAudioEngine.Mix.cs.

    // ===== CScr_SetGroupSnapshot (server 0047c310, source_part37.cpp 2855) =====
    // A "snapshot" is a sound duck: SND_SetDuck(SND_DUCK_CATEGORY_SCRIPT, name, 1.0) (an empty name is "default").
    internal void SetGroupSnapshot(string snapshotName) => SetDuck(T6SndDuckCategory.Script, snapshotName, 1f);

    internal void StopEntitySounds(int entity, uint aliasHash = 0)
    {
        if (!IsAvailable || disposed) return;
        lock (gate)
            StopEntitySoundsLocked(entity, aliasHash);
    }

    void StopEntitySoundsLocked(int entity, uint aliasHash)
    {
        var toStop = activeVoices.Values
            .Where(v => v.Entity == entity && (aliasHash == 0 || v.AliasHash == aliasHash))
            .ToArray();
        foreach (var v in toStop)
            StopVoiceLocked(v, invokeComplete: false);
        if (entityLoops.TryGetValue(entity, out var loop) && (aliasHash == 0 || loop.AliasHash == aliasHash))
            entityLoops.Remove(entity);
    }

    internal void StopByAliasHash(uint aliasHash)
    {
        if (!IsAvailable || disposed || aliasHash == 0) return;
        lock (gate)
        {
            var toStop = activeVoices.Values.Where(v => v.AliasHash == aliasHash).ToArray();
            foreach (var v in toStop)
                StopVoiceLocked(v, invokeComplete: false);
        }
    }

    internal void ResetGameSounds()
    {
        if (!IsAvailable || disposed) return;
        externalLoader.Reset();
        lock (gate)
        {
            var nonUi = activeVoices.Values.Where(v => !v.IsUi).ToArray();
            foreach (var v in nonUi)
                StopVoiceLocked(v, invokeComplete: false);
            entityLoops.Clear();
            activeEmitters.Clear();
        }
        ClearBattleChatters();
        previousAdsFrac = -1f;
        shellshockSoundActive = false;
        SetSnapshot(ref underwaterSnapshotActive, "underwater", false);
        ResetDucksForGameReset();
        ResetMixForGameReset();
    }

    internal void UpdateFrame(T6PlayerState? ps, Func<int, Vector3?>? entityPose = null,
        IT6WeaponDefs? weaponDefs = null, ShellShockClock? shellshock = null, float gameTimescale = 1f, bool gamePaused = false,
        bool matureContent = true, T6SndVoiceMath.VolumeScales? volumeScales = null)
    {
        if (!IsAvailable || disposed) return;
        ReleaseRetiredBankAssets();
        DrainCompletedExternalLoads();
        // SND_COMMAND_SET_GAME_STATE's isMature (GamerProfile isMatureContentEnabled, 1 until the profile changes it).
        session.SetGameStateContext(matureContent);
        lock (gate) gameScales = volumeScales ?? new(1f, 1f, 1f, 1f, 1f);
        // CG_DrawActiveFrame's tail (cg_view_mp.cpp:589), then SND_Update's g_snd.timescale filter (snd.cpp:2759-2762) with
        // SND_COMMAND_SET_GAME_STATE's timescale (Com_GetTimescaleForSnd, the caller's com_codeTimeScale).
        CheckBattleChatter();
        session.UpdateTimescale(gameTimescale);
        // SND_Update (snd.cpp:2847-2863): g_snd.paused follows SND_COMMAND_SET_GAME_STATE's is_paused (cl_scrn_client.cpp:593:
        // Demo_IsTimeStopped, or cl_paused in a zombies session); a change pauses or unpauses the voices.
        lock (gate) SetSoundPausedLocked(gamePaused);

        long now = Stopwatch.GetTimestamp();
        float dt = (float)Math.Clamp((now - lastFrameTimestamp) / (double)Stopwatch.Frequency, 0.0, 0.1);
        lastFrameTimestamp = now;
        long currentFrame = ++frameCounter;

        // 1. Drain CSC sound emitter commands (PlayLoop, StopLoop, PlayLine, StopLine).
        DrainEmitters();

        // 2. ADS raise / lower sounds (CG_CheckADSRaiseAndLower, cg_sound.cpp:12).
        if (ps is not null && weaponDefs is not null && (ps.WeaponData & 0xff) != 0 &&
            (ps.WeaponData & 0xff) < weaponDefs.LastParsedWeaponIndex + 1)
        {
            float frac = ps.FWeaponPosFrac;
            if (previousAdsFrac >= 0f)
            {
                var def = weaponDefs.Def(ps.WeaponData);
                if (previousAdsFrac == 0f && frac > 0f && !string.IsNullOrEmpty(def.adsRaiseSoundPlayer))
                    PlayByName(def.adsRaiseSoundPlayer, position: null, entity: ps.ClientNum, volume: 1f, force2D: true, isUi: false);
                else if (previousAdsFrac >= 1f && frac < 1f && !string.IsNullOrEmpty(def.adsLowerSoundPlayer))
                    PlayByName(def.adsLowerSoundPlayer, position: null, entity: ps.ClientNum, volume: 1f, force2D: true, isUi: false);
            }
            previousAdsFrac = frac;
        }
        else if (ps is null)
        {
            previousAdsFrac = -1f;
        }

        // 3. Shellshock loop & end sounds (cg_shellshock.cpp UpdateShellShockSound / EndShellShockSound).
        UpdateShellShockSound(ps, shellshock);

        // 4. Apply the Ferrite underwater mix snapshot driven by player state. Shellshock deafening is the SHELLSHOCK duck
        // (SetShellshockDuck); the client ducks of CG_SoundUpdateListeners / CG_UpdatePerkSounds are set here, before
        // SND_Update's SND_DuckUpdate below.
        if ((capabilities.Features & AudioFeatures.MixSnapshots) != 0)
        {
            bool underwater = ps is { Waterlevel: >= 3 };
            SetSnapshot(ref underwaterSnapshotActive, "underwater", underwater);
        }
        if (ps is not null)
            UpdateGameDucks(ps, weaponDefs);

        // 5. The room reverb: retail has no native ambient-room reverb; the room reaches the mix through the client script's
        // setreverb (the env-effect slots, T6ClientAudioEngine.Mix.cs), whose radverb row is resolved here.

        // 6. SNDL_UpdateStaticSounds: request every loop / line emitter in range (start or restart its voice, follow the line).
        UpdateStaticSounds();

        // 7. Prune stale entity loops, completed voices, ramp fades/pitches, and update moving 3D emitters.
        List<Action>? completions = null;
        // Resolved outside the gate: the sound session takes its own lock.
        var priorityDriver = session.ResolveDriverGlobals();
        var radverb = session.ResolveRadverb(ReverbIdForFrame());
        lock (gate)
        {
            // SND_Update (snd.cpp 2888): SND_DuckUpdate, then every voice's SND_UpdateVoice with the clamped dt. The mix
            // parameters (SD_GetMixParam) and the env effects come first; the voices' stages go out in one batch at the end.
            DuckFrameLocked(ListenerPositionLocked(), priorityDriver);
            mixFrameOpen = true;
            try
            {
            UpdateMixLocked(priorityDriver, ps is not null, radverb);
            float voiceDt = VoiceDtLocked();
            if (entityLoops.Count > 0)
            {
                var staleLoops = entityLoops.Values
                    .Where(l => (currentFrame - l.LastPumpedFrame > 2 && !l.FadingOut) || !activeVoices.ContainsKey(l.PlaybackId))
                    .ToArray();
                // Nobody pumps the loop any more (loopSoundId cleared, entity gone): SNDL_UpdateLoopingSounds ends it. An entry
                // whose voice already ended (a finished fade-out) is dropped, so a later stop or pump does not act on a dead voice.
                foreach (var stale in staleLoops)
                {
                    ReleaseLoopLocked(stale.PlaybackId);
                    entityLoops.Remove(stale.Entity);
                }
            }
            EnsureWeaponLoopFrameLocked();
            UpdateLoopingSoundsLocked(ref completions);

            if (activeVoices.Count == 0)
            {
                if (completions == null) return;
                goto RunCompletions;
            }
            List<ActiveVoice>? finished = null;
            Vector3? priorityListener = ListenerPositionLocked();
            foreach (var entry in activeVoices.Values)
            {
                if (entry.Voice.IsDisposed)
                {
                    (finished ??= []).Add(entry);
                    continue;
                }
                var progress = entry.Voice.GetProgress();
                if (!progress.Succeeded || !progress.Value.Active)
                {
                    (finished ??= []).Add(entry);
                    continue;
                }
                if (entry.Slot >= 0 && progress.Value.OutputSampleRate > 0)
                {
                    int playedMs = (int)Math.Min(int.MaxValue,
                        progress.Value.RenderedOutputFrames * 1000UL / progress.Value.OutputSampleRate);
                    session.Playbacks.PublishPlayedMs(entry.Slot, playedMs);
                }
                if (entry.GainRatePerSec > 0f && dt > 0f)
                {
                    float delta = entry.GainRatePerSec * dt;
                    if (entry.CurrentGain < entry.TargetGain)
                        entry.CurrentGain = MathF.Min(entry.TargetGain, entry.CurrentGain + delta);
                    else
                        entry.CurrentGain = MathF.Max(entry.TargetGain, entry.CurrentGain - delta);
                    if (MathF.Abs(entry.CurrentGain - entry.TargetGain) < 0.0001f)
                    {
                        entry.CurrentGain = entry.TargetGain;
                        entry.GainRatePerSec = 0f;
                    }
                    if (entry.StopOnFadeZero && entry.CurrentGain <= 0.0001f)
                    {
                        (finished ??= []).Add(entry);
                        continue;
                    }
                }
                if (entry.PitchRatePerSec > 0f && dt > 0f)
                {
                    float delta = entry.PitchRatePerSec * dt;
                    if (entry.CurrentPitch < entry.TargetPitch)
                        entry.CurrentPitch = MathF.Min(entry.TargetPitch, entry.CurrentPitch + delta);
                    else
                        entry.CurrentPitch = MathF.Max(entry.TargetPitch, entry.CurrentPitch - delta);
                    if (MathF.Abs(entry.CurrentPitch - entry.TargetPitch) < 0.0001f)
                    {
                        entry.CurrentPitch = entry.TargetPitch;
                        entry.PitchRatePerSec = 0f;
                    }
                }
                if (entry.FollowEntity && entityPose != null && entityPose(entry.Entity) is { } nextPos)
                    MoveVoiceLocked(entry, nextPos);
                if (UpdateVoiceRetailLocked(entry, voiceDt))
                {
                    (finished ??= []).Add(entry);
                    continue;
                }
                UpdateGlobalPriorityLocked(entry, priorityListener, priorityDriver);
            }
            if (finished != null)
            {
                foreach (var entry in finished)
                {
                    if (entry.OnComplete is { } cb)
                        (completions ??= []).Add(cb);
                    StopVoiceLocked(entry, invokeComplete: false);
                }
            }
            GatherOcclusionLocked();
            }
            finally
            {
                FlushVoiceUpdatesLocked();
                mixFrameOpen = false;
            }
        }
        // SND_LosOcclusionUpdate's traces for this frame's phase, outside the gate; applied on the next sound frame.
        TraceOcclusion();

    RunCompletions:
        if (completions != null)
        {
            foreach (var cb in completions)
                cb();
        }
    }

    void DrainEmitters()
    {
        var queue = session.Emitters;
        while (queue.TryTake(out var cmd))
        {
            switch (cmd.Type)
            {
                case T6SndEmitterCommands.Kind.PlayLoop:
                    StartEmitter(cmd.Alias, cmd.First, cmd.First, isLine: false);
                    break;
                case T6SndEmitterCommands.Kind.StopLoop:
                    StopEmitter(cmd.Alias, cmd.First, cmd.First, isLine: false);
                    break;
                case T6SndEmitterCommands.Kind.PlayLine:
                    StartEmitter(cmd.Alias, cmd.First, cmd.Second, isLine: true);
                    break;
                case T6SndEmitterCommands.Kind.StopLine:
                    StopEmitter(cmd.Alias, cmd.First, cmd.Second, isLine: true);
                    break;
            }
        }
    }

    // g_snd.loopEmitters[384] / g_snd.lineEmitters[128] (SNDL_PlayLoopAt snd_local.cpp:361, SNDL_PlayLineAt): an emitter is
    // a table row, not a voice. SNDL_UpdateStaticSounds (007ca9a0) requests every row's sound each frame on its own handle.
    const int MaxLoopEmitters = 0x180, MaxLineEmitters = 0x80;

    // SNDL_PlayLoopAt / SNDL_PlayLineAt: a row for the alias at the origin (or segment); a request for a row that already
    // exists adds nothing; a full table adds nothing.
    void StartEmitter(uint aliasHash, Vector3 start, Vector3 end, bool isLine)
    {
        if (aliasHash == 0 || !IsFiniteVector(start) || (isLine && !IsFiniteVector(end)))
            return;
        lock (gate)
        {
            foreach (var existing in activeEmitters)
            {
                if (existing.AliasHash == aliasHash && existing.IsLine == isLine &&
                    Vector3.DistanceSquared(existing.Start, start) < 1f &&
                    (!isLine || Vector3.DistanceSquared(existing.End, end) < 1f))
                    return;
            }
            int capacity = isLine ? MaxLineEmitters : MaxLoopEmitters;
            Span<bool> used = stackalloc bool[capacity];
            foreach (var e in activeEmitters)
                if (e.IsLine == isLine) used[e.Slot] = true;
            int slot = used.IndexOf(false);
            if (slot < 0)
            {
                ReportMixOnce(isLine ? "emitters:line" : "emitters:loop", $"T6 audio: the {(isLine ? "line" : "loop")} emitter " +
                    $"table is full ({capacity}); further emitters are not added.");
                return;
            }
            activeEmitters.Add(new EmitterEntry { AliasHash = aliasHash, Start = start, End = end, IsLine = isLine, Slot = slot });
        }
    }

    // SNDL_StopLoopAt / SNDL_StopLineAt: the row goes; its voice is no longer requested and fades out (500 ms, as the
    // retail stop's continue with a negative fade).
    void StopEmitter(uint aliasHash, Vector3 start, Vector3 end, bool isLine)
    {
        lock (gate)
        {
            for (int i = activeEmitters.Count - 1; i >= 0; --i)
            {
                var entry = activeEmitters[i];
                if (entry.AliasHash != aliasHash || entry.IsLine != isLine) continue;
                if (Vector3.DistanceSquared(entry.Start, start) >= 4f) continue;
                if (isLine && Vector3.DistanceSquared(entry.End, end) >= 4f) continue;
                if (entry.PlaybackId > 0 && activeVoices.ContainsKey(entry.PlaybackId))
                {
                    FadeLoopChainLocked(entry.PlaybackId, 500);
                    ReleaseLoopLocked(entry.PlaybackId);
                }
                activeEmitters.RemoveAt(i);
            }
        }
    }

    // ===== 007ca9a0: SNDL_UpdateStaticSounds =====
    // Every row, every sound frame: the sound handle is 0x80000 | (row - 0x82) & 0xfff for a line, (row - 0x202) & 0xfff
    // for a loop; the origin is the loop's, or the point of the line segment nearest the listener. The row's alias list is
    // resolved once (its head's distReverbMax * 2, squared, is the range); the request of that first frame fades in over
    // 500 ms. Within range the sound is requested (SND_PlaySoundAlias continues the looping voice of the handle, or starts
    // one: a voice that was stolen or stopped comes back); out of range it is not, and SNDL_UpdateLoopingSounds lets its
    // voice expire. Here the row holds its voice while in range and releases it to the loop walk when it leaves the range.
    // NOT RETAIL: a row whose alias list does not resolve yet is kept and retried (retail clears it once g_snd.init).
    void UpdateStaticSounds()
    {
        Vector3? listener = audio.GetListener() is { Succeeded: true } l ? l.Value.Position : null;
        List<(EmitterEntry Entry, Vector3 Origin, int FadeMs)>? starts = null;
        lock (gate)
        {
            foreach (var emitter in activeEmitters)
            {
                bool first = false;
                if (emitter.RangeSq is null)
                {
                    var list = session.ResolveAliasList(emitter.AliasHash);
                    if (list is null || list.Variants.Count == 0) continue;
                    var head = list.Variants[0];
                    float reverbMax = head.Parameters.Length == 44
                        ? BinaryPrimitives.ReadUInt16LittleEndian(head.Parameters.Span.Slice(20, 2)) * RetailDistanceScale : 0f;
                    emitter.RangeSq = reverbMax * reverbMax;
                    first = true;
                }
                if (listener is not { } at) continue;
                Vector3 origin = emitter.IsLine ? ClosestPointOnSegment(emitter.Start, emitter.End, at) : emitter.Start;
                bool alive = emitter.PlaybackId > 0 && activeVoices.ContainsKey(emitter.PlaybackId);
                if (Vector3.DistanceSquared(origin, at) <= emitter.RangeSq)
                {
                    if (alive)
                    {
                        if (activeVoices.TryGetValue(emitter.PlaybackId, out var voice))
                            MoveVoiceLocked(voice, origin);
                        continue;
                    }
                    (starts ??= []).Add((emitter, origin, first ? 500 : 0));
                }
                else if (alive)
                {
                    ReleaseLoopLocked(emitter.PlaybackId);
                    emitter.PlaybackId = -1;
                }
            }
        }
        if (starts is null) return;
        foreach (var (entry, origin, fadeMs) in starts)
        {
            int handle = 0x80000 | ((entry.IsLine ? entry.Slot - 0x82 : entry.Slot - 0x202) & 0xfff);
            int id = PlayAliasHash(entry.AliasHash, handle, origin, 1f, force2D: false, followEntity: false,
                isUi: false, depth: 0, forceLoop: true, categoryOverride: "ambient", fadeInMs: fadeMs,
                onStarted: startedId =>
                {
                    lock (gate)
                    {
                        if (!disposed && activeEmitters.Contains(entry) &&
                            (entry.PlaybackId <= 0 || !activeVoices.ContainsKey(entry.PlaybackId)))
                        {
                            entry.PlaybackId = startedId;
                        }
                        else
                        {
                            ReleaseLoopLocked(startedId);
                        }
                    }
                });
            lock (gate)
            {
                if (id > 0 && !activeEmitters.Contains(entry))
                {
                    // Stopped while it started: the new voice is not requested.
                    ReleaseLoopLocked(id);
                    continue;
                }
                entry.PlaybackId = id;
            }
        }
    }

    // The cgame shellshock clock of a frame: cg.time and cg.shellshock start / duration / parms (CG_DrawActiveFrame's
    // CG_UpdateShellShock inputs, T6ClientWeaponMotion.ShellShock).
    internal readonly record struct ShellShockClock(int Time, int Start, int Duration, byte[]? Parameters);

    // ===== 004987f0 CG_UpdateShellShock's sound half: UpdateShellShockSound 00498280 (source_part131.cpp 117-210) =====
    // The loop is requested every frame while the shock is active (time < fadeInTime, or modEndDelay - time + duration > 0),
    // so it is a plain looping alias the general SNDL_UpdateLoopingSounds walk ends once nobody requests it. When the window
    // closes it is played once more with -fadeOutTime and the end alias plays. Without a shock (start 0 or a negative time)
    // EndShellShock runs: the SHELLSHOCK duck returns to default. shellshock_parms_t.sound (ghidra_types.h 90920) is at
    // +0x20: affect +0x20, loop +0x21, end +0xa1, fadeInTime +0x124, fadeOutTime +0x128, modEndDelay +0x174,
    // snapshot +0x180.
    void UpdateShellShockSound(T6PlayerState? ps, ShellShockClock? clock)
    {
        int time = clock is { } c ? unchecked(c.Time - c.Start) : -1;
        byte[]? parms = clock?.Parameters;
        if (ps is null || clock is not { Start: not 0 } || time < 0 || parms is not { Length: >= 0x1c0 })
        {
            // EndShellShock -> EndShellShockSound (004981a0): the duck only; the loop is no longer requested.
            SetShellshockDuck(null);
            shellshockSoundActive = false;
            return;
        }
        if (parms[0x20] == 0) return;   // sound.affect false: only the env-effect deactivation (not ported)
        int fadeInTime = BinaryPrimitives.ReadInt32LittleEndian(parms.AsSpan(0x124, 4));
        int fadeOutTime = BinaryPrimitives.ReadInt32LittleEndian(parms.AsSpan(0x128, 4));
        int modEndDelay = BinaryPrimitives.ReadInt32LittleEndian(parms.AsSpan(0x174, 4));
        int remaining = unchecked(modEndDelay - time + fadeOutTime + clock.Value.Duration);
        bool active = false;
        if (time < fadeInTime || fadeOutTime < remaining)
        {
            SetShellshockDuck(parms);
            active = true;
        }
        else if (remaining > -1 && remaining < fadeOutTime)
            SetShellshockDuck(null);

        string loopName = ReadCString(parms, 0x21, 64);
        int entity = ps.ClientNum;   // CG_SndEntHandle(cg.clientNum)
        if (shellshockSoundActive)
        {
            if (active)
            {
                PlayByName(loopName, position: null, entity: entity, force2D: true);
                return;
            }
            FadeShellShockLoop(loopName, entity, fadeOutTime);
            PlayByName(ReadCString(parms, 0xa1, 64), position: null, entity: entity, force2D: true);
            shellshockSoundActive = false;
            return;
        }
        if (active && loopName.Length != 0)
        {
            PlayByName(loopName, position: null, entity: entity, force2D: true, fadeInMs: Math.Max(fadeInTime, 0));
            shellshockSoundActive = true;
        }
    }

    // SND_Play(loop, -fadeOutTime): SND_PlaySoundAlias continues the looping voice of the alias on the entity with the
    // negative fade (SND_ContinueLoopingSound_Internal) and starts nothing.
    void FadeShellShockLoop(string loopName, int entity, int fadeOutTime)
    {
        if (string.IsNullOrEmpty(loopName)) return;
        uint hash = T6SndEmitterCommands.HashName(Encoding.Latin1.GetBytes(loopName));
        lock (gate)
            foreach (var voice in activeVoices.Values.ToArray())
                if (voice.AliasHash == hash && voice.Entity == entity && T6SndLoopLifetime.IsLoopingAlias(voice.Flags0))
                    ApplyFadeOutLocked(voice, Math.Max(fadeOutTime, 0));
    }

    static string ReadCString(byte[] data, int offset, int maxLen)
    {
        int limit = Math.Min(data.Length, offset + maxLen);
        int end = Array.IndexOf(data, (byte)0, offset, limit - offset);
        if (end < 0) end = limit;
        return end > offset ? Encoding.Latin1.GetString(data, offset, end - offset) : "";
    }

    static Vector3 ClosestPointOnSegment(Vector3 a, Vector3 b, Vector3 p)
    {
        Vector3 ab = b - a;
        float lenSq = ab.LengthSquared();
        if (lenSq < 0.0001f) return a;
        float t = Math.Clamp(Vector3.Dot(p - a, ab) / lenSq, 0f, 1f);
        return a + ab * t;
    }

    void DrainCompletedExternalLoads()
    {
        if (disposed || !IsAvailable) return;
        int importsThisFrame = 0;
        long now = Stopwatch.GetTimestamp();
        T6SndDriverCapture.Driver? driver = null;
        bool driverResolved = false;

        externalLoader.DrainCompleted(MaxExternalImportsPerFrame, completed =>
        {
            if (disposed) return;
            var sampleData = completed.Sample;
            if (sampleData is null || sampleData.Codec == T6SndBank.Codec.Unsupported)
                return;

            AudioSample? importedSample = null;
            byte entryLooping = sampleData.Entry.Looping;
            bool needResidentImport = false;
            foreach (var req in completed.Requests)
            {
                bool wouldBe3D = !req.Force2D && (req.Alias.Flags0 & 2) != 0 &&
                                 sampleData.Entry.Channels == 1 &&
                                 (capabilities.Features & AudioFeatures.NeutralSpatial) != 0 &&
                                 IsFiniteVector(req.Position);
                if (!CanPlayEncodedStream(capabilities.Features, req.Alias.AssetType, sampleData.Codec,
                        sampleData.Entry.Channels, wouldBe3D))
                {
                    needResidentImport = true;
                    break;
                }
            }

            if (needResidentImport)
            {
                importedSample = GetOrImportSample(completed.AssetId, completed.AssetType, out entryLooping, sampleData);
                ++importsThisFrame;
            }

            foreach (var req in completed.Requests)
            {
                if (disposed) return;
                if (now - req.Timestamp > ExternalLoadTimeoutTicks)
                    continue;
                if (!driverResolved)
                {
                    driver = session.ResolveDriverGlobals();
                    driverResolved = true;
                }
                int id;
                if (importedSample is not null)
                {
                    id = PlayAliasWithResolvedSample(req.AliasHash, req.Alias, driver, req.Entity, req.Position,
                        req.VolumeStart, req.Force2D, req.FollowEntity, req.IsUi, req.Depth, req.ForceLoop,
                        req.CategoryOverride, req.FadeInMs, onComplete: null, req.SecondaryId,
                        cachedSample: importedSample, cachedEntryLooping: entryLooping, preResolved: null);
                }
                else
                {
                    if (importsThisFrame >= MaxExternalImportsPerFrame)
                        break;
                    ++importsThisFrame;
                    id = PlayAliasWithResolvedSample(req.AliasHash, req.Alias, driver, req.Entity, req.Position,
                        req.VolumeStart, req.Force2D, req.FollowEntity, req.IsUi, req.Depth, req.ForceLoop,
                        req.CategoryOverride, req.FadeInMs, onComplete: null, req.SecondaryId,
                        cachedSample: null, cachedEntryLooping: 0, preResolved: sampleData);
                }
                if (id > 0)
                    req.OnStarted?.Invoke(id);
            }
        });
    }

    int PlayAliasHash(uint aliasHash, int entity, Vector3 position, float volumeStart,
        bool force2D, bool followEntity, bool isUi, int depth, bool forceLoop = false,
        string? categoryOverride = null, int fadeInMs = 0, Action? onComplete = null,
        Action<int>? onStarted = null)
    {
        if (depth > MaxSecondaryDepth) return -1;
        ReleaseRetiredBankAssets();
        var list = session.ResolveAliasList(aliasHash);
        if (list is null || list.Variants.Count == 0) return -1;

        var driver = session.ResolveDriverGlobals();
        var alias = SelectVariant(list, (uint)Math.Max(entity, 0), driver);
        if (alias is null) return -1;   // SND_PickSoundAliasFromList returns NULL: no variant matches the contexts

        // Play secondary alias first (matching retail SND_PlaySoundAlias ordering).
        int secondaryId = -1;
        if (!string.IsNullOrEmpty(alias.Secondary))
        {
            uint secHash = T6SndEmitterCommands.HashName(Encoding.Latin1.GetBytes(alias.Secondary));
            if (secHash != 0 && secHash != aliasHash)
                secondaryId = PlayAliasHash(secHash, entity, position, volumeStart, force2D, followEntity, isUi, depth + 1, forceLoop, categoryOverride, fadeInMs);
        }

        if (alias.AssetId == 0)
        {
            // The secondary is then the request's only voice: an owner-held request holds it.
            if (forceLoop && depth == 0 && secondaryId > 0)
                lock (gate)
                    if (activeVoices.TryGetValue(secondaryId, out var only))
                        only.LoopHeld = true;
            return secondaryId;
        }

        // SND_PlaySoundAlias (snd.cpp:1337): a looping alias already playing on this sound entity is continued, not started
        // again (SND_ContinueLoopingSound). An owner-held loop (forceLoop) is continued by its owner instead.
        if (!forceLoop && T6SndLoopLifetime.IsLoopingAlias(alias.Flags0))
        {
            lock (gate)
            {
                if (disposed) return -1;
                foreach (var voice in activeVoices.Values)
                {
                    if (voice.LoopHeld || voice.AliasHash != aliasHash ||
                        !T6SndLoopLifetime.Continues(voice.Alias.Id, voice.Entity, voice.Flags0, alias.Id, entity)) continue;
                    ContinueLoopingVoiceLocked(voice, position, fadeInMs);
                    voice.LoopTime = voiceLoopTime;
                    return voice.PlaybackId;
                }
            }
        }

        if (TryGetCachedSample(alias.AssetId, out var cachedSample, out byte cachedEntryLooping))
        {
            return PlayAliasWithResolvedSample(aliasHash, alias, driver, entity, position, volumeStart,
                force2D, followEntity, isUi, depth, forceLoop, categoryOverride, fadeInMs, onComplete,
                secondaryId, cachedSample, cachedEntryLooping, preResolved: null);
        }

        if (AsyncExternalLoadingEnabled && onComplete is null)
        {
            var pendingRequest = new PendingPlayRequest
            {
                AliasHash = aliasHash,
                Alias = alias,
                Entity = entity,
                Position = position,
                VolumeStart = volumeStart,
                Force2D = force2D,
                FollowEntity = followEntity,
                IsUi = isUi,
                Depth = depth,
                ForceLoop = forceLoop,
                CategoryOverride = categoryOverride,
                FadeInMs = fadeInMs,
                SecondaryId = secondaryId,
                Timestamp = Stopwatch.GetTimestamp(),
                OnStarted = onStarted,
            };
            if (externalLoader.TryAttachToPending(alias.AssetId, pendingRequest))
                return -1;
            if (!session.TryResolveSampleOrStartAsync(alias.AssetId, alias.AssetType,
                    out var residentSample, out var externalTask, externalLoader.Token))
                return -1;
            if (residentSample is not null)
            {
                return PlayAliasWithResolvedSample(aliasHash, alias, driver, entity, position, volumeStart,
                    force2D, followEntity, isUi, depth, forceLoop, categoryOverride, fadeInMs, onComplete,
                    secondaryId, cachedSample: null, cachedEntryLooping: 0, preResolved: residentSample);
            }
            if (externalTask is not null)
            {
                externalLoader.TryTrack(alias.AssetId, alias.AssetType, externalTask, pendingRequest);
                return -1;
            }
            return -1;
        }

        return PlayAliasWithResolvedSample(aliasHash, alias, driver, entity, position, volumeStart,
            force2D, followEntity, isUi, depth, forceLoop, categoryOverride, fadeInMs, onComplete,
            secondaryId, cachedSample: null, cachedEntryLooping: 0, preResolved: null);
    }

    int PlayAliasWithResolvedSample(uint aliasHash, T6SndBank.Alias alias, T6SndDriverCapture.Driver? driver,
        int entity, Vector3 position, float volumeStart, bool force2D, bool followEntity, bool isUi, int depth,
        bool forceLoop, string? categoryOverride, int fadeInMs, Action? onComplete, int secondaryId,
        AudioSample? cachedSample, byte cachedEntryLooping, T6SndBank.Sample? preResolved)
    {
        AudioSample? sample = cachedSample;
        T6SndBank.Sample? resolvedStreamCandidate = null;
        AudioSampleDescription sampleDescription;
        byte entryLooping = cachedEntryLooping;
        if (sample is not null)
        {
            sampleDescription = sample.Description;
        }
        else if (alias.AssetType != 1 && Has(AudioFeatures.EncodedStreams))
        {
            resolvedStreamCandidate = preResolved ?? session.ResolveSample(alias.AssetId, alias.AssetType);
            if (resolvedStreamCandidate is null || resolvedStreamCandidate.Codec == T6SndBank.Codec.Unsupported)
                return -1;
            entryLooping = resolvedStreamCandidate.Entry.Looping;
            bool wouldBe3D = !force2D && (alias.Flags0 & 2) != 0 &&
                             resolvedStreamCandidate.Entry.Channels == 1 &&
                             (capabilities.Features & AudioFeatures.NeutralSpatial) != 0 &&
                             IsFiniteVector(position);
            if (CanPlayEncodedStream(capabilities.Features, alias.AssetType, resolvedStreamCandidate.Codec,
                    resolvedStreamCandidate.Entry.Channels, wouldBe3D))
            {
                sampleDescription = new AudioSampleDescription(
                    AudioEncoding.Flac16,
                    resolvedStreamCandidate.Entry.Channels,
                    resolvedStreamCandidate.Entry.Rate,
                    resolvedStreamCandidate.Entry.Frames);
            }
            else
            {
                sample = GetOrImportSample(alias.AssetId, alias.AssetType, out entryLooping, resolvedStreamCandidate);
                if (sample is null) return -1;
                sampleDescription = sample.Description;
                resolvedStreamCandidate = null;
            }
        }
        else
        {
            sample = GetOrImportSample(alias.AssetId, alias.AssetType, out entryLooping, preResolved);
            if (sample is null) return -1;
            sampleDescription = sample.Description;
        }
        // SD_StartAlias (sd_api.cpp:463-470): a streamed alias whose loop bit disagrees with its asset entry does not play.
        if (alias.AssetType != 1 && T6SndLoopLifetime.StreamedLoopMismatch(alias.Flags0, entryLooping))
        {
            log($"ERROR: sound mismatched loop {alias.Name} {alias.Flags0 & 1} {alias.AssetFileName} {(entryLooping != 0 ? 1 : 0)}");
            return -1;
        }

        // Compute BO2 authored volume, pitch, category, attenuation, and priority.
        float volumeSeed = (float)random.NextDouble();
        float pitchSeed = (float)random.NextDouble();
        int groupIndex = (int)((alias.Flags0 >> 17) & 31);
        int announcerGroup = ResolveAnnouncerGroupIndex(driver);
        float groupScalar = 1f;
        int bo2Category = 0;
        if (driver != null && (uint)groupIndex < (uint)driver.Groups.Count)
        {
            bo2Category = driver.Groups[groupIndex].Category;
            try { groupScalar = T6SndDriverCapture.GroupScalar(driver, (uint)groupIndex); }
            catch { groupScalar = 1f; }
        }

        // SND_SetVoiceStartInfo (snd.cpp 1734-1742): flags0 bit 6 makes the voice MUSIC, else flags1 bit 27 CINEMATIC.
        if ((alias.Flags0 >> 6 & 1) != 0) bo2Category = 1;
        else if ((alias.Flags1 >> 27 & 1) != 0) bo2Category = 4;

        // Retail SND_LimitVoice (t6mp 007c1a50, source_part124.cpp:468-500):
        // 1. Flags0 bit 9 (0x200): stop any active voice on the same entity that also has bit 9 set.
        // 2. Announcer group exclusivity: reject if any active voice is already playing in grp_announcer.
        lock (gate)
        {
            if (disposed) return -1;
            // SND_Limit (server 007c1990) for the alias (flags0 >> 25 & 3, limitCount) then the entity (flags0 >> 27 & 3,
            // entityLimitCount), before SND_LimitVoice (T6ClientAudioEngine.Ducks.cs: LimitLocked).
            if (!LimitLocked(alias, aliasHash, entity, force2D, position))
                return -1;
            if ((alias.Flags0 & 0x200u) != 0)
            {
                var toStop = activeVoices.Values
                    .Where(v => v.Entity == entity && (v.Flags0 & 0x200u) != 0)
                    .ToArray();
                foreach (var v in toStop)
                    StopVoiceLocked(v, invokeComplete: false);
            }
            if (announcerGroup >= 0 && groupIndex == announcerGroup)
            {
                foreach (var v in activeVoices.Values)
                {
                    if (v.GroupIndex != announcerGroup || v.Voice.IsDisposed) continue;
                    var prog = v.Voice.GetProgress();
                    if (prog.Succeeded && prog.Value.Active)
                        return -1;
                }
            }
        }

        var scales = gameScales;
        float gain = T6SndVoiceMath.BaseLevel(alias, volumeSeed, T6ClientAudioContext.SoundVolume(volumeStart),
            groupScalar, duck: 1f, fade: 1f, scriptFade: 1f, bo2Category, scales);
        // SND_PlaySoundAlias (snd.cpp 1326-1327) refuses only an alias whose volMin and volMax are both below epsilon; a voice
        // whose level is 0 now (volume 0, a ducked or faded start) still starts, so a later fade or script volume is heard.
        if (alias.Parameters.Length == 44)
        {
            var volumes = alias.Parameters.Span;
            float volumeScale = BitConverter.UInt32BitsToSingle(0x37800080);
            if (BinaryPrimitives.ReadUInt16LittleEndian(volumes.Slice(8, 2)) * volumeScale < RetailEpsilon &&
                BinaryPrimitives.ReadUInt16LittleEndian(volumes.Slice(10, 2)) * volumeScale < RetailEpsilon)
                return -1;
        }

        bool pitchShift = false;
        // g_snd.timescale (SND_GetPitch 007c2fe0, snd.cpp:980-982; filtered by SND_Update from soundtimescale, T6SndScriptState.cs).
        float pitch = T6SndVoiceMath.Pitch(alias, pitchSeed, timescale: session.Timescale, scriptPitch: 1f, doppler: 0f, ref pitchShift);

        float bo2Priority = T6SndSpatialPolicy.Priority(alias, gain);
        byte ferritePriority = (byte)Math.Clamp((int)MathF.Round(bo2Priority * 2.55f), 1, 255);
        if (isUi) ferritePriority = AudioPriority.Important;

        string categoryName = categoryOverride ?? MapCategoryName(bo2Category, isUi);
        categories.TryGetValue(categoryName, out var category);

        // The decoder loops on the asset entry's looping byte (SD_VoiceAllocateRam / SD_VoiceAllocateStream), not on the alias
        // bit; an owner-held loop keeps the port's forced loop.
        // A secondary (depth > 0) loops only on its own entry byte: a one-shot secondary of a held loop plays once.
        bool loop = (forceLoop && depth == 0) || T6SndLoopLifetime.DecoderLoops(entryLooping);
        // SND_SetVoiceStartInfo's level state: the seeds, the start fades (alias.fadeIn, else the request's fade) and the
        // alias duck row; the first level is SND_GetBaseLevel over them and the current duck values.
        var retail = NewRetailVoiceState(alias, volumeSeed, volumeStart, groupScalar, bo2Category, scales, pitchSeed,
            pitchShift, secondaryId, sampleDescription, fadeInMs);
        var aliasDuck = alias.Duck != 0 ? session.ResolveDuck(alias.Duck) : null;
        float initialGain = StartGain(retail);
        bool is3D = !force2D && (alias.Flags0 & 2) != 0 &&
                    sampleDescription.Channels == 1 &&
                    (capabilities.Features & AudioFeatures.NeutralSpatial) != 0 &&
                    IsFiniteVector(position);
        // SND_SetVoiceStartInfo's baseDistance, losOcclusion and futzBlend, then the first SND_UpdateVoice / SD_GetVoiceParam:
        // the bus, the low-pass of SND_GetLpfLevel, busScale and the futz / env-effect dry split from the first sample.
        // Positional (retail's 3D branch): the 3D alias flag on a request with a position, whatever the channel count; only
        // a mono one is an engine emitter (is3D), the others get the distance attenuation in their gain.
        bool positional = !force2D && (alias.Flags0 & 2) != 0 && IsFiniteVector(position);
        InitVoiceSpatialState(retail, alias, positional, position, driver);
        var startStage = StartStage(retail, out float startGainScale, out float startLowPassHz);
        var plainOptions = new AudioPlayOptions(
            Pitch: pitch,
            Loop: loop,
            DelayFrames: 0,
            // SND_SetVoiceStartInfo (snd.cpp:1715): an alias with flags0 bit 5 starts paused while the sound is paused.
            StartPaused: PausesWithGame(alias.Flags0) && sndPaused,
            Gain: initialGain * startGainScale,
            Priority: ferritePriority,
            StealPolicy: AudioStealPolicy.Stop,
            Category: category);
        var playOptions = WithStartStage(plainOptions, retail, startStage, startLowPassHz);

        // Retail SND_FindFreeVoice (t6mp 007c1130), called by SND_PlaySoundAlias after the limits:
        // the request's priority is Snd_GetGlobalPriority over Snd_GetGlobalPriorityVolume at its origin;
        // it takes the first free lane of its range, else steals the range's lowest-priority voice only
        // when that is more than snd_playing_priority_boost below it, else the sound does not play.
        int voiceIndex;
        lock (gate)
        {
            if (disposed) return -1;
            Vector3? listenerPosition = ListenerPositionLocked();
            float requestPriority = T6SndSpatialPolicy.Priority(alias,
                PriorityVolumeLocked(alias, force2D ? listenerPosition ?? position : position, listenerPosition));
            voiceIndex = FindFreeVoiceLocked(alias.Flags0, requestPriority);
            if (voiceIndex < 0) return -1;
            voiceLaneReserved[voiceIndex] = true;
        }

        if (sampleDescription.Channels > 32)
        {
            ReleaseVoiceLaneReservation(voiceIndex);
            return -1;
        }
        AudioStream? stream = null;
        bool streamTransferred = false;
        try
        {
            if (resolvedStreamCandidate is not null)
            {
                if (!resolvedStreamCandidate.Bytes.IsEmpty)
                {
                    var opened = audio.TryOpenStream(resolvedStreamCandidate.Bytes.Span, AudioContainerFormat.Flac);
                    if (opened.Succeeded)
                    {
                        bool openedIs3D = !force2D && (alias.Flags0 & 2) != 0 &&
                                          opened.Value.Description.Channels == 1 &&
                                          (capabilities.Features & AudioFeatures.NeutralSpatial) != 0 &&
                                          IsFiniteVector(position);
                        if (!openedIs3D && opened.Value.Description.Channels is >= 1 and <= 2)
                        {
                            stream = opened.Value;
                            sampleDescription = stream.Description;
                        }
                        else
                        {
                            opened.Value.TryDispose();
                        }
                    }
                }
                if (stream is null)
                {
                    sample = GetOrImportSample(alias.AssetId, alias.AssetType, out _, resolvedStreamCandidate);
                    if (sample is null)
                    {
                        ReleaseVoiceLaneReservation(voiceIndex);
                        return -1;
                    }
                    sampleDescription = sample.Description;
                    is3D = !force2D && (alias.Flags0 & 2) != 0 &&
                           sampleDescription.Channels == 1 &&
                           (capabilities.Features & AudioFeatures.NeutralSpatial) != 0 &&
                           IsFiniteVector(position);
                }
            }

            var startResult = StartSample(playOptions);
            // A project without the retail bus tree (an engine bus or effect name it does not define) refuses the stage: the
            // voice still plays on the default bus with the plain options.
            if (!startResult.Succeeded && startResult.Status is AudioStatus.NotFound or AudioStatus.Unsupported or AudioStatus.Invalid &&
                playOptions != plainOptions)
            {
                lock (gate)
                    ReportMixOnce("start-stage:" + startResult.Status, $"T6 audio: a voice start with bus {playOptions.Bus} was " +
                        $"refused ({startResult.Status}); voices start without their bus, filter and sends.");
                startResult = StartSample(plainOptions);
                retail.AppliedBus = null;
                retail.AppliedLowPass = 0f;
                retail.AppliedDry = 1f;
                retail.AppliedSends = [];
            }

            if (!startResult.Succeeded)
            {
                ReleaseVoiceLaneReservation(voiceIndex);
                return -1;
            }
            retail.AppliedVoiceGain = playOptions.Gain;

            AudioResult<AudioVoice> StartSample(AudioPlayOptions options)
            {
                if (stream is not null)
                    return audio.TryPlayStream(stream, options);
                if (is3D)
                {
                    // The retail distance curve is in the voice gain (RetailVoiceState.DistanceAttenuation, SND_GetDryLevel);
                    // the engine emitter only pans, so its own falloff is neutral over any reachable distance.
                    var result = audio.TryPlayAt(sample!, position, NeutralAttenuation, options);
                    if (result.Succeeded && (capabilities.Features & AudioFeatures.SpatialOptions) != 0)
                    {
                        bool noOcclusion = (alias.Flags0 & 0x4000) != 0;
                        float? reverbSend = (alias.Flags0 & 0x2000) != 0 ? 0f : null;
                        // The retail line-of-sight occlusion is the voice low-pass (SND_GetLpfLevel); the engine's own
                        // occlusion stays off for it so the voice is not occluded twice.
                        result.Value.SetSpatialOptions(new AudioSpatialOptions(
                            Hrtf: true,
                            Occlusion: !noOcclusion && !RetailOcclusion,
                            ReverbSend: reverbSend));
                    }
                    return result;
                }
                if (sample!.Description.Channels <= 2)
                    return audio.TryPlay2D(sample, options);
                Span<AudioStereoGain> gains = stackalloc AudioStereoGain[(int)sample.Description.Channels];
                BuildDownmixGains(gains);
                return audio.TryPlayRouted(sample, gains, options);
            }

            lock (gate)
            {
                voiceLaneReserved[voiceIndex] = false;
                if (disposed)
                {
                    startResult.Value.TryDispose();
                    return -1;
                }
                int playbackId = Interlocked.Increment(ref nextPlaybackId);
                int slot = FindFreePlaybackSlotLocked();
                if (slot >= 0)
                    session.Playbacks.Publish(slot, playbackId);
                var entry = new ActiveVoice
                {
                    Voice = startResult.Value,
                    Stream = stream,
                    PlaybackId = playbackId,
                    Slot = slot,
                    AliasHash = aliasHash,
                    VoiceIndex = voiceIndex,
                    Alias = alias,
                    PriorityAtListener = force2D,
                    Entity = entity,
                    Flags0 = alias.Flags0,
                    GroupIndex = groupIndex,
                    Is3D = is3D,
                    Channels = sampleDescription.Channels,
                    IsUi = isUi,
                    IsLoop = loop,
                    LoopTime = voiceLoopTime,   // SND_SetVoiceStartInfo (snd.cpp:1714)
                    LoopHeld = forceLoop && depth == 0,
                    LoopForced = forceLoop,
                    Paused = playOptions.StartPaused,
                    FollowEntity = followEntity,
                    LastPosition = position,
                    BaseGain = gain,
                    // The start fade is the retail fade fader (RetailVoiceState.Fade); the linear ramp starts settled.
                    CurrentGain = gain,
                    TargetGain = gain,
                    GainRatePerSec = 0f,
                    BasePitch = pitch,
                    CurrentPitch = pitch,
                    TargetPitch = pitch,
                    OnComplete = onComplete,
                    Retail = retail,
                };
                // SD_StartAlias runs SND_UpdateVoice(voice, 0) once: the voice duck starts, then the first globalPriority.
                StartVoiceRetailLocked(entry, aliasDuck, initialGain);
                UpdateGlobalPriorityLocked(entry, ListenerPositionLocked(), driver);
                activeVoices[playbackId] = entry;
                streamTransferred = true;
                voiceLanes[voiceIndex] = entry;
                if (secondaryId > 0 && activeVoices.TryGetValue(secondaryId, out var secondary))
                    secondary.PrimaryPlaybackId = playbackId;
                return playbackId;
            }
        }
        finally
        {
            if (!streamTransferred)
                stream?.TryDispose();
        }
    }

    void ReleaseVoiceLaneReservation(int voiceIndex)
    {
        lock (gate)
            voiceLaneReserved[voiceIndex] = false;
    }

    Vector3? ListenerPositionLocked()
    {
        var listener = audio.GetListener();
        return listener.Succeeded ? listener.Value.Position : null;
    }

    // Retail Snd_GetGlobalPriorityVolume (007c0f10): 0 for a 2D alias, else 1 - clamp(distance to the
    // nearest listener / (distReverbMax * 2), or distMin * 2 when a falloff curve has zero magnitude).
    // Without a listener the origin is taken as heard at the listener.
    float PriorityVolumeLocked(T6SndBank.Alias alias, Vector3 origin, Vector3? listenerPosition)
    {
        if ((alias.Flags0 & 2) == 0) return 0f;
        priorityListeners[0] = new T6SndSpatialPolicy.Listener(listenerPosition ?? origin, Vector3.UnitX, true);
        return T6SndSpatialPolicy.PriorityVolume(alias, priorityListeners, 1, origin, RetailCurveMagnitudeIsZero, RetailDistanceScale);
    }

    int FindFreeVoiceLocked(uint flags0, float priority)
    {
        Span<bool> used = stackalloc bool[RetailVoiceCount];
        Span<float> priorities = stackalloc float[RetailVoiceCount];
        for (int i = 0; i < RetailVoiceCount; ++i)
        {
            used[i] = voiceLaneReserved[i] || voiceLanes[i] != null;
            // A lane reserved by a start in progress has no voice to steal yet.
            priorities[i] = voiceLanes[i]?.GlobalPriority ?? float.PositiveInfinity;
        }
        var free = T6SndSpatialPolicy.FindFreeVoice(flags0, priority, used, priorities);
        if (free.Steal && voiceLanes[free.Index] is { } lowest)
            StopVoiceLocked(lowest, invokeComplete: false);   // SND_StopVoice(lowest)
        return free.Index;
    }

    // Retail SND_UpdateVoice (007c3640) priority: globalPriority = Snd_GetGlobalPriority at the voice's
    // priority volume, halved while its dry and wet levels are both inaudible (see PlayingPriority).
    // Dry = base level * distanceAttenuation, wet = base level * reverbAttenuation, as SND_GetDryLevel /
    // SND_GetWetLevel; the reverb effect's dry/wet levels and the line-of-sight occlusion are applied by
    // Ferrite's native mixer and are taken as 1 and 0 here.
    void UpdateGlobalPriorityLocked(ActiveVoice voice, Vector3? listenerPosition, T6SndDriverCapture.Driver? driver)
    {
        var alias = voice.Alias;
        Vector3 origin = voice.PriorityAtListener ? listenerPosition ?? voice.LastPosition : voice.LastPosition;
        float priorityVolume = PriorityVolumeLocked(alias, origin, listenerPosition);
        var p = alias.Parameters.Span;
        // reverbSend * __real_37800080 (1/65535), the 2D-path reverbAttenuation.
        float reverbSend = BinaryPrimitives.ReadUInt16LittleEndian(p.Slice(4, 2)) * BitConverter.UInt32BitsToSingle(0x37800080);
        float distanceAttenuation = 1f, reverbAttenuation = reverbSend;
        if ((alias.Flags0 & 2) != 0 && driver != null)
        {
            float distance = Vector3.Distance(origin, listenerPosition ?? origin);
            float distMin = BinaryPrimitives.ReadUInt16LittleEndian(p.Slice(16, 2)) * RetailDistanceScale;
            float distMax = BinaryPrimitives.ReadUInt16LittleEndian(p.Slice(18, 2)) * RetailDistanceScale;
            float distReverbMax = BinaryPrimitives.ReadUInt16LittleEndian(p.Slice(20, 2)) * RetailDistanceScale;
            if (DriverCurve(driver, alias.Flags1 >> 14) is { } nearVolume && DriverCurve(driver, alias.Flags1 >> 2) is { } farVolume)
                distanceAttenuation = T6SndSpatialPolicy.Distance(nearVolume, farVolume, distMin, distMax, distance);
            if (DriverCurve(driver, alias.Flags1 >> 20) is { } nearReverb && DriverCurve(driver, alias.Flags1 >> 8) is { } farReverb)
                reverbAttenuation = T6SndSpatialPolicy.Distance(nearReverb, farReverb, distMin, distReverbMax, distance) * reverbSend;
        }
        float baseLevel = voice.Retail is { AppliedGain: var applied } && !float.IsNaN(applied) ? applied : voice.CurrentGain;
        voice.GlobalPriority = T6SndSpatialPolicy.PlayingPriority(alias, priorityVolume,
            baseLevel * distanceAttenuation, baseLevel * reverbAttenuation);
    }

    static T6SndDriverCapture.Curve? DriverCurve(T6SndDriverCapture.Driver driver, uint index)
    {
        index &= 0x3f;
        return index < (uint)driver.Curves.Count && driver.Curves[(int)index].Points.Count == 8 ? driver.Curves[(int)index] : null;
    }

    // A loop's fade-out: SND_ContinueLoopingSound_Internal (server 007c1280, source_part123.cpp 2778) with fadeTime =
    // -fadeOutMs. While the fade goal is not 0: aliasFadeOut, fade.rate = 1 / (fadeOutMs * 0.001) (0 below EPSILON, which
    // snaps the value to 0), goal 0; an untimed alias duck that has not ended starts its fade-out so that it is done when
    // the voice is (endTime = time - fadeOut * 1000 - fadeTime). The voice stops in SND_UpdateVoice once value and goal
    // are below epsilon (UpdateVoiceRetailLocked).
    void ApplyFadeOutLocked(ActiveVoice voice, int fadeOutMs)
    {
        if (voice.Retail is { } retail)
        {
            int fadeTime = -fadeOutMs;
            if (fadeTime < 0 && retail.Fade.Goal != 0f)
            {
                float seconds = fadeTime * BitConverter.UInt32BitsToSingle(0xba83126f);   // * -0.001
                retail.AliasFadeOut = true;
                retail.Fade.Rate = seconds - FadeEpsilon < 0f ? 0f : 1f / seconds;
                retail.Fade.Goal = 0f;
                if (!(-MathF.Abs(retail.Fade.Rate) < 0f)) retail.Fade.Value = 0f;
                if (retail.Duck.ActiveDuck is { EndTime: 0 } activeDuck && retail.Duck.Duck is { } duck &&
                    duck.Length <= RetailEpsilon && RetailEpsilon != duck.Length)
                    activeDuck.EndTime = unchecked(sndTime - (int)(duck.FadeOut * 1000f) - fadeTime);
            }
            return;
        }
        voice.TargetGain = 0f;
        voice.StopOnFadeZero = true;
        voice.GainRatePerSec = fadeOutMs > 0 ? MathF.Max(voice.CurrentGain, 0.01f) / (fadeOutMs / 1000f) : 1000f;
    }

    // ===== 007cb2a0: SNDL_UpdateLoopingSounds (snd_local.cpp:1066), over the voices no owner holds =====
    // The futz loop (g_snd.gfutzLoopId) is refreshed first. A looping voice nobody continued since the last sound frame
    // stops (no alias fadeOut, or already faded once) or fades out over the alias fadeOut (SndAlias +0x52, the captured
    // parameters' +30); then g_snd.looptime++. The owner-held loops and the weapon loops (EndLoopFrame) keep their own lifetime.
    void UpdateLoopingSoundsLocked(ref List<Action>? completions)
    {
        // snd_local.cpp:1084: the whole walk (and the looptime advance) waits while the sound is paused.
        if (!T6SndLoopLifetime.LoopWalkRuns(sndPaused)) return;
        if (gfutzLoopId != -1 && activeVoices.TryGetValue(gfutzLoopId, out var futzLoop))
            futzLoop.LoopTime = voiceLoopTime;
        List<ActiveVoice>? stop = null;
        foreach (var voice in activeVoices.Values)
        {
            if (voice.LoopHeld) continue;
            // The secondary of a held loop is requested with it every frame while that primary plays.
            if (voice.PrimaryPlaybackId != -1 && activeVoices.TryGetValue(voice.PrimaryPlaybackId, out var primary) && primary.LoopHeld)
            {
                voice.LoopTime = voiceLoopTime;
                continue;
            }
            // A forced loop (the secondary of an owner-held loop whose primary ended) expires as a looping alias does.
            uint flags0 = voice.Flags0 | (voice.LoopForced ? 1u : 0u);
            if (!T6SndLoopLifetime.IsLoopingAlias(flags0)) continue;
            var state = voice.Retail;
            var parameters = voice.Alias.Parameters.Span;
            short fadeOut = parameters.Length >= 32 ? System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(parameters.Slice(30, 2)) : (short)0;
            switch (T6SndLoopLifetime.Expire(flags0, state.Fade.Goal, voice.LoopTime, voiceLoopTime, voice.Entity, fadeOut,
                state.AliasFadeOut))
            {
                case T6SndLoopLifetime.Expiry.Stop:
                    (stop ??= []).Add(voice);
                    break;
                case T6SndLoopLifetime.Expiry.FadeOut:
                    state.AliasFadeOut = true;
                    state.Fade.Rate = T6SndLoopLifetime.FadeOutRate(fadeOut);
                    state.Fade.Goal = 0f;
                    if (!(-MathF.Abs(state.Fade.Rate) < 0f)) state.Fade.Value = 0f;
                    break;
            }
        }
        if (stop != null)
            foreach (var voice in stop)
            {
                if (voice.OnComplete is { } cb) (completions ??= []).Add(cb);
                StopVoiceLocked(voice, invokeComplete: false);   // SND_StopVoice
            }
        ++voiceLoopTime;
    }

    T6SndBank.Alias? SelectVariant(T6SndBank.AliasList list, uint entity, T6SndDriverCapture.Driver? driver)
    {
        // SND_PickSoundAliasFromList (t6mp 007c1610, snd.cpp:1226-1243) filters a one-variant list by context too.
        lock (gate)
        {
            if (!aliasSelectors.TryGetValue(list.Id, out var selector))
            {
                selector = new T6SndAliasSelection(list);
                aliasSelectors[list.Id] = selector;
            }
            Span<uint> types = stackalloc uint[Math.Min(driver?.Contexts.Count ?? 0, 16)];
            if (driver != null)
            {
                for (int i = 0; i < types.Length; ++i)
                    types[i] = driver.Contexts[i].Type;
            }
            Span<uint> global = stackalloc uint[16];
            session.CopyCurrentContexts(global);   // g_snd.currentContexts (setsoundcontext)
            Span<uint> entityCtx = stackalloc uint[16];
            // g_snd.entContexts of the entity (T6ClientAudioEngine.Ambient.cs).
            uint contextHandle = EntityContextHandleLocked(entity, entityCtx);
            // The client's selection (00453300 / 005a8950): a variant's context type picks its lane by the type's index in
            // the driver context table (T6SndDatabaseSession.SetContext stores each context in that lane); the entity lanes
            // all hold the entity's context. No candidate returns NULL and nothing plays.
            var contexts = new T6SndAliasSelection.ContextSnapshot(clientMode: true, types, global, entityCtx);
            try
            {
                return selector.Select(entity, contextHandle, contexts, randomState);
            }
            catch
            {
                return list.Variants[random.Next(list.Variants.Count)];
            }
        }
    }

    internal static bool CanPlayEncodedStream(AudioFeatures features, uint assetType, T6SndBank.Codec codec,
        uint channels, bool is3D) =>
        (features & AudioFeatures.EncodedStreams) == AudioFeatures.EncodedStreams &&
        assetType != 1 &&
        codec == T6SndBank.Codec.Flac16 &&
        !is3D &&
        channels is >= 1 and <= 2;

    bool TryGetCachedSample(uint assetId, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out AudioSample? sample, out byte entryLooping)
    {
        lock (gate)
        {
            if (sampleCache.TryGetValue(assetId, out var cached) && !cached.Sample.IsDisposed)
            {
                cached.LastUsedTick = ++cacheTick;
                entryLooping = cached.EntryLooping;
                sample = cached.Sample;
                return true;
            }
        }
        sample = null;
        entryLooping = 0;
        return false;
    }

    AudioSample? GetOrImportSample(uint assetId, uint assetType, out byte entryLooping, T6SndBank.Sample? preResolved = null)
    {
        if (TryGetCachedSample(assetId, out var cached, out entryLooping))
            return cached;

        var resolved = preResolved ?? session.ResolveSample(assetId, assetType);
        if (resolved is null || resolved.Codec == T6SndBank.Codec.Unsupported)
            return null;

        var encoding = resolved.Codec == T6SndBank.Codec.Flac16
            ? AudioEncoding.Flac16
            : AudioEncoding.Pcm16LittleEndian;
        var desc = new AudioSampleDescription(encoding, resolved.Entry.Channels, resolved.Entry.Rate, resolved.Entry.Frames);
        var imported = audio.TryImport(resolved.Bytes.Span, desc);
        // The engine's decoded-sample budget (ScriptVoices.DecodedCacheMegabytes) is full: release the least recently used
        // cached samples (a playing voice keeps its own PCM) and retry, instead of silently dropping every new sound.
        while (!imported.Succeeded && imported.Status == AudioStatus.Capacity)
        {
            lock (gate)
            {
                if (disposed || sampleCache.Count == 0) break;
                EvictOldestSampleLocked();
            }
            imported = audio.TryImport(resolved.Bytes.Span, desc);
        }
        if (!imported.Succeeded)
        {
            lock (gate)
                ReportMixOnce("import:" + imported.Status, $"T6 audio: importing sample 0x{assetId:x8} failed ({imported.Status}); " +
                    "the sound does not play.");
            return null;
        }

        lock (gate)
        {
            if (disposed)
            {
                imported.Value.TryDispose();
                return null;
            }
            if (sampleCache.TryGetValue(assetId, out var existing) && !existing.Sample.IsDisposed)
            {
                imported.Value.TryDispose();
                existing.LastUsedTick = ++cacheTick;
                entryLooping = existing.EntryLooping;
                return existing.Sample;
            }
            if (sampleCache.Count >= MaxCachedSamples)
                EvictOldestSampleLocked();
            entryLooping = resolved.Entry.Looping;
            sampleCache[assetId] = new CachedSample { Sample = imported.Value, EntryLooping = entryLooping, LastUsedTick = ++cacheTick };
            return imported.Value;
        }
    }

    void EvictOldestSampleLocked()
    {
        uint oldestKey = 0;
        long oldestTick = long.MaxValue;
        foreach (var kv in sampleCache)
        {
            if (kv.Value.LastUsedTick < oldestTick)
            {
                oldestTick = kv.Value.LastUsedTick;
                oldestKey = kv.Key;
            }
        }
        if (oldestTick != long.MaxValue && sampleCache.Remove(oldestKey, out var evicted))
            evicted.Sample.TryDispose();
    }

    int FindFreePlaybackSlotLocked()
    {
        for (int i = 0; i < T6SndPlaybackState.Capacity; ++i)
        {
            bool used = false;
            foreach (var v in activeVoices.Values)
            {
                if (v.Slot == i) { used = true; break; }
            }
            if (!used) return i;
        }
        return -1;
    }

    // NOT RETAIL diagnostic: T6_AUDIO_STOP_TRACE=1 logs every early stop with the stopping call site, so a sound cut short
    // can be traced to the code that stopped it.
    static readonly bool StopTrace = Environment.GetEnvironmentVariable("T6_AUDIO_STOP_TRACE") == "1";

    void StopVoiceLocked(ActiveVoice entry, bool invokeComplete, [System.Runtime.CompilerServices.CallerLineNumber] int callerLine = 0,
        [System.Runtime.CompilerServices.CallerMemberName] string caller = "")
    {
        if (StopTrace)
            log($"T6 audio stop: {caller}:{callerLine} playback {entry.PlaybackId} alias 0x{entry.AliasHash:x8} entity {entry.Entity} " +
                $"loop {entry.IsLoop} ui {entry.IsUi} 3d {entry.Is3D} after {Environment.TickCount64 - entry.StartTick} ms");
        activeVoices.Remove(entry.PlaybackId);
        ReleaseVoiceDuckLocked(entry);
        if (ReferenceEquals(voiceLanes[entry.VoiceIndex], entry))
            voiceLanes[entry.VoiceIndex] = null;
        if (ReferenceEquals(frontendMusic, entry))
            frontendMusic = null;
        if (entry.Slot >= 0)
        {
            session.Playbacks.Publish(entry.Slot, 0);
            session.Playbacks.PublishPlayedMs(entry.Slot, 0);
        }
        entry.Voice.TryDispose();
        entry.Stream?.TryDispose();
        entry.Stream = null;
        if (invokeComplete)
            entry.OnComplete?.Invoke();
    }

    void SetSnapshot(ref bool current, string name, bool active)
    {
        if (current == active) return;
        AudioStatus status = active ? audio.Snapshots.Apply(name) : audio.Snapshots.Clear(name);
        if (status == AudioStatus.Success)
            current = active;
    }

    internal static string MapCategoryName(int bo2Category, bool isUi)
    {
        if (isUi) return "ui";
        return bo2Category switch
        {
            1 => "music",
            2 => "dialogue",
            3 => "ui",          // SND_CATEGORY_UI (ghidra_types.h 12965)
            4 => "cinematic",   // SND_CATEGORY_CINEMATIC
            _ => "effects",
        };
    }

    internal static void BuildDownmixGains(Span<AudioStereoGain> gains)
    {
        const float InvSqrt2 = 0.70710678f;
        switch (gains.Length)
        {
            case 4: // Quad: FL, FR, RL, RR
                gains[0] = new(InvSqrt2, 0f);
                gains[1] = new(0f, InvSqrt2);
                gains[2] = new(InvSqrt2, 0f);
                gains[3] = new(0f, InvSqrt2);
                break;
            case 6: // 5.1: FL, FR, C, LFE, RL, RR
                gains[0] = new(InvSqrt2, 0f);
                gains[1] = new(0f, InvSqrt2);
                gains[2] = new(0.5f, 0.5f);
                gains[3] = new(0.25f, 0.25f);
                gains[4] = new(0.5f, 0f);
                gains[5] = new(0f, 0.5f);
                break;
            default:
            {
                float scale = 1f / MathF.Sqrt((gains.Length + 1) / 2);
                for (int i = 0; i < gains.Length; ++i)
                    gains[i] = (i & 1) == 0 ? new(scale, 0f) : new(0f, scale);
                break;
            }
        }
    }

    static bool IsFiniteVector(Vector3 v) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    // The database may retire a bank on a loader thread. Native audio owns a
    // decoded copy, so release cached handles on the next engine callback.
    void OnBankRetirement() => Interlocked.Exchange(ref bankAssetsRetired, 1);

    void ReleaseRetiredBankAssets()
    {
        if (Interlocked.Exchange(ref bankAssetsRetired, 0) == 0) return;
        externalLoader.Reset();
        lock (gate)
            ClearBankAssetsLocked();
        StopRetiredBankDucks();
    }

    void ClearBankAssetsLocked()
    {
        foreach (var c in sampleCache.Values)
            c.Sample.TryDispose();
        sampleCache.Clear();
        aliasSelectors.Clear();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        externalLoader.Dispose();
        if (IsAvailable)
        {
            session.DetachPlayback(OnBankRetirement);
            SetSnapshot(ref underwaterSnapshotActive, "underwater", false);
            lock (gate)
            {
                foreach (var v in activeVoices.Values.ToArray())
                    StopVoiceLocked(v, invokeComplete: false);
                entityLoops.Clear();
                activeEmitters.Clear();
                ClearBankAssetsLocked();
            }
        }
    }
}
