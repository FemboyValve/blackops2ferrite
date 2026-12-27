using System.Buffers.Binary;
using System.ComponentModel;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using T6.Content;
using T6.Content.Loader;
using T6.Content.Lui;
using T6.Content.LuiCod;

internal static class ModePreflightCommand
{
    public static int Run(string[] args)
    {
        if (args.Length != 1) { Console.Error.WriteLine("usage: mode-preflight <install>"); return 2; }
        int checks = 0;
        void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
            ++checks;
        }
        object?[] Snapshot() => [Lui.Assets, Lui.Engine, Lui.RenderHost, Lui.RenderSink, LuiCod.DB_IsZoneTypeLoaded];
        var original = Snapshot();
        void Unchanged()
        {
            var current = Snapshot();
            Check(original.Zip(current).All(pair => ReferenceEquals(pair.First, pair.Second)),
                "preflight must not change live owner seams");
        }
        string install = args[0];
        T6ModePreflight? zombie = null;
        foreach (var profile in new[] { T6ModeProfile.Multiplayer, T6ModeProfile.Zombies })
        {
            string language = T6ContentPlugin.LocalizationLanguage(install, profile, out _) ??
                throw new InvalidDataException("invalid localization");
            var result = profile.ValidateInstallation(install, language);
            Check(result.RequiredFiles.Count > 0 && result.DeclaredZoneBytes > 0, "actual content inventory is populated");
            Check(result.RequiredModules.Any(name => name.EndsWith(profile.IsZombies ? "ffotdzm.lua" : "ffotdmp.lua")),
                "correct product notification module inspected");
            Unchanged();
            Console.WriteLine($"PASS {profile.Mode} real preflight: {result.RequiredFiles.Count} files; " +
                $"{result.RequiredModules.Count} modules; {result.DeclaredZoneBytes} declared zone bytes");
            if (profile.IsZombies) zombie = result;
        }
        var zm = T6ModeProfile.Zombies;
        string fixtureRoot = Path.Combine(Path.GetTempPath(), "T6ModePreflight-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fixtureRoot);
        try
        {
            void Expect(Action action, Type type, string reason)
            {
                Exception? error = null;
                try { action(); } catch (Exception caught) { error = caught; }
                Check(error != null && type.IsInstanceOfType(error) && error.Message.Contains(reason, StringComparison.Ordinal),
                    $"expected {type.Name} containing '{reason}', got {error}");
                Unchanged();
                Console.WriteLine($"PASS fault: {reason}");
            }
            string MakeFixture(string name, string omitted)
            {
                string root = Path.Combine(fixtureRoot, name);
                foreach (string file in zombie!.RequiredFiles)
                {
                    string relative = Path.GetRelativePath(install, file);
                    string target = Path.Combine(root, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    if (Path.GetFileName(file) == omitted) continue;
                    // A hard link adds no copy of potentially large retail packs. The linked files are read only;
                    // fault replacements are created exclusively at paths deliberately omitted above.
                    if (!CreateHardLink(target, file, IntPtr.Zero))
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "fixture hard link failed");
                }
                return root;
            }
            string missingZone = MakeFixture("missing-zone", "ui_zm.ff");
            Expect(() => zm.ValidateInstallation(missingZone, zombie!.Language), typeof(FileNotFoundException), "ui_zm.ff");
            string missingPack = MakeFixture("missing-pack", "zm.ipak");
            Expect(() => zm.ValidateInstallation(missingPack, zombie!.Language), typeof(FileNotFoundException), "zm.ipak");
            Expect(() => zm.ValidateInstallation(install, zombie!.Language, () => 0), typeof(InvalidOperationException),
                "Insufficient memory");
            string missingModule = MakeFixture("missing-module", "patch_zm.ff");
            string source = Path.Combine(install, "zone", "all", "patch_zm.ff");
            string replacement = Path.Combine(missingModule, "zone", "all", "patch_zm.ff");
            RewriteWithoutNotification(source, replacement);
            Expect(() => zm.ValidateInstallation(missingModule, zombie!.Language), typeof(InvalidDataException), "ffotdzm.lua");
            string corruptPack = MakeFixture("corrupt-pack", "zm.ipak");
            File.WriteAllBytes(Path.Combine(corruptPack, "zone", "all", "zm.ipak"), new byte[0x800]);
            Expect(() => zm.ValidateInstallation(corruptPack, zombie!.Language), typeof(InvalidDataException), "valid header");
            Console.WriteLine($"PASS mode-preflight {checks} checks; retail install unchanged; all live seams retained");
            return 0;
        }
        finally
        {
            // Absolute, fixed temp root created by this command; deletes links, never their retail targets.
            Directory.Delete(fixtureRoot, true);
        }
    }

    static void RewriteWithoutNotification(string source, string target)
    {
        byte[] header = new byte[0x28];
        byte[] body;
        using (var input = FastFileStream.Open(source))
        {
            input.Read(header);
            body = new byte[checked((int)BinaryPrimitives.ReadUInt32LittleEndian(header))];
            input.Read(body);
        }
        byte[] module = Encoding.ASCII.GetBytes("ui_mp/t6/zombie/ffotdzm.lua\0");
        int index = body.AsSpan().IndexOf(module);
        if (index < 0) throw new InvalidDataException("notification rawfile not found in mounted patch_zm");
        body[index] = (byte)'x'; // Keep lengths and asset layout unchanged; required module identity is missing.
        using var output = File.Create(target);
        output.Write("TAffu100"u8);
        Span<byte> value = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(value, FastFileStream.Version);
        output.Write(value);
        output.Write(new byte[0x12c]);
        byte[] data = new byte[header.Length + body.Length];
        header.CopyTo(data, 0); body.CopyTo(data, header.Length);
        for (int offset = 0; offset < data.Length; offset += 0x8000)
        {
            using var compressed = new MemoryStream();
            using (var deflate = new DeflateStream(compressed, CompressionLevel.Fastest, true))
                deflate.Write(data, offset, Math.Min(0x8000, data.Length - offset));
            BinaryPrimitives.WriteInt32LittleEndian(value, checked((int)compressed.Length));
            // FastFileStream skips a block-size word that would straddle its input ring boundary.
            if (output.Position % 0x80000 > 0x80000 - 4)
                output.Write(new byte[checked((int)(0x80000 - output.Position % 0x80000))]);
            output.Write(value);
            compressed.Position = 0; compressed.CopyTo(output);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool CreateHardLink(string fileName, string existingFileName, IntPtr securityAttributes);
}
