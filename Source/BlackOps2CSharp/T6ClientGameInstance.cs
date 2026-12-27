using System.Runtime.InteropServices;
using Ferrite.Managed;
using T6.Content;
using T6.Content.Loader;

namespace T6.Game;

public sealed class T6ClientGameInstance : GameInstance
{
    readonly object gate = new();
    readonly List<T6SndClientLifetime> soundOwners = [];
    IDisposable? registration;
    IDisposable? modeRegistration;
    public T6FrontendModeController FrontendModeController { get; } = new();
    bool stopping;
    bool noSound;
    protected override void OnInit()
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(T6ContentPlugin.StaticInspectionMapVariable)))
            throw new InvalidOperationException("Static inspection requires BlackOps2Inspection.femproj; gameplay startup is forbidden.");
        // Neutral managed client services run only for a client host. Native
        // provider HostMode is not consulted: its current transport sends zero.
        noSound = SourceNoSound(Environment.CommandLine,
            OperatingSystem.IsWindows() && GetSystemMetrics(0x1000) != 0,
            exitAfterConnectPaths: false);
        T6JitRecorder.StartIfRequested();
        T6AllocRecorder.StartIfRequested();
        T6JitWarmup.Start();                               // compile the first seconds of a match before it starts (T6JitWarmup)
        T6ContentPlugin.RemoteClientDriverFactory = T6RemoteClientDriver.Factory;   // the `connect` command (task C1)
        modeRegistration = T6ContentPlugin.RegisterApplicationModeOwner(FrontendModeController);
        try { registration = T6ContentPlugin.RegisterClientAssetOwner(CreateOwner, providerFrontEnd: true); }
        catch
        {
            modeRegistration.Dispose(); modeRegistration = null; throw;
        }
    }
    internal T6ClientAudioEngine? AudioEngineFor(XAssetDatabase database)
    {
        lock (gate) return soundOwners.Find(owner => ReferenceEquals(owner.Database, database))?.AudioEngine;
    }
    IT6ClientAssetOwner CreateOwner(XAssetDatabase database)
    {
        lock (gate)
        {
            if (stopping) throw new InvalidOperationException("Source client shutdown forbids new databases.");
            var owner = new T6SndClientLifetime(database, dedicated: 0, noSound,
                closed: owner => { lock (gate) soundOwners.Remove(owner); });
            soundOwners.Add(owner);
            return owner;
        }
    }
    protected override void OnShutdown()
    {
        T6SndClientLifetime[] owners;
        lock (gate) { stopping = true; owners = soundOwners.ToArray(); }
        T6ContentPlugin.RemoteClientDriverFactory = null;
        FrontendModeController.Shutdown();
        // Before Entry.CloseClient unbinds Engine services. Existing plugin DB
        // owners retain their bank-only retirement fence until provider close.
        foreach (var owner in owners) owner.Stop();
        registration?.Dispose();
        registration = null;
        modeRegistration?.Dispose();
        modeRegistration = null;
    }
    internal static bool SourceNoSound(string commandLine, bool remoteSession, bool exitAfterConnectPaths)
    {
        ArgumentNullException.ThrowIfNull(commandLine);
        return exitAfterConnectPaths || remoteSession ||
            commandLine.Contains("nosnd", StringComparison.OrdinalIgnoreCase);
    }
    [DllImport("user32.dll")]
    static extern int GetSystemMetrics(int index);
}
