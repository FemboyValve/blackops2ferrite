using System.Text;

namespace T6.Content.LuiCod;

internal sealed record LuiCodGameMessage(byte[] Text, int StartTime, int EndTime, int Flags);

internal sealed partial class LuiCodEngine
{
    // The managed window owns text bytes rather than pointers into con's circular text allocation.
    // Bounds preserve the source renderer's 1024-byte line scratch space and bounded message storage.
    internal readonly List<LuiCodGameMessage>[] gameMessageWindows = [[], [], [], []];

    internal float GameMessageSetting(int window, string suffix) => global::T6.Content.LuiCod.Dvars.Dvar_GetFloat(
        ClientMessageDvar(window, suffix));
    static Dvar? ClientMessageDvar(int window, string suffix) =>
        global::T6.Content.LuiCod.Dvars.Current.Dvar_FindVar(Encoding.ASCII.GetBytes($"con_gameMsgWindow{window}{suffix}"));

    internal void AddGameMessage(int localClientNum, int window, byte[] text, int durationSeconds, int flags, int time)
    {
        if (localClientNum != primaryLocalClient)
            throw new InvalidOperationException("The live message renderer owns the primary local client only.");
        int length = Array.IndexOf(text, (byte)0);
        if (length < 0) length = text.Length;
        if (length == 0) return;
        if (length > 1023)
        {
            int safeLength = 0;
            while (safeLength < length)
            {
                int next = safeLength + LuiCod.GameMessageTokenLength(text, safeLength);
                if (next > 1023) break;
                safeLength = next;
            }
            length = safeLength;
        }
        float seconds = durationSeconds > 0 ? durationSeconds : GameMessageSetting(window, "MsgTime");
        int duration = (int)Math.Min(Math.Max(0, seconds * 1000), int.MaxValue - (long)time);
        var messages = gameMessageWindows[window];
        messages.RemoveAll(m => m.EndTime <= time);
        messages.Add(new(text.AsSpan(0, length).ToArray(), time, time + duration, flags));
        while (messages.Count > 128 || messages.Sum(m => m.Text.Length) > 4096) messages.RemoveAt(0);
        gameMessageWindowActiveLines[window] = messages.Count;
    }
}
