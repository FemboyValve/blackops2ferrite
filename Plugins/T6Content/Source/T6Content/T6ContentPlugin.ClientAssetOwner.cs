using T6.Content.Loader;

namespace T6.Content;

// The provider owns source assets. Client implementations own their consumers;
// no game DSP or engine output policy is implemented by this interface.
internal interface IT6ClientAssetOwner : IDisposable
{
    void Pump(int sourceMilliseconds);
    void Stop();
    void PlayUiSound(int localClientNum, byte[]? alias) { }
    void SetFrontendMusic(byte[] alias) { }
}

public sealed partial class T6ContentPlugin
{
    sealed class ClientAssetRegistration(Func<XAssetDatabase, IT6ClientAssetOwner> factory,
        bool providerFrontEnd) : IDisposable
    {
        internal readonly Func<XAssetDatabase, IT6ClientAssetOwner> Factory = factory;
        internal readonly bool ProviderFrontEnd = providerFrontEnd;
        public void Dispose()
        {
            lock (clientAssetRegistrationGate)
                if (ReferenceEquals(clientAssetRegistration, this)) clientAssetRegistration = null;
        }
    }
    static readonly object clientAssetRegistrationGate = new();
    static ClientAssetRegistration? clientAssetRegistration;
    readonly object clientAssetOwnersGate = new();
    readonly Dictionary<XAssetDatabase, IT6ClientAssetOwner> clientAssetOwners = [];

    internal static IDisposable RegisterClientAssetOwner(
        Func<XAssetDatabase, IT6ClientAssetOwner> factory, bool providerFrontEnd)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ClientAssetRegistration registration;
        lock (clientAssetRegistrationGate)
        {
            if (clientAssetRegistration != null)
                throw new InvalidOperationException("A source client asset factory already owns this plugin generation.");
            registration = new ClientAssetRegistration(factory, providerFrontEnd);
            clientAssetRegistration = registration;
        }
        // Provider Start may precede GameInstance.OnInit. Revisit admission only
        // after publishing the explicit client owner, outside its table lock.
        try
        {
            if (providerFrontEnd) current_?.ResumeDeferredFrontEnd();
            return registration;
        }
        catch { registration.Dispose(); throw; }
    }

    internal static bool HasClientAssetFrontEndRegistration
    {
        get { lock (clientAssetRegistrationGate) return clientAssetRegistration?.ProviderFrontEnd == true; }
    }

    IT6ClientAssetOwner? AttachClientAssetOwner(XAssetDatabase database)
    {
        // The source instance registers before any client zone load. Never hold this
        // table lock while invoking the consumer or its database journal.
        ClientAssetRegistration? registration;
        lock (clientAssetRegistrationGate) registration = clientAssetRegistration;
        if (registration == null)
        {
            // Offline content tooling may load zones without a running client.
            // A live source instance must have established its factory first.
            if (Ferrite.Managed.GameInstance.Current?.GetType().FullName == "T6.Game.T6ClientGameInstance")
                throw new InvalidOperationException("The source client asset owner did not start before zone loading.");
            return null;
        }
        var owner = registration.Factory(database) ??
            throw new InvalidOperationException("The source client asset factory returned no lifetime owner.");
        lock (clientAssetOwnersGate)
        {
            if (!clientAssetOwners.TryAdd(database, owner))
                throw new InvalidOperationException("The source database already has a client lifetime owner.");
        }
        return owner;
    }

    void PumpClientAssetOwner(XAssetDatabase database, int sourceMilliseconds)
    {
        IT6ClientAssetOwner? owner;
        lock (clientAssetOwnersGate) clientAssetOwners.TryGetValue(database, out owner);
        owner?.Pump(sourceMilliseconds);
    }

    void DisposeClientDatabase(XAssetDatabase? database)
    {
        if (database == null) return;
        IT6ClientAssetOwner? owner;
        lock (clientAssetOwnersGate) clientAssetOwners.TryGetValue(database, out owner);
        owner?.Stop();
        // Retain both the database and its owner if its pre-unmap fence rejects
        // shutdown. Deferred releasedDatabase_ follows this same path.
        database.Dispose();
        owner?.Dispose();
        lock (clientAssetOwnersGate) clientAssetOwners.Remove(database);
    }
}
