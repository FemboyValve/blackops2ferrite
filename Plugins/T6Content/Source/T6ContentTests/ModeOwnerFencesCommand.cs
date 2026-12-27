using System.Reflection;
using T6.Content;
using T6.Content.Loader;

internal static class ModeOwnerFencesCommand
{
    const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    sealed class Owner(XAssetDatabase database, List<string> order) : IT6ClientAssetOwner
    {
        internal bool RejectStop;
        internal bool RejectDispose;
        internal int Disposals;
        public void Pump(int sourceMilliseconds) { }
        public void Stop()
        {
            order.Add("stop");
            if (RejectStop) throw new InvalidOperationException("Injected source bank stop fence");
        }
        public void Dispose()
        {
            if (database.Memory.MappedBytes != 0)
                throw new InvalidOperationException("Owner disposal preceded database unmap");
            order.Add("owner-dispose");
            if (RejectDispose) throw new InvalidOperationException("Injected final owner dispose fence");
            ++Disposals;
        }
    }

    internal static int Run()
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
            ++checks;
        }
        object? Field(T6ContentPlugin plugin, string name) =>
            typeof(T6ContentPlugin).GetField(name, Private)!.GetValue(plugin);
        void Set(T6ContentPlugin plugin, string name, object? value) =>
            typeof(T6ContentPlugin).GetField(name, Private)!.SetValue(plugin, value);
        void Invoke(T6ContentPlugin plugin, string name) =>
            typeof(T6ContentPlugin).GetMethod(name, Private)!.Invoke(plugin, null);
        void Fails(Action operation, string message)
        {
            bool failed = false;
            try { operation(); }
            catch (TargetInvocationException error) when (error.InnerException is InvalidOperationException)
            { failed = true; }
            Check(failed, message);
        }
        foreach (bool deferred in new[] { false, true })
        {
            using var database = new XAssetDatabase(Path.GetTempPath(), "english");
            using var images = new T6ImageSource(Path.GetTempPath(), "english");
            database.Memory.Map(0x1000, 0x1000, "mode retirement ownership fixture");
            database.ConfigureClientSoundAssetRegistration(true);
            var order = new List<string>();
            var owner = new Owner(database, order);
            var plugin = new T6ContentPlugin();
            using var registration = T6ContentPlugin.RegisterClientAssetOwner(_ => owner, false);
            typeof(T6ContentPlugin).GetMethod("AttachClientAssetOwner", Private)!.Invoke(plugin, [database]);
            string dbField = deferred ? "releasedDatabase_" : "database_";
            string imageField = deferred ? "releasedImages_" : "images_";
            string close = deferred ? "DisposeClient" : "ReleaseDatabase";
            Set(plugin, dbField, database);
            Set(plugin, imageField, images);
            var owners = (Dictionary<XAssetDatabase, IT6ClientAssetOwner>)Field(plugin, "clientAssetOwners")!;
            bool rejectUnmap = false;
            database.ClientAssetRetirementFence = receipt =>
            {
                order.Add("database-fence");
                Check(database.Memory.MappedBytes == 0x1000 && receipt.Transition ==
                    XAssetDatabase.ClientAssetTransition.Shutdown, "database fence precedes source-memory unmap");
                return !rejectUnmap;
            };
            owner.RejectStop = true;
            Fails(() => Invoke(plugin, close), "bank stop failure propagates through actual plugin retirement");
            Check(ReferenceEquals(Field(plugin, dbField), database) && ReferenceEquals(Field(plugin, imageField), images) &&
                owners.TryGetValue(database, out var retained) && ReferenceEquals(retained, owner) &&
                database.Memory.MappedBytes == 0x1000 && order.SequenceEqual(new[] { "stop" }),
                "failed bank stop retains database, images, owner and mapped source bytes");
            owner.RejectStop = false;
            rejectUnmap = true;
            order.Clear();
            Fails(() => Invoke(plugin, close), "database pre-unmap fence failure propagates");
            Check(ReferenceEquals(Field(plugin, dbField), database) && ReferenceEquals(Field(plugin, imageField), images) &&
                owners.ContainsKey(database) && database.Memory.MappedBytes == 0x1000 && owner.Disposals == 0 &&
                order.SequenceEqual(new[] { "stop", "database-fence" }),
                "failed database fence retains all fields without invoking final owner disposal");
            rejectUnmap = false;
            owner.RejectDispose = true;
            order.Clear();
            Fails(() => Invoke(plugin, close), "post-unmap owner failure remains explicit and retryable");
            Check(ReferenceEquals(Field(plugin, dbField), database) && ReferenceEquals(Field(plugin, imageField), images) &&
                owners.ContainsKey(database) && database.Memory.MappedBytes == 0 &&
                order.SequenceEqual(new[] { "stop", "database-fence", "owner-dispose" }),
                "completed database unmap does not hide a failed final owner release");
            owner.RejectDispose = false;
            order.Clear();
            Invoke(plugin, close);
            Check(Field(plugin, dbField) is null && Field(plugin, imageField) is null && owners.Count == 0 &&
                owner.Disposals == 1 && order.SequenceEqual(new[] { "stop", "owner-dispose" }),
                "retry completes retained owner before clearing source database/image fields");
        }
        Console.WriteLine($"mode-owner-fences: {checks} actual plugin ownership checks passed");
        return 0;
    }
}
