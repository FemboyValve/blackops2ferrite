using System.Text;
using T6.Content.Gsc;
using T6.Content.LuiCod;
using static T6.Content.Gsc.VarType;

internal static class GscClientStartupBuiltinTests
{
    internal static void Run(GscInstance server, GscStringList strings)
    {
        var client = new GscInstance(ScriptInstance.SCRIPTINSTANCE_CLIENT, strings);
        GscVariable.Scr_InitVariables(client);
        client.scriptMemory = server.scriptMemory;
        GscVm.Scr_InitSystem(client);
        GscVm.Attach(client, server.host!);
        client.gScrVmPub.debugCode = true;
        var dvars = server.host!.Dvars;
        dvars.Dvar_RegisterInt("client_startup_saved_probe"u8, 0, -100, 100, 0x1000, "");
        dvars.Dvar_RegisterInt("client_startup_internal_probe"u8, 0, -100, 100, 0, "");
        int baseline = client.gScrVmPub.top, serverTop = server.gScrVmPub.top;
        var serverObjects = server.gScrVarGlob.objectVariableValue.ToArray();
        VariableValue Text(string value, int type = VAR_STRING) =>
            new(type, strings.SL_GetString([.. Encoding.Latin1.GetBytes(value), 0], 0, 0xe));
        void Call(uint address, string? expectedError, params VariableValue[] args)
        {
            var vm = client.gScrVmPub;
            client.gScrVarPub.error_message = null;
            for (int n = args.Length - 1; n >= 0; --n) client.vmValues[++vm.top] = args[n];
            vm.outparamcount = (uint)args.Length;
            vm.inparamcount = 0;
            string? error = null;
            try { GscNatives.Function(address)(client); }
            catch (GscScriptErrorException) { error = client.gScrVarPub.error_message; }
            if (error != expectedError) throw new InvalidOperationException($"Client startup builtin {address:x8}: {error ?? "success"}");
            if (vm.outparamcount != 0) GscVm.Scr_ClearOutParams(client);
            while (vm.top > baseline)
            {
                var retired = client.vmValues[vm.top--];
                GscVariable.RemoveRefToValue(client, retired.type, retired.u);
            }
            vm.inparamcount = 0;
            client.gScrVarPub.error_message = null;
            client.gScrVarPub.error_index = 0;
            vm.terminal_error = false;
        }
        Call(0x007bdff0, null, Text("client_startup_external_probe"), Text("a\"b"));
        Dvar external = dvars.Dvar_FindVar("client_startup_external_probe"u8)!;
        if (external.Flags != 0x4000 || !Dvars.Dvar_GetVariantString(external).SequenceEqual("a'b"u8))
            throw new InvalidOperationException("Client setdvar did not preserve external flags and quote cleaning.");
        Call(0x007bdff0, "Invalid Dvar set: client_startup_internal_probe - Internal Dvars cannot be changed by script. Use 'setsaveddvar' to alter SAVED internal dvars\n",
            Text("client_startup_internal_probe"), new VariableValue(VAR_INTEGER, 7));
        Call(0x007be0d0, null, Text("client_startup_saved_probe"), new VariableValue(VAR_INTEGER, 7));
        if (dvars.Dvar_FindVar("client_startup_saved_probe"u8)!.Current.Integer != 7)
            throw new InvalidOperationException("Client setsaveddvar did not update its real saved dvar.");
        Call(0x007be0d0, "SetSavedDvar can only be called on dvars with the SAVED flag set",
            Text("client_startup_internal_probe"), new VariableValue(VAR_INTEGER, 7));
        Call(0x007be0d0, "Cannot set saved dvar on client side with a string value",
            Text("client_startup_saved_probe"), Text("seven", VAR_ISTRING));
        Call(0x007be0d0, "SetSavedDvar(): The dvar \"client_startup_missing_probe\" does not exist.",
            Text("client_startup_missing_probe"), new VariableValue(VAR_INTEGER, 7));
        if (server.gScrVmPub.top != serverTop || !serverObjects.SequenceEqual(server.gScrVarGlob.objectVariableValue))
            throw new InvalidOperationException("Client startup builtin changed the server VM.");
        Console.WriteLine("ok   client startup dvars: 6 client VM dispatch transactions; server VM untouched");
    }
}
