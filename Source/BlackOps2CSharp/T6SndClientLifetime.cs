using Ferrite.Managed;
using T6.Content;
using T6.Content.Loader;

namespace T6.Game;

// Source session, not a world actor. Bank readiness is independent of SD_Init.
internal sealed class T6SndClientLifetime : IT6ClientAssetOwner
{
    internal T6SndDatabaseSession? Session { get; private set; }
    internal XAssetDatabase Database { get; }
    internal T6ClientAudioEngine? AudioEngine { get; private set; }
    readonly Action<T6SndClientLifetime>? closed;
    int stopped, disposed;
    bool audioInitAttempted;
    byte[]? pendingFrontendMusic;
    long pendingMusicLastAttemptVersion = -1;
    internal bool DeviceInitialized => Session?.DeviceInitialized == true;
    internal string OutputAdmission => AudioEngine is { IsAvailable: true }
        ? "Initialized on Ferrite Engine.Audio"
        : "Uninitialized: waiting for Ferrite Engine.Audio and driver globals";
    internal T6SndClientLifetime(XAssetDatabase database, int dedicated, bool noSound,
        Action<T6SndClientLifetime>? closed = null)
    {
        Database = database;
        this.closed = closed;
        Session = T6SndDatabaseSession.Acquire(database, dedicated, noSound);
        if (Session != null) Session.BeforeAssetRetirement = BeforeRetirement;
    }
    public void PlayUiSound(int localClientNum, byte[]? aliasBytes)
    {
        TryInitAudioEngine();
        AudioEngine?.PlayUiSound(localClientNum, aliasBytes);
    }
    public void SetFrontendMusic(byte[] aliasBytes)
    {
        if (Volatile.Read(ref stopped) != 0 || Session is null) return;
        pendingFrontendMusic = aliasBytes;
        pendingMusicLastAttemptVersion = -1;
        TryInitAudioEngine();
        ApplyPendingMusic();
    }
    void ApplyPendingMusic()
    {
        if (AudioEngine is not { } engine || Session is not { } session || pendingFrontendMusic is not { } music)
            return;
        long version = session.BankStateVersion;
        if (version == pendingMusicLastAttemptVersion)
            return;
        // Keep the requested track pending across bank loads (e.g. loading screen music
        // requested before common/level sound banks finish loading) until it starts or a
        // later SetFrontendMusic call (such as CL_FirstSnapshot clearing it) supersedes it.
        if (engine.SetFrontendMusic(music, logFailure: false))
        {
            pendingFrontendMusic = null;
            pendingMusicLastAttemptVersion = -1;
        }
        else
        {
            pendingMusicLastAttemptVersion = version;
        }
    }
    void TryInitAudioEngine()
    {
        if (audioInitAttempted || Volatile.Read(ref stopped) != 0) return;
        if (Session is not { HasDriverGlobals: true } session || !Engine.IsAvailable) return;
        audioInitAttempted = true;
        var engine = new T6ClientAudioEngine(Engine.Audio, session, Engine.Log);
        if (engine.IsAvailable)
            AudioEngine = engine;
        else
            engine.Dispose();
    }
    public void Pump(int sourceMilliseconds)
    {
        if (Volatile.Read(ref stopped) != 0) return;
        // Pump consumes the acknowledged source command journal before bank
        // state advances, including while output initialization is false.
        Session?.Pump();
        TryInitAudioEngine();
        ApplyPendingMusic();
        if (AudioEngine is { } engine && !Engine.HasWorld)
        {
            // No world: no clip map for the sound occlusion traces.
            engine.SightTrace = null;
            engine.UpdateFrame(null);
        }
    }
    bool BeforeRetirement(XAssetDatabase.ClientAssetReceipt receipt)
    {
        // When a live playback owner is attached, T6SndDatabaseSession.Fence invokes
        // its retirement callback before calling this gate; otherwise require DeviceInitialized == false.
        return Session?.HasPlaybackRetirementFence == true || !DeviceInitialized;
    }
    public void Stop()
    {
        // Actual source workers join under the session's database ownership
        // boundary. The DB fence survives this call until actual DB shutdown.
        if (Volatile.Read(ref stopped) != 0) return;
        AudioEngine?.Dispose();
        AudioEngine = null;
        pendingFrontendMusic = null;
        pendingMusicLastAttemptVersion = -1;
        Session?.StopProducer();
        Volatile.Write(ref stopped, 1);
    }
    public void Dispose()
    {
        Stop();
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        Session = null;
        closed?.Invoke(this);
    }
}
