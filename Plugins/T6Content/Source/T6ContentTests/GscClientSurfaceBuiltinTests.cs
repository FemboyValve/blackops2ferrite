using System.Text;
using T6.Content.Gsc;
using static T6.Content.Gsc.VarType;

internal static class GscClientSurfaceBuiltinTests
{
    // Read from paired t6mp.exe0064e8f0's actual pointers, not provider output.
    static readonly string[] PairedNames =
    [
        "default", "bark", "brick", "carpet", "cloth", "concrete", "dirt", "flesh",
        "foliage", "glass", "grass", "gravel", "ice", "metal", "mud", "paper",
        "plaster", "rock", "sand", "snow", "water", "wood", "asphalt", "ceramic",
        "plastic", "rubber", "cushion", "fruit", "paintedmetal", "player", "tallgrass", "riotshield"
    ];

    internal static void Run(GscInstance server, GscStringList strings)
    {
        var client = new GscInstance(ScriptInstance.SCRIPTINSTANCE_CLIENT, strings);
        GscVariable.Scr_InitVariables(client);
        client.scriptMemory = server.scriptMemory;
        GscVm.Attach(client, server.host!);
        GscVm.Scr_InitSystem(client);
        int baseline = client.gScrVmPub.top, serverTop = server.gScrVmPub.top;
        var serverObjects = server.gScrVarGlob.objectVariableValue.ToArray();
        for (int transaction = 0; transaction < 8; ++transaction)
        {
            GscNatives.Function(0x005579b0)(client);
            var result = client.vmValues[client.gScrVmPub.top];
            if (client.gScrVmPub.inparamcount != 1 || result.type != VAR_POINTER ||
                (client.gScrVarGlob.objectVariableValue[result.u].w & VAR_MASK) != VAR_ARRAY)
                throw new InvalidOperationException("Client surface strings did not return a real array.");
            uint child = client.gScrVarGlob.objectVariableChildren[result.u].firstChild;
            int count = 0;
            while (child != 0)
            {
                var value = client.gScrVarGlob.childVariableValue[child];
                int index = (int)(value.name - 0x800000);
                if ((uint)index >= PairedNames.Length || value.type != VAR_STRING ||
                    Encoding.Latin1.GetString(strings.SL_ConvertToString(value.u)) != PairedNames[index])
                    throw new InvalidOperationException("Client surface array differs from paired client index/name.");
                ++count;
                child = value.nextSibling;
            }
            if (count != 32) throw new InvalidOperationException("Client surface array does not contain all32 indexed surfaces.");
            client.gScrVmPub.outparamcount = client.gScrVmPub.inparamcount;
            client.gScrVmPub.inparamcount = 0;
            GscVm.Scr_ClearOutParams(client);
            if (client.gScrVmPub.top != baseline) throw new InvalidOperationException("Client surface stack did not retire.");
        }
        if (server.gScrVmPub.top != serverTop || !serverObjects.SequenceEqual(server.gScrVarGlob.objectVariableValue))
            throw new InvalidOperationException("Client surface strings mutated the server VM.");
        Console.WriteLine("ok   client surfaces: 8 array lifecycle transactions, 256 paired indexed names; server VM untouched");
    }
}
