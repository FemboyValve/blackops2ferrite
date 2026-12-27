namespace T6.Content;

public sealed partial class T6ContentPlugin
{
    sealed class ApplicationModeRegistration(IT6ApplicationModeOwner owner) : IDisposable
    {
        internal readonly IT6ApplicationModeOwner Owner = owner;
        public void Dispose()
        {
            lock (applicationModeRegistrationGate)
                if (ReferenceEquals(applicationModeRegistration, this))
                    applicationModeRegistration = null;
        }
    }

    static readonly object applicationModeRegistrationGate = new();
    static ApplicationModeRegistration? applicationModeRegistration;

    /// <summary>Makes the remote client driver of a new client host (the `connect` command, task G2 C1). The game module sets it while its
    /// game instance lives; null leaves `connect` a loud trap.</summary>
    internal static Func<T6.Content.LuiCod.LuiCodHost, T6.Content.LuiCod.ILuiCodRemoteClient?>? RemoteClientDriverFactory { get; set; }

    internal static IDisposable RegisterApplicationModeOwner(IT6ApplicationModeOwner owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        lock (applicationModeRegistrationGate)
        {
            if (applicationModeRegistration is not null)
                throw new InvalidOperationException("An application mode owner is already registered.");
            return applicationModeRegistration = new ApplicationModeRegistration(owner);
        }
    }

    internal static IT6ApplicationModeOwner? ApplicationModeOwner
    {
        get { lock (applicationModeRegistrationGate) return applicationModeRegistration?.Owner; }
    }
}
