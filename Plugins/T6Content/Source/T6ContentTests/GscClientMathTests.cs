using T6.Content.Gsc;
using static T6.Content.Gsc.VarType;

internal static partial class GscClientMathTests
{
    internal static void Run(GscInstance server, GscStringList strings)
    {
        var client = new GscInstance(ScriptInstance.SCRIPTINSTANCE_CLIENT, strings);
        GscVariable.Scr_InitVariables(client);
        client.scriptMemory = server.scriptMemory;
        GscVm.Attach(client, server.host!);
        GscVm.Scr_InitSystem(client);
        var serverObjects = server.gScrVarGlob.objectVariableValue.ToArray();
        int serverTop = server.gScrVmPub.top;
        int baseline = client.gScrVmPub.top;
        int approximate = 0;
        int emulatorEdges = 0;
        foreach (var row in Cases)
        {
            var vm = client.gScrVmPub;
            for (int index = row.Args.Length - 2; index >= 0; index -= 2)
                client.vmValues[++vm.top] = new VariableValue((int)row.Args[index], row.Args[index + 1]);
            vm.outparamcount = (uint)(row.Args.Length / 2);
            vm.inparamcount = 0;
            GscNatives.Function(row.Address)(client);
            if (vm.inparamcount != 1)
                throw new InvalidOperationException($"Client {row.Name} did not publish one return value.");
            var result = client.vmValues[vm.top];
            bool accepted = result.type == row.Type && result.u == row.Bits;
            // Unicorn's out-of-range fsincos leaves an empty stack; silicon
            // stores the indefinite NaN. Match the established server oracle
            // boundary explicitly rather than accepting arbitrary NaNs.
            if (!accepted && row.Name == "tan" && result.type == VAR_FLOAT && result.u == 0xffc00000u)
            {
                double input = row.Args[0] == VAR_FLOAT ? BitConverter.UInt32BitsToSingle(row.Args[1])
                    : unchecked((int)row.Args[1]);
                if (Math.Abs((float)(input * 0.0174532924f)) >= 9223372036854775808.0)
                {
                    accepted = true;
                    ++emulatorEdges;
                }
            }
            if (!accepted && result.type == VAR_FLOAT && row.Type == VAR_FLOAT)
            {
                float actual = BitConverter.UInt32BitsToSingle(result.u);
                float expected = BitConverter.UInt32BitsToSingle(row.Bits);
                bool nan = float.IsNaN(actual) && float.IsNaN(expected);
                bool transcendental = row.Name is "sin" or "cos" or "tan" or "asin" or "acos" or "atan";
                bool adjacent = transcendental && float.IsFinite(actual) && float.IsFinite(expected)
                    && (result.u & 0x80000000u) == (row.Bits & 0x80000000u)
                    && Math.Abs((long)result.u - row.Bits) <= 1;
                accepted = nan || adjacent;
                if (adjacent && !nan)
                    ++approximate;
            }
            if (!accepted)
                throw new InvalidOperationException($"Client {row.Name} {row.Address:x8}({string.Join(',', row.Args.Select(v => v.ToString("x8")))}) " +
                    $"expected {row.Type}:{row.Bits:x8}, actual {result.type}:{result.u:x8}.");
            if (vm.outparamcount != 0)
                GscVm.Scr_ClearOutParams(client);
            while (vm.top > baseline)
            {
                var retired = client.vmValues[vm.top--];
                GscVariable.RemoveRefToValue(client, retired.type, retired.u);
            }
            vm.inparamcount = 0;
            if (vm.top != baseline)
                throw new InvalidOperationException("Client math VM stack did not retire.");
        }
        if (server.gScrVmPub.top != serverTop || !serverObjects.SequenceEqual(server.gScrVarGlob.objectVariableValue))
            throw new InvalidOperationException("Client math mutated the server VM or object pool.");
        Console.WriteLine($"ok   client math: {Cases.Length} unchanged retail transactions; {approximate} transcendental one-ULP results; {emulatorEdges} documented x87 emulator edges; server VM untouched");
    }
}
