using System.Numerics;
using System.Text;
using T6.Game;

static class ClientAudioEngineTests
{
    public static void Run()
    {
        int checks = 0;
        void Check(string label, bool condition)
        {
            ++checks;
            if (!condition) throw new Exception($"ClientAudioEngineTests: {label}");
        }

        // Category mapping from BO2 volume group categories to Ferrite ScriptVoices categories.
        Check("category 0 -> effects", T6ClientAudioEngine.MapCategoryName(0, false) == "effects");
        Check("category 1 -> music", T6ClientAudioEngine.MapCategoryName(1, false) == "music");
        Check("category 2 -> dialogue", T6ClientAudioEngine.MapCategoryName(2, false) == "dialogue");
        Check("category 3 (SND_CATEGORY_UI) -> ui", T6ClientAudioEngine.MapCategoryName(3, false) == "ui");
        Check("category 4 (SND_CATEGORY_CINEMATIC) -> cinematic", T6ClientAudioEngine.MapCategoryName(4, false) == "cinematic");
        Check("UI entity overrides category -> ui", T6ClientAudioEngine.MapCategoryName(0, true) == "ui");

        // SD_GetVoiceParam's dry / wet split: the voice gain is the larger level, dry level and sends are relative to it.
        {
            var dryStage = new T6SndMix.Stage("fx", 1f, []);
            var near = T6ClientAudioEngine.WithWetSend(dryStage, 1f, 0.5f, out float nearGain);
            Check("near voice: dry level keeps the gain, wet is a half send", nearGain == 1f && near.Dry == 1f &&
                near.Sends.Length == 1 && near.Sends[0].Bus == T6SndMix.Reverb && near.Sends[0].Level == 0.5f);
            var far = T6ClientAudioEngine.WithWetSend(dryStage, 0f, 0.25f, out float farGain);
            Check("voice past distMax inside distReverbMax is heard wet only", farGain == 0.25f && far.Dry == 0f &&
                far.Sends.Length == 1 && far.Sends[0].Level == 1f);
            var plain = T6ClientAudioEngine.WithWetSend(dryStage, 0.8f, 0f, out float plainGain);
            Check("no wet level leaves the stage and gain unchanged", plainGain == 0.8f && ReferenceEquals(plain.Sends, dryStage.Sends));
            var reverbBus = new T6SndMix.Stage("fx", 0f, [new(T6SndMix.Reverb, 1f)]);
            var bus0 = T6ClientAudioEngine.WithWetSend(reverbBus, 0.6f, 0.9f, out float bus0Gain);
            Check("a reverb-bus voice is not sent twice", bus0Gain == 0.6f && bus0.Sends.Length == 1);
        }

        // Env-effect priority slots (SNDL_SetEnvironmentEffects / SNDL_DeactivateEnvironmentEffects / SND_UpdateRoomEffects).
        {
            var env = new T6SndEnvEffects();
            Check("env slot 0 is the default room at full levels", env.CurrentPriority == 0 && env.Current.Active &&
                env.Current.ReverbId == T6SndDuckSystem.DefaultHash && env.Current.DryLevel == 1f && env.Current.WetLevel == 1f);
            env.Set(1, 0x1234u, 0.5f, 0.25f, 100);
            Check("level slot becomes current", env.CurrentPriority == 1 && env.Current.ReverbId == 0x1234u);
            Check("level slot starts from the current levels", env.Current.DryLevel == 1f && env.Current.WetLevel == 1f);
            env.Update(50f);
            Check("levels ramp per millisecond", MathF.Abs(env.Current.DryLevel - 0.75f) < 1e-5f &&
                MathF.Abs(env.Current.WetLevel - 0.625f) < 1e-5f);
            env.Update(80f);
            Check("levels snap to the goal and stop", env.Current.DryLevel == 0.5f && env.Current.WetLevel == 0.25f &&
                env.Current.DryRate == 0f && env.Current.WetRate == 0f);
            env.Set(2, 0x5678u, 0.2f, 0.9f, 0);
            Check("shellshock slot overrides the level slot at once (fade floored at 1 ms)", env.CurrentPriority == 2);
            env.Update(1f);
            Check("1 ms fade lands", env.Current.DryLevel == 0.2f && env.Current.WetLevel == 0.9f);
            env.Set(1, 0x9999u, 0.7f, 0.7f, 10);
            Check("a lower slot set under an active higher one stays behind it", env.CurrentPriority == 2 &&
                env[1].ReverbId == 0x9999u && env[1].Active);
            env.Deactivate(2, 100);
            Check("deactivating the current slot falls to the next active one", env.CurrentPriority == 1 &&
                env.Current.DryLevel == 0.2f && MathF.Abs(env.Current.DryRate - (0.7f - 0.2f) / 100f) < 1e-7f);
            env.Deactivate(1, 0);
            Check("deactivating the level slot returns to the default room", env.CurrentPriority == 0 &&
                env.Current.DryGoal == 1f);
            env.Update(1f);
            Check("default room restored", env.Current.DryLevel == 1f && env.Current.WetLevel == 1f);
        }

        // Server command parsing for 'B' (PlayLocalSound) and 'C' (StopLocalSound).
        Check("parse B command", T6ClientConnection.TryParseLocalSoundCommand("B \"uin_level_up\"", out bool stop1, out string a1) && !stop1 && a1 == "uin_level_up");
        Check("parse C command", T6ClientConnection.TryParseLocalSoundCommand("C mus_victory", out bool stop2, out string a2) && stop2 && a2 == "mus_victory");
        Check("ignore non-sound command", !T6ClientConnection.TryParseLocalSoundCommand("o default 0", out _, out _));

        // Numeric alias hash parsing (ScrCmd_PlayLocalSound sends "B <signed int32 hash>").
        uint expectedHash = unchecked((uint)-123456789);
        Check("parse negative numeric alias hash", T6ClientAudioEngine.TryParseLocalSoundAliasHash("-123456789", out uint parsedNeg) && parsedNeg == expectedHash);
        Check("parse positive numeric alias hash", T6ClientAudioEngine.TryParseLocalSoundAliasHash("42", out uint parsedPos) && parsedPos == 42u);
        Check("non-numeric alias name is not treated as hash", !T6ClientAudioEngine.TryParseLocalSoundAliasHash("uin_level_up", out _));

        // Announcer group lookup (SND_InitAfterGlobals: I_stricmp("grp_announcer", group.name) == 0).
        var driverWithAnnouncer = new T6SndDriverCapture.Driver("test",
            [
                new T6SndDriverCapture.Group("grp_master", "", 1, uint.MaxValue, 0, 0x7fff, 0x7fff),
                new T6SndDriverCapture.Group("grp_announcer", "grp_master", 2, 0, 2, 0x7fff, 0x7fff),
            ],
            [], [], [], [], [], [], []);
        Check("ResolveAnnouncerGroupIndex finds grp_announcer", T6ClientAudioEngine.ResolveAnnouncerGroupIndex(driverWithAnnouncer) == 1);
        Check("ResolveAnnouncerGroupIndex returns -1 for null driver", T6ClientAudioEngine.ResolveAnnouncerGroupIndex(null) == -1);

        // T6ClientAudioContext delegates when PlayOneShotHandler is bound and still traps when unbound.
        var ctx = new T6ClientAudioContext(() => true);
        int received = 0;
        ctx.PlayOneShotHandler = req => { received++; return 42; };
        Check("PlayOneShot delegates to bound handler", ctx.PlayOneShot(new(0, 1022, 99, Vector3.Zero, 0, 1f)) == 42 && received == 1);
        Check("PlayOneShot still rejects alias 0", ctx.PlayOneShot(new(0, 1022, 0, Vector3.Zero, 0, 1f)) == -1 && received == 1);

        int published = 0;
        ctx.PublishCommandHandler = _ => published++;
        ctx.RequirePublisher(0x007bf720);
        Check("RequirePublisher delegates when bound", published == 1);

        // Group / ambient / health / level-fade "snapshots" are sound ducks (SndDuckTests), not named mix snapshots.

        // Retail cgMedia sound alias hashes (mantle, DTP, slide, charge-shot).
        Check("DtpSurfaceTypeNames has 9 entries", T6CgMediaSounds.DtpSurfaceTypeNames.Length == 9 && T6CgMediaSounds.DtpSurfaceTypeNames[0] == "default" && T6CgMediaSounds.DtpSurfaceTypeNames[8] == "mud");
        Check("DtpLandSound concrete player", T6CgMediaSounds.DtpLandSound(2, true) == T6CgMediaSounds.Hash("fly_dtp_land_plr_concrete"));
        Check("DtpLandSound concrete npc", T6CgMediaSounds.DtpLandSound(2, false) == T6CgMediaSounds.Hash("fly_dtp_land_npc_concrete"));
        Check("DtpSlideLoopSound wood player", T6CgMediaSounds.DtpSlideLoopSound(3, true) == T6CgMediaSounds.Hash("fly_dtp_slide_loop_plr_wood"));
        Check("PlayerSlideStartSound grass npc", T6CgMediaSounds.PlayerSlideStartSound(7, false) == T6CgMediaSounds.Hash("fly_pslide_loop_npc_grass"));
        Check("PlayerSlideStopSound metal player", T6CgMediaSounds.PlayerSlideStopSound(1, true) == T6CgMediaSounds.Hash("fly_pslide_stop_plr_metal"));
        Check("DtpLandSound out of range -> 0", T6CgMediaSounds.DtpLandSound(9, true) == 0);
        Check("ChargeShotBulletQueue index 0 -> plr_1", T6CgMediaSounds.ChargeShotBulletQueue(0) == T6CgMediaSounds.Hash("wpn_metalstormsnp_charge_plr_1"));
        Check("ChargeShotBulletQueue index 4 -> plr_5", T6CgMediaSounds.ChargeShotBulletQueue(4) == T6CgMediaSounds.Hash("wpn_metalstormsnp_charge_plr_5"));
        Check("ChargeShotBulletQueue out of range -> 0", T6CgMediaSounds.ChargeShotBulletQueue(5) == 0);

        // Multi-channel stereo downmix routing (e.g. 4-channel quad and 6-channel 5.1 music stems).
        Span<Ferrite.Managed.AudioStereoGain> quad = stackalloc Ferrite.Managed.AudioStereoGain[4];
        T6ClientAudioEngine.BuildDownmixGains(quad);
        Check("quad downmix routes FL/RL to left and FR/RR to right",
            quad[0].Left > 0.7f && quad[0].Right == 0f &&
            quad[1].Left == 0f && quad[1].Right > 0.7f &&
            quad[2].Left > 0.7f && quad[2].Right == 0f &&
            quad[3].Left == 0f && quad[3].Right > 0.7f);
        Span<Ferrite.Managed.AudioStereoGain> surround = stackalloc Ferrite.Managed.AudioStereoGain[6];
        T6ClientAudioEngine.BuildDownmixGains(surround);
        Check("5.1 downmix routes center to both channels",
            surround[2].Left == 0.5f && surround[2].Right == 0.5f &&
            surround[4].Left == 0.5f && surround[5].Right == 0.5f);

        // Encoded stream eligibility for FLAC16 .sabs bank entries (TryOpenStream + TryPlayStream).
        Check("2D stereo FLAC16 .sabs streams when EncodedStreams is available",
            T6ClientAudioEngine.CanPlayEncodedStream(Ferrite.Managed.AudioFeatures.EncodedStreams, 2, T6SndBank.Codec.Flac16, 2, is3D: false));
        Check("2D mono FLAC16 .sabs streams when EncodedStreams is available",
            T6ClientAudioEngine.CanPlayEncodedStream(Ferrite.Managed.AudioFeatures.EncodedStreams, 2, T6SndBank.Codec.Flac16, 1, is3D: false));
        Check("resident FLAC16 (AssetType 1) stays on TryImport",
            !T6ClientAudioEngine.CanPlayEncodedStream(Ferrite.Managed.AudioFeatures.EncodedStreams, 1, T6SndBank.Codec.Flac16, 2, is3D: false));
        Check("PCM16 .sabs stays on TryImport",
            !T6ClientAudioEngine.CanPlayEncodedStream(Ferrite.Managed.AudioFeatures.EncodedStreams, 2, T6SndBank.Codec.Pcm16, 2, is3D: false));
        Check("3D spatial mono .sabs falls back to TryImport (TryPlayAt)",
            !T6ClientAudioEngine.CanPlayEncodedStream(Ferrite.Managed.AudioFeatures.EncodedStreams, 2, T6SndBank.Codec.Flac16, 1, is3D: true));
        Check("multi-channel (>2) .sabs falls back to TryImport (TryPlayRouted)",
            !T6ClientAudioEngine.CanPlayEncodedStream(Ferrite.Managed.AudioFeatures.EncodedStreams, 2, T6SndBank.Codec.Flac16, 6, is3D: false));
        Check("missing EncodedStreams capability falls back to TryImport",
            !T6ClientAudioEngine.CanPlayEncodedStream(Ferrite.Managed.AudioFeatures.ResidentImport, 2, T6SndBank.Codec.Flac16, 2, is3D: false));

        // Pending frontend/loading music must survive Pump() when current banks are ready
        // (e.g. mus_load_<map> requested before common/level sound banks finish loading).
        using (var db = new T6.Content.Loader.XAssetDatabase(Path.GetTempPath(), "english"))
        using (var lifetime = new T6SndClientLifetime(db, dedicated: 0, noSound: false))
        {
            var pendingField = typeof(T6SndClientLifetime).GetField("pendingFrontendMusic",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            byte[] loadMusic = Encoding.Latin1.GetBytes("mus_load_mp_raid");
            lifetime.SetFrontendMusic(loadMusic);
            lifetime.Pump(0);
            lifetime.Pump(16);
            Check("pending loading music survives Pump() while waiting for level sound banks",
                ReferenceEquals(pendingField.GetValue(lifetime), loadMusic));
            lifetime.Stop();
            Check("Stop() clears pending loading music", pendingField.GetValue(lifetime) is null);
        }

        ctx.Clear();
        Check("Clear unbinds all handlers",
            ctx.PlayOneShotHandler is null &&
            ctx.PublishCommandHandler is null &&
            ctx.PlayRandomHandler is null &&
            ctx.StopEntitySoundsHandler is null &&
            ctx.StopEntityAliasHandler is null &&
            ctx.StopEntityLoopHandler is null &&
            ctx.SetLoopStateHandler is null &&
            ctx.PumpEntityLoopHandler is null &&
            ctx.PlayWithNotifyHandler is null &&
            ctx.PlayBattleChatterHandler is null &&
            ctx.SetReverbHandler is null &&
            ctx.DeactivateReverbHandler is null &&
            ctx.SetGroupSnapshotHandler is null &&
            ctx.PlayWhizbyHandler is null);

        VoiceAllocation(Check);
        AsyncExternalSampleLoading(Check);

        Console.WriteLine($"Client audio engine: PASS ({checks} checks).");
    }

    // Retail SND_FindFreeVoice (007c1130) / Snd_GetLowestPriority (007c1030) / SND_UpdateVoice priority.
    static void VoiceAllocation(Action<string, bool> Check)
    {
        const uint Loaded = 0x8000;    // flags0 bits 15-16 == 1: lanes 10..67
        const uint Streamed = 0x10000; // any other value: lanes 0..9
        static T6SndBank.Alias PriorityAlias(uint flags0, byte minThreshold, byte maxThreshold, byte minPriority, byte maxPriority,
            ushort startDelay = 0)
        {
            byte[] p = new byte[44];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(2), startDelay);
            p[34] = minThreshold; p[35] = maxThreshold; p[38] = minPriority; p[39] = maxPriority;
            return new("fixture", 1, "", "", 1, "", flags0, 0, 0, 0, 0, 0, 0, p);
        }
        int n = T6SndSpatialPolicy.VoiceCount;
        Check("retail voice table has 0x44 lanes", n == 68);
        Check("loaded aliases use lanes 10..67", T6SndSpatialPolicy.VoiceRange(Loaded) == (10, 58));
        Check("streamed aliases use lanes 0..9", T6SndSpatialPolicy.VoiceRange(Streamed) == (0, 10));
        Check("flags0 bits 15-16 == 3 uses lanes 0..9", T6SndSpatialPolicy.VoiceRange(0x18000) == (0, 10));
        Check("flags0 bits 15-16 == 0 uses lanes 0..9", T6SndSpatialPolicy.VoiceRange(0) == (0, 10));

        // A free lane is taken first, even when the range holds stealable low-priority voices.
        bool[] used = new bool[n];
        float[] priorities = new float[n];
        for (int i = 10; i < n; ++i) { used[i] = true; priorities[i] = 1f; }
        used[37] = false;
        var free = T6SndSpatialPolicy.FindFreeVoice(Loaded, 100f, used, priorities);
        Check("first free lane of the range is taken", free.Index == 37 && !free.Steal);
        used[37] = true; used[12] = false;
        Check("lowest free lane wins", T6SndSpatialPolicy.FindFreeVoice(Loaded, 0f, used, priorities) == new T6SndSpatialPolicy.FreeVoice(12, false));
        used[12] = true;

        // Full range: steal the lowest priority only when lowest + 3 < new.
        for (int i = 10; i < n; ++i) priorities[i] = 50f;
        priorities[40] = 20f; priorities[55] = 20f; priorities[11] = 30f;
        var steal = T6SndSpatialPolicy.FindFreeVoice(Loaded, 23.5f, used, priorities);
        Check("full range steals the first lowest-priority lane", steal.Index == 40 && steal.Steal);
        Check("steal needs strictly more than the playing boost",
            T6SndSpatialPolicy.FindFreeVoice(Loaded, 23f, used, priorities) == new T6SndSpatialPolicy.FreeVoice(-1, false));
        Check("a lower request is refused",
            T6SndSpatialPolicy.FindFreeVoice(Loaded, 10f, used, priorities).Index == -1);
        Check("NaN priority is refused", T6SndSpatialPolicy.FindFreeVoice(Loaded, float.NaN, used, priorities).Index == -1);
        Check("lanes reserved without a voice are never stolen",
            T6SndSpatialPolicy.FindFreeVoice(Loaded, 1e9f, used, Enumerable.Repeat(float.PositiveInfinity, n).ToArray()).Index == -1);

        // The two ranges stay separate: a full streamed range is not relieved by free loaded lanes, and the
        // loaded range never steals from the streamed range.
        bool[] streamedFull = new bool[n];
        float[] streamedPriorities = new float[n];
        for (int i = 0; i < 10; ++i) { streamedFull[i] = true; streamedPriorities[i] = 40f; }
        streamedPriorities[3] = 5f;
        Check("full streamed range refuses despite free loaded lanes",
            T6SndSpatialPolicy.FindFreeVoice(Streamed, 7f, streamedFull, streamedPriorities).Index == -1);
        Check("streamed range steals only its own lowest lane",
            T6SndSpatialPolicy.FindFreeVoice(Streamed, 9f, streamedFull, streamedPriorities) == new T6SndSpatialPolicy.FreeVoice(3, true));
        Check("loaded range takes lane 10 while lanes 0..9 are full",
            T6SndSpatialPolicy.FindFreeVoice(Loaded, 0f, streamedFull, streamedPriorities) == new T6SndSpatialPolicy.FreeVoice(10, false));
        bool[] loadedFull = new bool[n];
        for (int i = 10; i < n; ++i) loadedFull[i] = true;
        float[] loadedPriorities = Enumerable.Repeat(60f, n).ToArray();
        loadedPriorities[0] = 0f;
        Check("loaded range ignores a low streamed lane and refuses",
            T6SndSpatialPolicy.FindFreeVoice(Loaded, 62f, loadedFull, loadedPriorities).Index == -1);
        Check("streamed range uses lane 0 while 10..67 are full",
            T6SndSpatialPolicy.FindFreeVoice(Streamed, 0f, loadedFull, loadedPriorities) == new T6SndSpatialPolicy.FreeVoice(0, false));

        // Snd_GetGlobalPriority (007cf740): min priority at/below the low threshold, max at/above the high one, lerp between.
        var alias = PriorityAlias(Loaded | 2, 51, 204, 10, 90);
        Check("priority at the low threshold is minPriority", T6SndSpatialPolicy.Priority(alias, 51 * BitConverter.UInt32BitsToSingle(0x3b808081)) == 10f);
        Check("priority below the low threshold is minPriority", T6SndSpatialPolicy.Priority(alias, 0f) == 10f);
        Check("priority at the high threshold is maxPriority", T6SndSpatialPolicy.Priority(alias, 1f) == 90f);
        Check("priority lerps between thresholds", MathF.Abs(T6SndSpatialPolicy.Priority(alias, 0.5f) - 50.0f) < 1e-3f);
        Check("equal thresholds above the threshold give maxPriority", T6SndSpatialPolicy.Priority(PriorityAlias(Loaded | 2, 100, 100, 10, 90), 0.5f) == 90f);
        // SND_UpdateVoice: an inaudible voice (dry and wet below 1.52879e-05) without start delay plays at half priority.
        Check("audible voice keeps its priority", T6SndSpatialPolicy.PlayingPriority(alias, 1f, 0.5f, 0f) == 90f);
        Check("inaudible voice plays at half priority", T6SndSpatialPolicy.PlayingPriority(alias, 1f, 0f, 1e-6f) == 45f);
        Check("wet-only voice keeps its priority", T6SndSpatialPolicy.PlayingPriority(alias, 1f, 0f, 0.1f) == 90f);
        Check("delayed inaudible voice keeps its priority",
            T6SndSpatialPolicy.PlayingPriority(PriorityAlias(Loaded | 2, 51, 204, 10, 90, startDelay: 100), 1f, 0f, 0f) == 90f);
    }

    static void AsyncExternalSampleLoading(Action<string, bool> Check)
    {
        static T6ClientAudioEngine.PendingPlayRequest MakeRequest(uint assetId, int entity)
        {
            var alias = new T6SndBank.Alias("fixture", 1, "", "", assetId, "", 0, 0, 0, 0, 0, 0, 0, new byte[44]);
            return new T6ClientAudioEngine.PendingPlayRequest
            {
                AliasHash = 0x1234u,
                Alias = alias,
                Entity = entity,
                Position = Vector3.Zero,
                VolumeStart = 1f,
                Force2D = true,
                FollowEntity = false,
                IsUi = false,
                Depth = 0,
                ForceLoop = false,
                FadeInMs = 0,
                SecondaryId = -1,
                Timestamp = System.Diagnostics.Stopwatch.GetTimestamp(),
            };
        }

        // 1. Deduplication by assetId: multiple requests while in-flight attach to the single read.
        using (var loader = new T6ClientAudioEngine.ExternalSampleLoader())
        {
            var tcs = new TaskCompletionSource<T6SndBank.Sample?>(TaskCreationOptions.RunContinuationsAsynchronously);
            Check("first request does not attach before tracking", !loader.TryAttachToPending(100u, MakeRequest(100u, 1)));
            Check("first request tracks in-flight read", loader.TryTrack(100u, 2u, tcs.Task, MakeRequest(100u, 1)));
            Check("second request for same assetId deduplicates", loader.TryAttachToPending(100u, MakeRequest(100u, 2)));
            Check("third request for same assetId deduplicates", loader.TryAttachToPending(100u, MakeRequest(100u, 3)));
            Check("only one in-flight load tracked for deduplicated assetId", loader.PendingCount == 1);

            var sample = new T6SndBank.Sample(new T6SndBank.Entry(100u, 4, 0, 2, 6, 1, 0, 0), T6SndBank.Codec.Pcm16, "fixture:64", new byte[4]);
            tcs.SetResult(sample);

            int drained = 0;
            int coalescedRequests = 0;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (drained == 0 && sw.ElapsedMilliseconds < 2000)
            {
                drained += loader.DrainCompleted(4, c =>
                {
                    coalescedRequests = c.Requests.Length;
                    Check("completed payload matches sample", ReferenceEquals(c.Sample, sample));
                });
                if (drained == 0) Thread.Sleep(1);
            }
            Check("deduplicated read completes once with all 3 coalesced requests",
                drained == 1 && coalescedRequests == 3 && loader.PendingCount == 0);
        }

        // 2. Per-frame drain cap (at most 4 per frame).
        using (var loader = new T6ClientAudioEngine.ExternalSampleLoader())
        {
            for (uint i = 1; i <= 6; ++i)
            {
                var sample = new T6SndBank.Sample(new T6SndBank.Entry(i, 4, 0, 2, 6, 1, 0, 0), T6SndBank.Codec.Pcm16, $"fixture:{i}", new byte[4]);
                Check($"track completed asset {i}", loader.TryTrack(i, 2u, Task.FromResult<T6SndBank.Sample?>(sample), MakeRequest(i, (int)i)));
            }
            int firstFrame = loader.DrainCompleted(4, _ => { });
            int secondFrame = loader.DrainCompleted(4, _ => { });
            Check("DrainCompleted respects per-frame cap of 4", firstFrame == 4 && secondFrame == 2);
        }

        // 3. Clean cancellation and drain on Reset() and Dispose().
        {
            var loader = new T6ClientAudioEngine.ExternalSampleLoader();
            var resetToken = loader.Token;
            var resetStarted = new ManualResetEventSlim(false);
            var resetObservedCancel = 0;
            var resetTask = Task.Run<T6SndBank.Sample?>(() =>
            {
                resetStarted.Set();
                resetToken.WaitHandle.WaitOne(2000);
                if (resetToken.IsCancellationRequested)
                    Interlocked.Exchange(ref resetObservedCancel, 1);
                return (T6SndBank.Sample?)null;
            });
            Check("track task before Reset", loader.TryTrack(200u, 2u, resetTask, MakeRequest(200u, 1)));
            resetStarted.Wait(2000);
            loader.Reset();
            Check("Reset cancels and drains in-flight task cleanly",
                Volatile.Read(ref resetObservedCancel) == 1 && loader.PendingCount == 0 && loader.DrainCompleted(4, _ => { }) == 0);

            var disposeToken = loader.Token;
            var disposeStarted = new ManualResetEventSlim(false);
            var disposeObservedCancel = 0;
            var disposeTask = Task.Run<T6SndBank.Sample?>(() =>
            {
                disposeStarted.Set();
                disposeToken.WaitHandle.WaitOne(2000);
                if (disposeToken.IsCancellationRequested)
                    Interlocked.Exchange(ref disposeObservedCancel, 1);
                return (T6SndBank.Sample?)null;
            });
            Check("track task before Dispose", loader.TryTrack(201u, 2u, disposeTask, MakeRequest(201u, 1)));
            disposeStarted.Wait(2000);
            loader.Dispose();
            int afterDisposeCallbacks = 0;
            Check("Dispose cancels and drains in-flight task with no post-dispose callbacks",
                Volatile.Read(ref disposeObservedCancel) == 1 && loader.PendingCount == 0 &&
                loader.DrainCompleted(4, _ => ++afterDisposeCallbacks) == 0 && afterDisposeCallbacks == 0);
            Check("TryTrack after Dispose returns false",
                !loader.TryTrack(202u, 2u, Task.FromResult<T6SndBank.Sample?>(null), MakeRequest(202u, 1)));
            resetStarted.Dispose();
            disposeStarted.Dispose();
        }
    }
}
