using System.Buffers.Binary;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

// BG_ProcessClientFieldSet 0040ba70, BG_AddClientfieldCallbackEvent
// 0040b690/0040b730 and BG_ExecuteClientFieldCallbacks 0040b7e0.
// The client owns retained transport images and a bounded queue, never server
// entity addresses. Native field offsets are mapped through the port's GL layout.
internal sealed class T6ClientScriptFieldCallbacks(T6ClientScriptFieldRegistry registry)
{
    internal readonly record struct Event(ClientField Field, int LocalClient, int Entity,
        uint OldValue, uint NewValue, bool NewEntity, bool InitialSnapshot, bool WasDemoJump);
    readonly List<Event> pending = new(256);
    readonly HashSet<ClientField> codeCallbacks = [];
    readonly Dictionary<ClientField, Action<Event>> nativeCallbacks = [];
    readonly Dictionary<int, T6MovementEntitySnapshot.State> retained = [];
    HashSet<int> present = [];
    ServerSnapshot? previous;
    readonly Dictionary<int, uint> entityFieldWords = [];
    // centity.prevState.lerp.clientFields: the word each entity held before its last admitted transition.
    readonly Dictionary<int, uint> previousEntityFieldWords = [];
    internal IReadOnlyList<Event> Pending => pending;

    internal void Reset()
    {
        pending.Clear(); retained.Clear(); present.Clear(); previous = null; entityFieldWords.Clear();
        previousEntityFieldWords.Clear();
    }

    // ===== t6zm 007ceeb0.. (canonical 007cf610): processclientfieldsasifnew, after its centity selection =====
    // BG_ProcessClientFieldSet(world, lcn, 0x3fe, &cg.snap->matchState, &cg.nextSnap->matchState, new 1, initial 0), then
    // CG_ProcessClientFieldsForEntity(cent, lcn, new 1, initial 0, ps, ps) with both player states cg.snap->ps for a
    // player centity (eType 1) and none otherwise (t6zm 0054abf0: the entity's set over prevState / nextState
    // clientFields; for a player the toplayer set over the given player states, new).
    internal void ProcessAsIfNew(int localClient, int entity, int eType, byte[] snapMatchState, byte[] nextMatchState,
        byte[]? snapPlayerState)
    {
        if (!registry.Fields.Finalized) throw new InvalidOperationException("Client-field registration is not finalized.");
        ProcessSet(ClientFieldSet.World, localClient, T6GameMemory.ENTITYNUM_WORLD,
            new ImageWords(snapMatchState), new ImageWords(nextMatchState), true, false, false);
        int set = EntitySet(eType);
        if (set < 0) return;
        previousEntityFieldWords.TryGetValue(entity, out uint previousWord);
        entityFieldWords.TryGetValue(entity, out uint nextWord);
        ProcessSet(set, localClient, entity, new EntityValue(previousWord), new EntityValue(nextWord), true, false, false);
        if (eType == 1 && snapPlayerState is { } ps)
            ProcessSet(ClientFieldSet.ToPlayer, localClient, entity, new PlayerWords(ps), new PlayerWords(ps), true, false, false);
    }

    internal void RegisterCodeCallback(ClientField field) { nativeCallbacks.Remove(field); codeCallbacks.Add(field); }
    internal void RegisterNativeCallback(ClientField field, Action<Event> callback) { codeCallbacks.Remove(field); nativeCallbacks[field] = callback; }

    internal void ProcessSet(int set, int localClient, int entity, IClientFieldWords oldWords,
        IClientFieldWords newWords, bool newEntity, bool initialSnapshot, bool wasDemoJump)
    {
        if ((uint)localClient > 0) throw new ArgumentOutOfRangeException(nameof(localClient));
        foreach (var field in registry.Fields.FieldsOf(set))
        {
            if (field.scriptCallbackFunc == 0 && !codeCallbacks.Contains(field) && !nativeCallbacks.ContainsKey(field)) continue;
            uint oldWord = oldWords.Word(field.fieldOffset), newWord = newWords.Word(field.fieldOffset);
            uint oldRaw = (oldWord & field.accessMask) >> (field.bitOffset & 31);
            uint newRaw = (newWord & field.accessMask) >> (field.bitOffset & 31);
            bool fresh = initialSnapshot || newEntity;
            if (!fresh && (oldWord == newWord || (oldWord & field.accessMask) == (newWord & field.accessMask))) continue;
            uint oldValue = oldRaw, newValue = newRaw;
            if (field.fieldType == ClientFieldType.Float)
            {
                // The fresh branch multiplies by the reciprocal separately;
                // the delta helper divides the range first. Preserve both.
                float oldFloat = DecodeFloat(field, oldRaw, fresh), newFloat = DecodeFloat(field, newRaw, fresh);
                if (fresh && field.bCallbacksFor0WhenNew == 0 && newFloat == 0) continue;
                oldValue = BitConverter.SingleToUInt32Bits(oldFloat);
                newValue = BitConverter.SingleToUInt32Bits(newFloat);
            }
            else if (field.fieldType == ClientFieldType.Int)
            {
                if (fresh && field.bCallbacksFor0WhenNew == 0 && newRaw == 0) continue;
            }
            else continue; // Native switch has no callback for an unknown field type.
            if (pending.Count == 256) GscSys.Com_Error(GscSys.ERR_DROP, "Ran out of clientfield callbacks.");
            pending.Add(new(field, localClient, entity, oldValue, newValue, newEntity, initialSnapshot, wasDemoJump));
        }
    }

    static float DecodeFloat(ClientField field, uint value, bool fresh)
    {
        float number = unchecked((int)value);
        if (unchecked((int)value) < 0) number += 4294967296f;
        float divisor = unchecked((int)(1u << ((int)field.numBits & 31)) - 1);
        float range = field.floatMax - field.floatMin;
        return fresh ? number * range * (1f / divisor) + field.floatMin
            : number * (range / divisor) + field.floatMin;
    }

    internal void AdmitSnapshot(ServerSnapshot next, bool initial = false, bool wasDemoJump = false)
    {
        if (!registry.Fields.Finalized) throw new InvalidOperationException("Client-field registration is not finalized.");
        if (next.PlayerState.Length != GL.playerState_s.Size || next.MatchState.Length != GL.MatchState.Size)
            throw new InvalidDataException("Invalid client-field snapshot image size.");
        if (!next.Extensions.TryGetValue(T6ServerGame.MovementEntityStateExtension, out var bytes))
            throw new InvalidDataException("Client-field admission requires the entity-state extension.");
        var states = T6MovementEntitySnapshot.Decode(bytes);
        int local = I32(next.PlayerState, GL.playerState_s.clientNum);
        if ((uint)local >= T6GameMemory.MAX_CLIENTS) throw new InvalidDataException("Invalid client-field player number.");
        if (initial || previous is null || ((previous.SnapFlags ^ next.SnapFlags) & 4) != 0)
        {
            // CG_SetInitialSnapshot stores snap but does not run field processing.
            Reset(); previous = next; return;
        }
        ProcessSet(ClientFieldSet.World, 0, T6GameMemory.ENTITYNUM_WORLD,
            new ImageWords(previous.MatchState), new ImageWords(next.MatchState), false, false, wasDemoJump);
        bool active = (U32(next.PlayerState, GL.playerState_s.otherFlags) & 6) != 0;
        var nextPresent = new HashSet<int>();
        if (active)
        {
            bool newEntity = !present.Contains(local);
            entityFieldWords.TryGetValue(local, out uint oldField);
            uint nextField = U32(next.PlayerState, GL.playerState_s.entityStateClientFields);
            ProcessSet(ClientFieldSet.AllPlayersClient, 0, local,
                new EntityValue(oldField), new EntityValue(nextField), newEntity, false, wasDemoJump);
            bool newPlayer = newEntity || I32(previous.PlayerState, GL.playerState_s.clientNum) != local;
            ProcessSet(ClientFieldSet.ToPlayer, 0, local, new PlayerWords(previous.PlayerState),
                new PlayerWords(next.PlayerState), newPlayer, false, wasDemoJump);
            previousEntityFieldWords[local] = oldField;
            entityFieldWords[local] = nextField; nextPresent.Add(local);
        }
        foreach (var state in states)
        {
            if (active && state.Slot == local) continue;
            retained.TryGetValue(state.Slot, out var old);
            bool newEntity = !present.Contains(state.Slot) ||
                old.Image is null || U16(old.Image, GL.entityState_s.lerp + GL.LerpEntityState.useCount) !=
                    U16(state.Image, GL.entityState_s.lerp + GL.LerpEntityState.useCount);
            int set = EntitySet(U16(state.Image, GL.entityState_s.eType));
            entityFieldWords.TryGetValue(state.Slot, out uint oldField);
            uint nextField = U32(state.Image, GL.entityState_s.lerp + GL.LerpEntityState.clientFields);
            if (set >= 0) ProcessSet(set, 0, state.Slot, new EntityValue(oldField),
                new EntityValue(nextField), newEntity, false, wasDemoJump);
            previousEntityFieldWords[state.Slot] = oldField;
            entityFieldWords[state.Slot] = nextField;
            retained[state.Slot] = state; nextPresent.Add(state.Slot);
        }
        present = nextPresent; previous = next;
    }

    internal static int EntitySet(int type) => type switch
    {
        1 => ClientFieldSet.AllPlayersClient, 4 => ClientFieldSet.Missile,
        6 => ClientFieldSet.ScriptMover, 11 => ClientFieldSet.Turret,
        12 => ClientFieldSet.Helicopter, 13 => ClientFieldSet.Plane,
        14 => ClientFieldSet.Vehicle, 16 or 18 => ClientFieldSet.Actor,
        20 => ClientFieldSet.ZBarrier, _ => -1
    };

    // CG_TransitionKillcam007d22a0 exit calls ResetEntity_Internal(1,1)
    // before CG_ProcessClientFieldsForEntity(true,false,null,null). The reset
    // copies nextState.lerp into prevState, so both field words are current.
    // Fresh processing still queues eligible fields even when those words match.
    // This is only the clientfield tail, not acknowledgement of resource resets.
    internal void QueueKillcamExitEntityFields(ServerSnapshot admitted)
    {
        if (!ReferenceEquals(previous, admitted))
            throw new InvalidOperationException("Killcam exit clientfields require this owner's admitted snapshot.");
        if (I32(admitted.PlayerState, GL.playerState_s.deltaTime) != 0)
            throw new InvalidOperationException("Killcam exit clientfields require the live player-state timing domain.");
        if (!admitted.Extensions.TryGetValue(T6ServerGame.MovementEntityStateExtension, out var bytes))
            throw new InvalidDataException("Killcam exit requires the received entity-state extension.");
        foreach (var state in T6MovementEntitySnapshot.Decode(bytes))
        {
            int set = EntitySet(U16(state.Image, GL.entityState_s.eType));
            if (set < 0) continue;
            uint word = U32(state.Image, GL.entityState_s.lerp + GL.LerpEntityState.clientFields);
            var words = new EntityValue(word);
            // Null PS in the original call excludes ToPlayer; World is also
            // absent from this packet-entity loop. Preserve packet order.
            ProcessSet(set, 0, state.Slot, words, words, true, false, false);
        }
    }

    internal void Execute(GscInstance instance, int localClient)
    {
        if (instance.inst != ScriptInstance.SCRIPTINSTANCE_CLIENT || localClient != 0)
            throw new ArgumentException("Client callbacks require the owned client instance and local client zero.");
        // Iterate the live queue: retail callbacks can append events before the
        // count is cleared. If script execution raises, the native queue is not cleared.
        for (int index = 0; index < pending.Count; ++index)
        {
            var item = pending[index];
            var name = instance.sl.SL_ConvertToString(item.Field.nameHash);
            if (item.Field.scriptCallbackFunc != 0)
            {
                GscVm.Scr_AddInt(instance, item.WasDemoJump ? 1 : 0);
                GscVm.Scr_AddString(instance, name);
                GscVm.Scr_AddInt(instance, item.InitialSnapshot ? 1 : 0);
                GscVm.Scr_AddInt(instance, item.NewEntity ? 1 : 0);
                if (item.Field.fieldType == ClientFieldType.Float)
                {
                    GscVm.Scr_AddFloat(instance, BitConverter.UInt32BitsToSingle(item.NewValue));
                    GscVm.Scr_AddFloat(instance, BitConverter.UInt32BitsToSingle(item.OldValue));
                }
                else
                {
                    GscVm.Scr_AddInt(instance, unchecked((int)item.NewValue));
                    GscVm.Scr_AddInt(instance, unchecked((int)item.OldValue));
                }
                GscVm.Scr_AddInt(instance, item.LocalClient);
                ushort thread = GscVm.Scr_ExecEntThreadNum(instance, item.Entity, 0,
                    unchecked((uint)item.Field.scriptCallbackFunc), 7, item.LocalClient);
                GscVm.Scr_FreeThread(instance, thread);
            }
            if (codeCallbacks.Contains(item.Field))
                LuiCod.CG_ClientFieldCodeCallback(item.LocalClient, item.Entity, name,
                    item.Field.fieldType == ClientFieldType.Float, item.OldValue, item.NewValue,
                    item.NewEntity, item.InitialSnapshot, item.WasDemoJump);
            if (nativeCallbacks.TryGetValue(item.Field, out var callback)) callback(item);
        }
        pending.Clear();
    }

    sealed class EntityValue(uint value) : IClientFieldWords
    {
        uint word = value;
        public ref uint Word(uint offset)
        {
            if (offset != BgClientFields.Layout.EntityClientFields) throw new InvalidDataException("Unexpected entity client-field offset.");
            return ref word;
        }
    }
    sealed class PlayerWords(byte[] image) : IClientFieldWords
    {
        public ref uint Word(uint offset) => ref new ImageWords(image).Word(offset switch
        {
            BgClientFields.Layout.PlayerClientFields => GL.playerState_s.clientFields,
            BgClientFields.Layout.PlayerClientFields2 => GL.playerState_s.clientFields2,
            _ => throw new InvalidDataException("Unexpected toplayer client-field offset.")
        });
    }
    static uint U32(byte[] bytes, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset, 4));
    static int I32(byte[] bytes, int offset) => BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset, 4));
    static ushort U16(byte[] bytes, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset, 2));
}
