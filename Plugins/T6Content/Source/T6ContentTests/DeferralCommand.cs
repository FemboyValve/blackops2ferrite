using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ferrite.Managed;
using T6.Content;

// deferral <install> [map]: a provider call never waits for the main thread (T6ContentPlugin.FrontEnd.cs "Threads and
// locks", docs/csharp_scripting.md). A capture that needs the LUI client's main-thread work first answers Deferred
// (kRuntimeExternalContentDeferredV1, status 11) at once and without changing anything, and the engine's loading
// thread asks again: the world capture while the client has not handed its level over, any level load while a
// running client has not retired yet. The main thread's own (synchronous) captures never defer. The client's phase is
// set the way its viewport callbacks set it (the plugin's private state; the viewport itself needs a live engine).
internal static class DeferralCommand
{
    const uint WNP1 = 0x31504E57;
    const uint StatusProduced = 9, StatusDeferred = 11;
    const ulong MiB = 1024 * 1024;
    static readonly ExternalContentLimits WorldLimits = new(512 * MiB, 512 * MiB, 512 * MiB, 512 * MiB, 512 * MiB, 1, 1);
    static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    public static int Run(string[] args)
    {
        if (args.Length is < 1 or > 2)
        {
            Console.Error.WriteLine("usage: T6ContentTests deferral <install> [map]");
            return 2;
        }
        string install = Path.GetFullPath(args[0]);
        string map = args.Length == 2 ? args[1].ToLowerInvariant() : "mp_raid";
        string temp = Path.Combine(Path.GetTempPath(), "t6content-deferral-" + Guid.NewGuid().ToString("N"));
        string? savedVariable = Environment.GetEnvironmentVariable(T6ContentPlugin.GameDirectoryVariable);
        int failures = 0;
        void Expect(bool condition, string text)
        {
            Console.WriteLine($"   {(condition ? "ok  " : "FAIL")}  {text}");
            if (!condition)
                ++failures;
        }
        try
        {
            Environment.SetEnvironmentVariable(T6ContentPlugin.GameDirectoryVariable, null);
            string main = Path.Combine(temp, "main");
            Directory.CreateDirectory(main);
            File.WriteAllText(Path.Combine(main, T6ContentPlugin.GameDirectoryFile), install + Environment.NewLine);

            Console.WriteLine("== the loading thread defers for the client's hand-over and retirement");
            var plugin = Started(main);
            SetPhase(plugin, "Registered");
            var world = World(map);
            var (deferred, elapsed) = OffMainThread(() => plugin.Capture(world, ExternalContentCaptureKind.World, WorldLimits));
            Expect(deferred.Result.Status == StatusDeferred && deferred.Records.Count == 0 &&
                   deferred.Result.Ownership == T6ContentPlugin.OwnershipAuthoritative &&
                   deferred.Result.Storage == T6ContentPlugin.StorageUnknown,
                $"a world capture off the main thread answers Deferred while the client has not handed '{map}' over " +
                $"(status {deferred.Result.Status})");
            Expect(elapsed < TimeSpan.FromSeconds(2) && plugin.Database is null,
                $"the deferred capture returns at once and loads nothing ({elapsed.TotalMilliseconds:F0} ms)");
            Expect(plugin.Resolve(world).Status == T6ContentPlugin.StatusPresent,
                "the main thread still calls the provider meanwhile");
            var (source, _) = OffMainThread(() => plugin.Capture(World(map, 0), ExternalContentCaptureKind.World, WorldLimits));
            Expect(source.Result.Status == StatusProduced,
                "the source evidence (no database) is not deferred");

            SetPhase(plugin, "Running");
            (deferred, _) = OffMainThread(() => plugin.Capture(world, ExternalContentCaptureKind.World, WorldLimits));
            Expect(deferred.Result.Status == StatusDeferred && Phase(plugin) == "Running",
                "a running client that has not prepared the level: the world capture defers for its hand-over");

            // The client's level travel went elsewhere (a forwarded map it refused, a failed load): a load of this
            // level off the main thread must not wait for the main thread to dispose the client.
            (deferred, _) = OffMainThread(() => plugin.Capture(Content(map), ExternalContentCaptureKind.Content, WorldLimits));
            Expect(deferred.Result.Status != StatusDeferred, "a content capture of an unindexed identity is not deferred");
            typeof(T6ContentPlugin).GetField("preparedLevel_", Private)!.SetValue(plugin, "mp_other");
            var retire = typeof(T6ContentPlugin).GetMethod("RetireFrontEnd", Private)!;
            bool retiredOffMain = false;
            OffMainThread(() =>
            {
                retiredOffMain = (bool)retire.Invoke(plugin, null)!;
                return new ExternalContentCaptureResult(new(0, 0, 0), []);
            });
            Expect(!retiredOffMain && Phase(plugin) == "Retiring",
                "off the main thread a running client is only asked to retire (RetireFrontEnd returns at once)");
            (deferred, _) = OffMainThread(() => plugin.Capture(world, ExternalContentCaptureKind.World, WorldLimits));
            Expect(deferred.Result.Status == StatusDeferred && plugin.Database is null,
                "a level load off the main thread defers until the main thread has disposed the retiring client");
            lock (typeof(T6ContentPlugin).GetField("clientGate_", Private)!.GetValue(plugin)!)
                typeof(T6ContentPlugin).GetMethod("DisposeClient", Private)!.Invoke(plugin, null);
            Expect(Phase(plugin) == "Retired", "the main thread's next callback disposes the client");
            var stopwatch = Stopwatch.StartNew();
            var (produced, _) = OffMainThread(() => plugin.Capture(world, ExternalContentCaptureKind.World, WorldLimits));
            Expect(produced.Result.Status == StatusProduced && produced.Records.Count == 1,
                $"then the loading thread's capture of '{map}' is produced ({stopwatch.Elapsed.TotalSeconds:F1} s, " +
                $"status {produced.Result.Status}, {plugin.LastFailure})");
            plugin.Stop();

            Console.WriteLine("== the main thread never defers");
            var synchronous = Started(main);
            SetPhase(synchronous, "Registered");
            stopwatch.Restart();
            var direct = synchronous.Capture(world, ExternalContentCaptureKind.World, WorldLimits);
            Expect(direct.Result.Status == StatusProduced && Phase(synchronous) == "Retired",
                $"a synchronous (main-thread) world capture retires a registered client and produces '{map}' " +
                $"({stopwatch.Elapsed.TotalSeconds:F1} s, status {direct.Result.Status})");
            synchronous.Stop();
        }
        catch (Exception error)
        {
            Console.WriteLine($"   FAIL  unexpected exception: {error}");
            ++failures;
        }
        finally
        {
            Environment.SetEnvironmentVariable(T6ContentPlugin.GameDirectoryVariable, savedVariable);
            try
            {
                Directory.Delete(temp, recursive: true);
            }
            catch (IOException)
            {
            }
        }
        Console.WriteLine(failures == 0 ? "deferral: all checks passed" : $"deferral: {failures} check(s) failed");
        return failures == 0 ? 0 : 1;
    }

    // Start on this (the "main") thread, as the managed host starts a plugin from the engine's main thread.
    static T6ContentPlugin Started(string main)
    {
        var plugin = new T6ContentPlugin();
        var json = new JsonObject
        {
            ["roots"] = new JsonArray(new JsonObject
            {
                ["absolutePath"] = main, ["pathId"] = "GAME", ["packageRoot"] = "", ["occurrenceId"] = 1, ["flags"] = 0,
            }),
            ["topologyRevision"] = 1, ["hostMode"] = 0,
        };
        plugin.Start(JsonSerializer.Deserialize<GamePluginContext>(json.ToJsonString(),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!);
        return plugin;
    }

    static ExternalContentRequest World(string map, uint fourCC = WNP1) =>
        new(map, fourCC == 0 ? "" : "WNP1", "GAME", 1, 1, 0, 0, fourCC, 0);

    static ExternalContentRequest Content(string identity) =>
        new(identity + "/not_indexed", "MAT0", "GAME", 2, 0, 0, 0, 0x3054414D, 0);

    static string Phase(T6ContentPlugin plugin) =>
        typeof(T6ContentPlugin).GetField("clientPhase_", Private)!.GetValue(plugin)!.ToString()!;

    static void SetPhase(T6ContentPlugin plugin, string phase)
    {
        var field = typeof(T6ContentPlugin).GetField("clientPhase_", Private)!;
        field.SetValue(plugin, Enum.Parse(field.FieldType, phase));
    }

    // The engine's loading thread.
    static (ExternalContentCaptureResult Result, TimeSpan Elapsed) OffMainThread(Func<ExternalContentCaptureResult> call)
    {
        var stopwatch = Stopwatch.StartNew();
        ExternalContentCaptureResult? result = null;
        var thread = new Thread(() => result = call());
        thread.Start();
        thread.Join();
        return (result!, stopwatch.Elapsed);
    }
}
