using System.Runtime.CompilerServices;
using T6.Content.Loader;

namespace T6.Game;

// Database lifetime, not map/game-actor lifetime. The single source command
// consumer remains installed across map restarts and header-content replacement.
internal sealed partial class T6SndDatabaseSession
{
    static readonly ConditionalWeakTable<XAssetDatabase,T6SndDatabaseSession> sessions=new();
    static readonly object acquisitionGate=new();
    readonly object gate=new();readonly XAssetDatabase database;
    readonly XAssetDatabase.ClientAssetConsumer cursor;
    internal readonly T6SndBankRegistry Registry=new();
    internal readonly T6SndPlaybackState Playbacks = new();
    internal readonly T6SndEmitterCommands Emitters;
    bool playbackAttached;
    Action? playbackRetireCallback;
    readonly Dictionary<(long Incarnation, uint List), T6SndBank.AliasList> aliasListCache = [];
    long cachedGlobalsIncarnation = -1;
    T6SndDriverCapture.Driver? cachedGlobals;
    // True only when a live Ferrite WorldAudio playback owner has initialized and attached.
    internal bool DeviceInitialized { get { lock (gate) return playbackAttached && !shutdown && !producerStopped && Registry.Globals != null; } }
    internal bool HasPlaybackRetirementFence { get { lock (gate) return playbackRetireCallback != null; } }
    internal readonly T6SndBankResolver Resolver;
    internal readonly T6SndBankLoadState Banks;
    bool shutdown,producerStopped;
    internal Func<XAssetDatabase.ClientAssetReceipt,bool>? BeforeAssetRetirement;

    internal void AttachPlayback(Action onRetire)
    {
        lock (gate)
        {
            playbackAttached = true;
            playbackRetireCallback = onRetire;
        }
    }

    internal void DetachPlayback(Action onRetire)
    {
        lock (gate)
        {
            if (playbackRetireCallback == onRetire)
            {
                playbackAttached = false;
                playbackRetireCallback = null;
            }
        }
    }

    // g_snd.currentContexts: the 16 global context lanes alias variant selection reads (T6SndAliasSelection.ContextSnapshot).
    readonly uint[] currentContexts = new uint[16];
    internal void CopyCurrentContexts(Span<uint> destination)
    {
        lock (gate) currentContexts.CopyTo(destination);
    }

    // ===== SND_SetContext(type, value), after its SND_HashName of both names (t6mp 007ccae0) =====
    // Nothing without g_snd.init. A non-zero value must be one of the eight values of a driver-globals context of that type
    // (SND_IsValidContext 007c9940), else false (the caller prints "SOUND: Unknown sound context"). The client keeps one
    // lane per driver context type: the lane is the type's index in the driver's context table, the index the client's
    // variant selection (00453300 / 005a8950, T6SndAliasSelection client mode) reads. (The recovered server binary stores
    // every context into lane 0 and compares lane 0 only; on the client that would let plr_stance, the mature context and
    // every script context overwrite one another each frame, so a context-gated alias could match no variant at all.)
    internal bool SetContext(uint type, uint value)
    {
        lock (gate)
        {
            if (!SourceInitialized) return true;
            var driver = ResolveDriverGlobals();
            if (driver == null) return true;
            int lane = -1;
            bool valid = value == 0;
            for (int c = 0; c < Math.Min(driver.Contexts.Count, currentContexts.Length); ++c)
            {
                var context = driver.Contexts[c];
                if (context.Type != type) continue;
                lane = c;
                for (int i = 0; i < Math.Min(8, context.Values.Count) && !valid; ++i)
                    valid = context.Values[i] == value;
                break;
            }
            if (lane < 0 || !valid) return false;
            currentContexts[lane] = value;
            return true;
        }
    }

    // SNDL_SetGameState (snd_local.cpp 612-624), run for every SND_COMMAND_SET_GAME_STATE (once a client frame): the
    // "mature" context (SND_HashName("mature"), the type the server compile hashes and drops) becomes
    // SND_HashName(isMature ? "explicit" : "safe"), in that type's lane.
    static readonly uint MatureContextType = T6SndEmitterCommands.HashName("mature"u8);
    static readonly uint ExplicitContext = T6SndEmitterCommands.HashName("explicit"u8);
    static readonly uint SafeContext = T6SndEmitterCommands.HashName("safe"u8);
    internal void SetGameStateContext(bool isMature) => SetContext(MatureContextType, isMature ? ExplicitContext : SafeContext);

    internal T6SndDriverCapture.Driver? ResolveDriverGlobals()
    {
        lock (gate)
        {
            if (shutdown || producerStopped || Registry.Globals is not { } g) return null;
            if (cachedGlobalsIncarnation == g.Incarnation && cachedGlobals != null) return cachedGlobals;
            cachedGlobals = T6SndDriverCapture.Capture(g.Memory, g.Header);
            cachedGlobalsIncarnation = g.Incarnation;
            return cachedGlobals;
        }
    }

    internal T6SndBank.AliasList? ResolveAliasList(uint aliasHash)
    {
        lock (gate)
        {
            if (shutdown || producerStopped || aliasHash == 0) return null;
            var found = Registry.Alias(aliasHash);
            if (!found.HasValue) return null;
            var (bank, listPtr) = found.Value;
            var key = (bank.Incarnation, listPtr);
            if (aliasListCache.TryGetValue(key, out var cached)) return cached;
            var m = bank.Memory;
            int count = m.I32(listPtr + 12);
            if (count <= 0 || count > 64) return null;
            uint head = m.U32(listPtr + 8);
            var rows = new List<T6SndBank.Alias>(count);
            static string Str(XMemory mem, uint ptr) => ptr == 0 ? "" : mem.CString(ptr);
            for (uint j = 0; j < (uint)count; ++j)
            {
                uint a = checked(head + j * 96u);
                rows.Add(new(Str(m, m.U32(a)), m.U32(a + 4), Str(m, m.U32(a + 8)),
                    Str(m, m.U32(a + 12)), m.U32(a + 16), Str(m, m.U32(a + 20)),
                    m.U32(a + 24), m.U32(a + 28), m.U32(a + 32), m.U32(a + 36), m.U32(a + 40),
                    m.U32(a + 44), m.U32(a + 48), m.Span(a + 52, 44).ToArray()));
            }
            var captured = new T6SndBank.AliasList(Str(m, m.U32(listPtr)), m.U32(listPtr + 4),
                m.I32(listPtr + 16), rows.AsReadOnly()) { SourceAddress = listPtr };
            aliasListCache[key] = captured;
            return captured;
        }
    }

    // SND_GetDuckById (server 007c6490): the newest registered bank's SndDuck row with this id, as an owned capture.
    // The per-frame duck callers resolve the same few ids every frame: the answer per id is kept until the registry changes.
    readonly Dictionary<(long Incarnation, uint Row), T6SndDuck> duckCache = [];
    readonly Dictionary<uint, T6SndDuck?> duckById = [];
    long duckByIdRevision = -1;
    internal T6SndDuck? ResolveDuck(uint id)
    {
        lock (gate)
        {
            if (shutdown || producerStopped) return null;
            if (duckByIdRevision != Registry.Revision) { duckById.Clear(); duckByIdRevision = Registry.Revision; }
            if (duckById.TryGetValue(id, out var known)) return known;
            T6SndDuck? captured = null;
            if (Registry.Duck(id) is { } found)
            {
                var (bank, row) = found;
                var key = (bank.Incarnation, row);
                if (!duckCache.TryGetValue(key, out captured))
                    duckCache[key] = captured = T6SndDuck.Capture(bank.Memory, row, bank.Incarnation);
            }
            duckById[id] = captured;
            return captured;
        }
    }

    // SND_GetRadverb (server 007c63e0, snd_bank.cpp 1081-1128): the newest bank's SndRadverb row with this id, else the
    // "default" row, captured by value. Kept per id until the registry changes.
    readonly Dictionary<uint, T6SndMix.RadverbRow?> radverbById = [];
    long radverbByIdRevision = -1;
    internal T6SndMix.RadverbRow? ResolveRadverb(uint id)
    {
        lock (gate)
        {
            if (shutdown || producerStopped) return null;
            if (radverbByIdRevision != Registry.Revision) { radverbById.Clear(); radverbByIdRevision = Registry.Revision; }
            if (radverbById.TryGetValue(id, out var known)) return known;
            T6SndMix.RadverbRow? captured = null;
            var found = Registry.Radverb(id);
            if (found == null && id != T6SndDuckSystem.DefaultHash) found = Registry.Radverb(T6SndDuckSystem.DefaultHash);
            if (found is { } hit)
            {
                var m = hit.Bank.Memory;
                uint r = hit.Radverb;
                float F(int offset) => m.F32(r + (uint)offset);
                captured = new T6SndMix.RadverbRow(m.U32(r + (uint)L.SndRadverb.id), F(L.SndRadverb.smoothing),
                    F(L.SndRadverb.earlyTime), F(L.SndRadverb.lateTime), F(L.SndRadverb.earlyGain), F(L.SndRadverb.lateGain),
                    F(L.SndRadverb.returnGain), F(L.SndRadverb.earlyLpf), F(L.SndRadverb.lateLpf), F(L.SndRadverb.inputLpf),
                    F(L.SndRadverb.dampLpf), F(L.SndRadverb.wallReflect), F(L.SndRadverb.dryGain), F(L.SndRadverb.earlySize),
                    F(L.SndRadverb.lateSize), F(L.SndRadverb.diffusion), F(L.SndRadverb.returnHighpass));
            }
            radverbById[id] = captured;
            return captured;
        }
    }

    // SND_BankUnload's duck pass needs to know whether a duck row's bank is still registered.
    internal bool BankIncarnationLive(long incarnation)
    {
        lock (gate) return !shutdown && Registry.BankIncarnationLive(incarnation);
    }

    internal T6SndBank.Sample? ResolveSample(uint assetId, uint assetType)
    {
        lock (gate)
        {
            if (shutdown || producerStopped || assetId == 0) return null;
            try
            {
                if (assetType == 2)
                {
                    if (Banks.ReadExternalSample(assetId, streamed: true) is { } streamed) return streamed;
                    if (Resolver.Resident(assetId) is { } resFallback) return resFallback.Sample;
                    return Banks.ReadExternalSample(assetId, streamed: false);
                }
                if (Resolver.Resident(assetId) is { } resident) return resident.Sample;
                if (Banks.ReadExternalSample(assetId, streamed: false) is { } loaded) return loaded;
                return Banks.ReadExternalSample(assetId, streamed: true);
            }
            catch
            {
                return null;
            }
        }
    }
    internal bool TryResolveSampleOrStartAsync(uint assetId, uint assetType,
        out T6SndBank.Sample? residentSample,
        out Task<T6SndBank.Sample?>? externalReadTask,
        CancellationToken cancellation = default)
    {
        residentSample = null;
        externalReadTask = null;
        lock (gate)
        {
            if (shutdown || producerStopped || assetId == 0) return false;
            try
            {
                if (assetType == 2)
                {
                    if (Banks.TryStartExternalSampleRead(assetId, streamed: true, cancellation) is { } streamedTask)
                    {
                        externalReadTask = streamedTask;
                        return true;
                    }
                    if (Resolver.Resident(assetId) is { } resFallback)
                    {
                        residentSample = resFallback.Sample;
                        return true;
                    }
                    if (Banks.TryStartExternalSampleRead(assetId, streamed: false, cancellation) is { } loadedTask)
                    {
                        externalReadTask = loadedTask;
                        return true;
                    }
                    return false;
                }
                if (Resolver.Resident(assetId) is { } resident)
                {
                    residentSample = resident.Sample;
                    return true;
                }
                if (Banks.TryStartExternalSampleRead(assetId, streamed: false, cancellation) is { } loaded)
                {
                    externalReadTask = loaded;
                    return true;
                }
                if (Banks.TryStartExternalSampleRead(assetId, streamed: true, cancellation) is { } streamed)
                {
                    externalReadTask = streamed;
                    return true;
                }
                return false;
            }
            catch
            {
                return false;
            }
        }
    }
    internal static bool ShouldInit(int dedicated,bool noSound)=>dedicated==0&&!noSound;
    internal static T6SndDatabaseSession? Acquire(XAssetDatabase database,int dedicated,bool noSound)
    {
        lock(acquisitionGate)
        {
            bool enabled=ShouldInit(dedicated,noSound);
            database.ConfigureClientSoundAssetRegistration(enabled);
            return enabled?sessions.GetValue(database,db=>new(db)):null;
        }
    }
    internal static bool TryGet(XAssetDatabase database,out T6SndDatabaseSession? session)=>sessions.TryGetValue(database,out session);
    T6SndDatabaseSession(XAssetDatabase db)
    {
        database=db;
        Emitters = new(() => DeviceInitialized);
        if(db.ClientAssetRetirementFence!=null)throw new InvalidOperationException("Source database already has a sound retirement owner.");
        cursor=db.ClaimClientAssetConsumer();Resolver=new(Registry);Banks=new(Registry,Resolver,db.InstallRoot,gate);
        cursor.RegisterPublicationCheckpoint(ConsumePublicationPrefix);
        db.ClientAssetRetirementFence=Fence;
        db.WaitForLoadingBanks=WaitForLoadingBanks;
    }
    internal bool HasDriverGlobals{get{lock(gate)return Registry.Globals!=null;}}
    internal long BankStateVersion{get{lock(gate)return unchecked(Registry.Revision+Banks.CompletionVersion);}}

    // ===== g_snd.init as the alias queries and the zone-load bank wait read it (t6zm SND_IsInit 00602ec0: [02e13184]) =====
    // SND_InitAfterGlobals (t6mp 004fed70) leaves it 0 without SndDriverGlobals, else stores SD_Init's device result. A session
    // exists only when SND_ShouldInit (!dedicated && !nosnd). PORT-DIVERGENCE: SD_Init (t6mp 006e9a80, the XAudio2 bring-up) is
    // not ported, so these readers take the result of a retail listen host whose device came up (1); DeviceInitialized stays the
    // separate playback admission (false until the device / command consumer port), which this flag never promotes.
    internal bool SourceInitialized{get{lock(gate)return !shutdown&&!producerStopped&&Registry.Globals!=null;}}

    // ===== t6mp 006bb960 DB_WaitForLoadingBanks (called by DB_LoadXFile after DB_CloseXFile, before IPak_AddPackfilesForZone) =====
    // g_sb.loadGate = 0; while (SND_HasLoadingBanks()) { Sleep(30); g_sb.loadGate = 0; SND_UpdateWait(); } with SND_HasLoadingBanks
    // (007c71e0) = g_snd.init && !g_snd.bankUpdateStatus. The port's update is Pump (receipts, then SND_BankUpdate 0056c3b0), whose
    // result is bankUpdateStatus; it runs before the first test because the port has no sound thread that already updated for the
    // zone's freshly registered banks. Every bank of a loaded zone is therefore READY (7) or ERROR (8) before the zone's caller
    // continues, as on a retail client: soundexists / soundgetplaybacktime never see a bank still loading.
    void WaitForLoadingBanks()
    {
        while(SourceInitialized&&!Pump()){Thread.Sleep(30);T6.Content.T6WindowPump.Service();}
    }

    // ===== t6zm 004c7510 (t6mp 00678410) after the name tests: SND_IsInit && hash != 0 && SND_BankAliasLookup(hash) (t6zm
    // 009120e0, t6mp 00913ea0) != NULL && list->count (+0xc) != 0. The lookup is T6SndBankRegistry.Alias (banks newest first, the
    // bank's alias hash index, READY banks or streamed-type aliases only). =====
    internal bool FindAliasList(uint hash)
    {
        lock(gate)
        {
            if(!SourceInitialized||hash==0)return false;
            var found=Registry.Alias(hash);
            return found.HasValue&&found.Value.Bank.Memory.U32(found.Value.List+12)!=0;
        }
    }

    // ===== t6mp 004796a0 SND_GetPlaybackTime(name) after its SND_HashName (no g_snd.init test) =====
    // -1 without a list. Else over the first min(count, 64) variants (stride 0x60): a variant whose asset id (+0x10) is 0 returns 0
    // at once; a streamed hit (SND_AssetBankFindEntry 0067dd60, streamed lane) is its length + 500 ms, else a resident hit
    // (SND_AssetBankFindLoaded 00651980) its length + 250 ms, else the variant is skipped; the result is the signed maximum.
    internal int GetAliasPlaybackTime(uint hash)
    {
        lock(gate)
        {
            if(hash==0)return -1;
            var found=Registry.Alias(hash);
            if(!found.HasValue)return -1;
            var (bank,list)=found.Value;var m=bank.Memory;
            uint count=m.U32(list+12);if(count>=0x40)count=0x40;
            int best=-1;
            for(uint i=0,offset=0;i<count;++i,offset+=0x60)
            {
                if(offset>=0x1800)break;
                uint alias=unchecked(m.U32(list+8)+offset);
                if(alias==0)continue;
                uint assetId=m.U32(alias+16);
                if(assetId==0)return 0;
                int length;
                if(Resolver.FindEntry(assetId,streamed:true) is { } streamed)length=unchecked((int)(LengthMs(streamed)+500));
                else if(Resolver.FindLoaded(assetId) is { } loaded)length=unchecked((int)(LengthMs(loaded)+250));
                else continue;
                if(length>best)best=length;
            }
            return best;
        }
    }

    // ===== t6mp 005a7b60 SND_AssetBankGetLengthMs: frameCount * 1000 (32-bit) / the rate of frameRateIndex (unsigned); an index
    // past 8 divides by zero (005a7c15, #DE). =====
    internal static uint LengthMs(T6SndBank.Entry entry)
    {
        uint rate=T6SndBank.FrameRate(entry.RateIndex);
        if(rate==0)throw new T6.Content.Gsc.GscTrapException(0x005a7c15,$"SND_AssetBankGetLengthMs: frame rate index {entry.RateIndex} divides by zero");
        return unchecked(entry.Frames*1000u)/rate;
    }
    // This capability produces bank readiness only. Actual SD_Init, voice/DSP
    // initialization and a processed device stream must be bound separately.
    internal bool Pump()
    {
        bool ready=false;
        cursor.Synchronize(()=>
        {
            lock(gate)
            {
                ConsumePending();
                ready=shutdown||(!producerStopped&&Banks.Pump());
            }
        });
        return ready;
    }
    void ConsumePending()
    {
        foreach(var receipt in cursor.Pending)
        {
            // Shutdown retires registry ownership inside the pre-unmap fence.
            // Its receipt is acknowledged only after the database committed it.
            if(!(shutdown&&receipt.Transition==XAssetDatabase.ClientAssetTransition.Shutdown&&receipt.Sequence==Registry.LastSequence))
                Registry.Consume(receipt);
            Resolver.Prune();cursor.Acknowledge(receipt.Sequence);
            if(receipt.Transition==XAssetDatabase.ClientAssetTransition.Shutdown)shutdown=true;
        }
    }
    void ConsumePublicationPrefix()
    {
        // Same database -> session lock order as Pump and Fence. No bank
        // readiness work, device work, or future retirement runs on this seam.
        cursor.Synchronize(()=>{lock(gate)ConsumePending();});
    }
    internal void StopProducer()
    {
        cursor.Synchronize(()=>
        {
            lock(gate)
            {
                if(producerStopped||shutdown)return;
                Banks.Dispose();producerStopped=true;
                Emitters.Close();
            }
        });
    }
    bool Fence(XAssetDatabase.ClientAssetReceipt receipt)
    {
        bool admitted=true;
        cursor.Synchronize(()=>
        {
            lock(gate)
            {
                if(shutdown)return;
                ConsumePending();
                playbackRetireCallback?.Invoke();
                aliasListCache.Clear();
                duckCache.Clear();
                duckById.Clear();
                cachedGlobals = null;
                cachedGlobalsIncarnation = -1;
                if(BeforeAssetRetirement?.Invoke(receipt)==false){admitted=false;return;}
                if(receipt.Transition==XAssetDatabase.ClientAssetTransition.Shutdown)
                {Emitters.Close();Banks.Dispose();Registry.Consume(receipt);Resolver.Clear();shutdown=true;return;}
                foreach(var snapshot in new[]{receipt.Asset,receipt.Other})
                {
                    if(snapshot==null)continue;
                    if(!producerStopped)
                        foreach(var asset in Registry.Slots.Where(a=>a?.Header==snapshot.Header).ToArray())Banks.Retire(Registry.Identity(asset!));
                }
            }
        });
        return admitted;
    }
}
