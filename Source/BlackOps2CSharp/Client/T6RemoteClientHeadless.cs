using System.Diagnostics;
using System.Globalization;
using System.Net;

namespace T6.Game;

/// <summary>
/// `remote-client &lt;install&gt; &lt;host:port&gt; [--frames N] [--expect-move] [--name NAME]` (task A6): a cgame-less remote client in THIS process
/// (<see cref="T6FakeRemoteClient"/>): connects to a listen host (`server &lt;install&gt; [map] --net-listen=&lt;port&gt;`), receives the gamestate and
/// the snapshots, answers the team / class menus, moves, and prints per-second stats (snapshots received, bytes/s down and up, round trip time, the
/// newest server time, its own origin from the received playerState). `--frames N` is the number of client frames (about 8 ms each, default 4000);
/// `--expect-move` fails the run when the received origin did not change by at least 10 units after the player spawned. The install is accepted for
/// symmetry with `server` (the full cgame client of task C1 will use it); this client reads no game data. A full cgame client in another process is task C1.
/// </summary>
public static class T6RemoteClientHeadless
{
    public static int Run(string[] args)
    {
        var positional = new List<string>();
        int frames = 4000;
        bool expectMove = false;
        string name = "RemoteBot";
        for (int i = 0; i < args.Length; ++i)
        {
            if (args[i] == "--frames" && i + 1 < args.Length)
                frames = int.Parse(args[++i], CultureInfo.InvariantCulture);
            else if (args[i] == "--expect-move")
                expectMove = true;
            else if (args[i] == "--name" && i + 1 < args.Length)
                name = args[++i];
            else
                positional.Add(args[i]);
        }
        if (positional.Count != 2)
        {
            Console.Error.WriteLine("usage: remote-client <install> <host:port> [--frames N] [--expect-move] [--name NAME]");
            return 2;
        }
        string hostPort = positional[1];
        int colon = hostPort.LastIndexOf(':');
        if (colon <= 0 || !int.TryParse(hostPort[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int port) || port is < 1 or > 65535)
        {
            Console.Error.WriteLine("remote-client: the server is <host:port>, e.g. 127.0.0.1:28960");
            return 2;
        }
        string host = hostPort[..colon];
        IPAddress? address = IPAddress.TryParse(host, out IPAddress? parsed)
            ? parsed
            : Dns.GetHostAddresses(host).FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork);
        if (address is null)
        {
            Console.Error.WriteLine("remote-client: cannot resolve " + host);
            return 2;
        }

        var clock = Stopwatch.StartNew();
        int Now() => (int)clock.ElapsedMilliseconds;
        using T6UdpDatagram socket = T6UdpDatagram.BindAny(0);
        ulong xuid = 0x0110000100000000UL + (ulong)(Environment.ProcessId & 0xffff) + 1;
        var client = new T6FakeRemoteClient(socket, T6NetAddress.Udp(address, port), Now, 1000 + (Environment.ProcessId & 0x3fff), xuid, name, Console.WriteLine);
        client.Connect();
        Console.WriteLine($"remote-client: connecting to {address}:{port} as {name} (xuid {xuid:x})");
        int result = 0;
        for (int f = 0; f < frames; ++f)
        {
            client.Frame();
            if (client.Link.SessionEnded)
            {
                Console.WriteLine($"remote-client: the session ended: {client.Link.EndReason}");
                result = client.Link.SnapshotsReceived > 0 ? 0 : 1;
                break;
            }
            if (clock.ElapsedMilliseconds > 60000 && client.Link.SnapshotsReceived == 0)
            {
                Console.WriteLine("remote-client: FAIL no snapshot after the connect timeout");
                result = 1;
                break;
            }
            Thread.Sleep(8);
        }
        T6NetClientLink link = client.Link;
        Console.WriteLine($"remote-client: {link.GamestatesReceived} gamestates, {link.SnapshotsReceived} snapshots, {link.ServerCommandsReceived} server commands, {client.CommandsSent} usercmds sent, " +
            $"down {link.BytesReceived} B / {link.DatagramsReceived} datagrams, up {link.BytesSent} B / {link.DatagramsSent} datagrams, decode failures {link.DecodeFailures}, last serverTime {client.LastServerTime}");
        Console.WriteLine($"remote-client: spawned {client.Spawned}, origin ({client.Origin.X:F1} {client.Origin.Y:F1} {client.Origin.Z:F1}), moved {client.MovedDistance:F1} units, largest origin step {client.MaxOriginStep:F1}");
        if (!link.SessionEnded)
        {
            client.Disconnect();
            for (int i = 0; i < 5; ++i)
            {
                client.Link.Frame();
                Thread.Sleep(8);
            }
        }
        if (link.SnapshotsReceived == 0)
        {
            Console.WriteLine("remote-client: FAIL no snapshot was received" + (link.EndReason is null ? "" : " (" + link.EndReason + ")"));
            result = 1;
        }
        if (link.DecodeFailures != 0)
        {
            Console.WriteLine($"remote-client: FAIL {link.DecodeFailures} messages did not decode");
            result = 1;
        }
        if (expectMove && client.MovedDistance < 10f)
        {
            Console.WriteLine($"remote-client: FAIL --expect-move: the received origin moved {client.MovedDistance:F1} units (spawned {client.Spawned})");
            result = 1;
        }
        Console.WriteLine(result == 0 ? "remote-client: ok" : "remote-client: FAILED");
        return result;
    }
}
