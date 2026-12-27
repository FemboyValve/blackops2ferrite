using System.Globalization;

namespace T6.Content;

// The resolved player animation script: animScriptData_t as BG_AnimParseAnimScript (0082c8a0) builds it from the text,
// on top of the structural tree (T6PlayerAnimScript). Transcribed from the reference reconstruction
// (E:\GitHub\BlackOps2 Engine/src/CIL_library/source_part09.cpp:1140, source_part12.cpp BG_ParseConditionBits /
// BG_ParseConditions, Game/Shared/src/BG/bg_animation.cpp BG_ParseCommands / BG_IndexForString / BG_AddVehicleName) with the
// string tables read from t6mp (T6AnimTables.g.cs). Untranscribed inputs are explicit seams (T6AnimScriptInputs).

/// <summary>The retail string hash and lookups (BG_StringHashValue 0082a870, BG_IndexForString 0082aa80).</summary>
public static class T6BgString
{
    /// <summary>sum(tolower(c[i]) * (i + 119)) over signed chars; a result of -1 is 0.</summary>
    public static int Hash(string text)
    {
        int hash = 0;
        for (int i = 0; i < text.Length; ++i)
            hash += (sbyte)char.ToLowerInvariant(text[i]) * (i + 119);
        return hash == -1 ? 0 : hash;
    }

    /// <summary>The index of the item equal to <paramref name="token"/> (case-insensitive), or -1 / an error when absent.</summary>
    public static int IndexForString(string token, IReadOnlyList<string> table, bool allowMissing)
    {
        for (int i = 0; i < table.Count; ++i)
            if (string.Equals(token, table[i], StringComparison.OrdinalIgnoreCase))
                return i;
        if (allowMissing)
            return -1;
        throw new InvalidDataException($"BG_IndexForString: unknown token '{token}'");
    }
}

/// <summary>What the script needs from outside its text: animation lengths and engine dvars.</summary>
public interface IT6AnimScriptInputs
{
    /// <summary>
    /// The player animation names the script lists (playeranimtypes.txt order: the weapon's playerAnimType is an index into it).
    /// </summary>
    IReadOnlyList<string> PlayerAnimTypes { get; }

    /// <summary>
    /// An animation's playback length in milliseconds (the anim tree entry's XAnimParts; BG_FindAnimTrees). A name the tree
    /// lacks makes <c>Scr_FindAnim</c> fail in retail; null here is the same loud error. Source of the value: ledger A-4.
    /// </summary>
    int? AnimationDuration(string animation);

    /// <summary>The animation's ground speed (animation_s.moveSpeed): ledger A-6, 0 until transcribed.</summary>
    float AnimationMoveSpeed(string animation);

    /// <summary><c>bg_playerAnimStanceAllowMovementInteruptTime</c> (default 200).</summary>
    int StanceAllowMovementInterruptTime { get; }
}

/// <summary>animation_s (0x78 bytes): one script animation with the flags the parse derives from where it is used.</summary>
public sealed class T6AnimEntry(string name)
{
    public string Name { get; } = name;
    public int Hash { get; } = T6BgString.Hash(name);
    public int Duration { get; set; }
    public uint Flags { get; set; }
    public uint Stance { get; set; }
    public ulong MoveType { get; set; }
    public float MoveSpeed { get; set; }
    public float RotSpeed { get; set; }
    public int InitialLerp { get; set; }
    public int FinalLerp { get; set; }
    public float ForceAnimRate { get; set; }
}

/// <summary>animScriptCommand_t: up to two body parts (legs/torso, or one both), their animations, durations, sound, tag.</summary>
public sealed class T6AnimScriptCommand
{
    public short[] BodyPart { get; } = new short[2];
    public short[] AnimIndex { get; } = new short[2];
    public ushort[] AnimDuration { get; } = new ushort[2];
    public string? SoundAlias { get; set; }
    public string? TagName { get; set; }
    public int Flags { get; set; }
}

/// <summary>animScriptCondition_t: the condition index (ANIM_COND_*) and its value (bit set, enum index, 1, hash or integer).</summary>
public readonly record struct T6AnimScriptCondition(int Index, uint Value);

/// <summary>animScriptItem_t: all conditions must hold; one of the commands plays.</summary>
public sealed class T6AnimScriptItem
{
    public List<T6AnimScriptCondition> Conditions { get; } = [];
    public List<T6AnimScriptCommand> Commands { get; } = [];
}

/// <summary>animScript_t: the first item whose conditions hold is chosen (BG_FirstValidItem).</summary>
public sealed class T6AnimScript
{
    public List<T6AnimScriptItem> Items { get; } = [];
}

/// <summary>animScriptData_t.</summary>
public sealed class T6AnimScriptData
{
    public const int MaxItemsPerScript = 0x80, MaxGlobalItems = 0x86e, MaxCommandsPerItem = 8;

    public List<T6AnimEntry> Animations { get; } = [];
    public List<string> Vehicles { get; } = [];
    /// <summary>Animations the script names that no loaded zone holds (Scr_FindAnim would fail the retail load).</summary>
    public List<string> MissingAnimations { get; } = [];
    /// <summary>scriptAnims[state][movetype] (a state per animStateStr entry, a script per movetype).</summary>
    public T6AnimScript[][] ScriptAnims { get; } = NewScripts(T6AnimTables.States.Length, T6AnimTables.MoveTypes.Length);
    public T6AnimScript[][] ScriptCannedAnims { get; } = NewScripts(T6AnimTables.States.Length, T6AnimTables.MoveTypes.Length);
    /// <summary>scriptStateChange[a + b] (the retail index is the sum of the two state indexes).</summary>
    public T6AnimScript[][] ScriptStateChange { get; } = NewScripts(T6AnimTables.States.Length * 2, 1);
    /// <summary>scriptEvents[animEventTypesStr index].</summary>
    public T6AnimScript[] ScriptEvents { get; } = [.. Enumerable.Range(0, T6AnimTables.EventTypes.Length).Select(_ => new T6AnimScript())];
    public int ItemCount { get; set; }

    /// <summary>defineStr / defineBits: per condition index the named bit sets (`set` lines).</summary>
    public Dictionary<int, List<(string Name, uint Bits)>> Defines { get; } = [];

    static T6AnimScript[][] NewScripts(int rows, int columns) =>
        [.. Enumerable.Range(0, rows).Select(_ => (T6AnimScript[])[.. Enumerable.Range(0, columns).Select(_ => new T6AnimScript())])];

    public int AnimationIndex(string name)
    {
        for (int i = 0; i < Animations.Count; ++i)
            if (string.Equals(Animations[i].Name, name, StringComparison.OrdinalIgnoreCase))
                return i;
        throw new InvalidDataException($"BG_AnimationIndexForString: unknown player animation '{name}'");
    }
}

public static class T6AnimScriptBuilder
{
    // Condition indexes (ANIM_COND_*, ghidra_types.h:21007) the parse and the evaluators single out.
    public const int PlayerAnimType = 0, WeaponClass = 1, NextPlayerAnimType = 2, NextWeaponClass = 3, Mounted = 4, MoveStatus = 5,
        PrevDirection = 6, Direction = 7, DmgDirection = 8, DmgType = 9, Stance = 10, Underhand = 11, Firing = 12, WeaponPosition = 13,
        Slope = 14, Perk = 15, Attachment = 16, RiotShieldNext = 17, VehicleName = 18, VehicleSeatTo = 19, VehicleSeatFrom = 20,
        VehicleAnimStage = 21, VehicleEntryPos = 22, Event = 23, Cac = 24, ConditionCount = 25;

    // scriptAnimMoveTypes_t / scriptAnimEventTypes_t / scriptAnimBodyParts_t values the flag derivation tests.
    const int MoveTypeUnused = 0, MoveTypeIdle = 1, MoveTypeWalk = 3, MoveTypeRun = 4, MoveTypeClimbUp = 5, MoveTypeClimbDown = 6,
        MoveTypeMantleUpFirst = 9, MoveTypeMantleUpCount = 10;
    const int EventDeath = 1, EventFireWeapon = 2, EventDropWeapon = 5, EventRaiseWeapon = 6, EventReload = 8,
        EventCrouchToProne = 9, EventPronToStandCount = 6, EventKnifeMelee = 18, EventKnifeMeleeCharge = 19,
        EventVehicleEnter = 22, EventVehicleCount = 3, EventScriptEvent = 25;
    const int BodyTorso = 2, BodyBoth = 3;

    // animation_s.flags bits (assigned by BG_ParseCommands; consumed by BG_Eval* / BG_PlayAnim).
    public const uint FlagClimbMoveSpeed = 0x2, FlagTurret = 0x4, FlagFire = 0x8, FlagDirLeft = 0x10, FlagDirRight = 0x20,
        FlagDirBack = 0x40, FlagDirFront = 0x80, FlagDeath = 0x100, FlagKnifeMelee = 0x400, FlagScriptEvent = 0x800,
        FlagDuration16 = 0x1000, FlagWeaponTimeScale = 0x4000, FlagWeaponDelayScale = 0x8000, FlagGrenadeAnim = 0x10000,
        FlagSlopeUp = 0x20000, FlagSlopeDown = 0x40000, FlagDmgLeft = 0x80000, FlagDmgRight = 0x100000, FlagDmgBack = 0x200000,
        FlagDmgFront = 0x400000, FlagCrouch = 0x800000, FlagProne = 0x1000000, FlagWalk = 0x2000000, FlagRun = 0x4000000,
        FlagAllowMovementInterrupt = 0x8000000, FlagReloadAnim = 0x10000000, FlagAllowReloadInterrupt = 0x20000000;
    const int DefaultInitialLerp = 0x1e;

    /// <summary>Builds animScriptData_t from the parsed script.</summary>
    public static T6AnimScriptData Build(T6AnimScriptFile file, IT6AnimScriptInputs inputs)
    {
        var data = new T6AnimScriptData();
        var tables = new ConditionTables(inputs.PlayerAnimTypes, data.Vehicles);

        // #ADD_VEHICLE (BG_AddVehicleName): the vehicle names, in order, deduplicated; the type / seats are not consumed here.
        foreach (T6AnimDirective directive in file.Directives)
            if (directive.Name.Equals("#ADD_VEHICLE", StringComparison.OrdinalIgnoreCase) && directive.Arguments.Count >= 1 &&
                !data.Vehicles.Contains(directive.Arguments[0], StringComparer.OrdinalIgnoreCase))
                data.Vehicles.Add(directive.Arguments[0]);

        // DEFINES: `set <condition> <name> = <values>` (bit-flag conditions only).
        foreach (T6AnimDefine define in file.Defines)
        {
            int index = T6BgString.IndexForString(define.Condition, ConditionNames, false);
            if (T6AnimTables.Conditions[index].Kind != T6AnimConditionKind.BitFlags)
                throw new InvalidDataException($"BG_AnimParseAnimScript: can not make a define of type '{define.Condition}'");
            uint bits = ParseConditionBits(define.Expression, tables.Values(index), index, data.Defines, out _, out _);
            if (!data.Defines.TryGetValue(index, out var list))
                data.Defines[index] = list = [];
            list.Add((define.Name, bits));
        }

        // First pass (g_pLoadAnims set): every animation name in order of first use. Retail walks the file in order; the
        // structural tree keeps the sections separate, so states, canned states, state changes and events are walked in turn
        // (the real script has one of each, in that order).
        var names = new List<string>();
        void Collect(IEnumerable<T6AnimItem> items)
        {
            foreach (T6AnimItem item in items)
                foreach (T6AnimCommand command in Parts(item))
                    if (!names.Contains(command.Animation, StringComparer.OrdinalIgnoreCase))
                        names.Add(command.Animation);
        }
        foreach (T6AnimState state in file.States.Concat(file.CannedStates))
            foreach (T6AnimMoveType move in state.MoveTypes)
                Collect(move.Items);
        foreach (T6AnimStateChange change in file.StateChanges)
            Collect(change.Items);
        foreach (T6AnimEvent scriptEvent in file.Events)
            Collect(scriptEvent.Items);
        foreach (string name in names)
        {
            // Scr_FindAnim fails the load in retail for a name the anim tree lacks. The tree is not decoded yet (A-4), so the
            // name is looked up in the loaded XAnimParts instead; a name no loaded zone holds is recorded and has length 0.
            int? duration = inputs.AnimationDuration(name);
            if (duration is null)
                data.MissingAnimations.Add(name);
            data.Animations.Add(new T6AnimEntry(name) { Duration = duration ?? 0, MoveSpeed = inputs.AnimationMoveSpeed(name) });
        }

        // Second pass: items, conditions, commands and the flags the commands set on their animations.
        foreach ((T6AnimState state, bool canned) in file.States.Select(s => (s, false)).Concat(file.CannedStates.Select(s => (s, true))))
        {
            int stateIndex = T6BgString.IndexForString(state.Name, T6AnimTables.States, false);
            foreach (T6AnimMoveType move in state.MoveTypes)
            {
                int moveType = T6BgString.IndexForString(move.Name, T6AnimTables.MoveTypes, false);
                var script = (canned ? data.ScriptCannedAnims : data.ScriptAnims)[stateIndex][moveType];
                foreach (T6AnimItem item in move.Items)
                    AddItem(data, tables, inputs, script, item, moveType, parseEvent: -1);
            }
        }
        foreach (T6AnimStateChange change in file.StateChanges)
        {
            int a = T6BgString.IndexForString(change.From, T6AnimTables.States, false);
            int b = T6BgString.IndexForString(change.To, T6AnimTables.States, false);
            foreach (T6AnimItem item in change.Items)
                AddItem(data, tables, inputs, data.ScriptStateChange[a + b][0], item, MoveTypeUnused, parseEvent: -1);
        }
        foreach (T6AnimEvent scriptEvent in file.Events)
        {
            int eventIndex = T6BgString.IndexForString(scriptEvent.Name, T6AnimTables.EventTypes, false);
            foreach (T6AnimItem item in scriptEvent.Items)
                AddItem(data, tables, inputs, data.ScriptEvents[eventIndex], item, MoveTypeUnused, eventIndex);
        }
        return data;
    }

    static readonly string[] ConditionNames = [.. T6AnimTables.Conditions.Select(c => c.Name)];

    // The value tables of the conditions (BG_ParseConditions animConditionsTable[i].values): static ones from t6mp, the
    // player-anim-type ones from playeranimtypes.txt, the vehicle one from #ADD_VEHICLE.
    sealed class ConditionTables(IReadOnlyList<string> playerAnimTypes, IReadOnlyList<string> vehicles)
    {
        public IReadOnlyList<string> Values(int index) => index switch
        {
            PlayerAnimType or NextPlayerAnimType => playerAnimTypes,
            VehicleName => vehicles,
            _ => T6AnimTables.Conditions[index].Values,
        };
    }

    // BG_ParseCommands pairs a command with the next line when the first is not `both`: legs + torso (or any body part).
    static IEnumerable<T6AnimCommand> Parts(T6AnimItem item) => item.Commands;

    static void AddItem(T6AnimScriptData data, ConditionTables tables, IT6AnimScriptInputs inputs, T6AnimScript script,
        T6AnimItem source, int parseMoveType, int parseEvent)
    {
        if (script.Items.Count >= T6AnimScriptData.MaxItemsPerScript)
            throw new InvalidDataException($"BG_AnimParseAnimScript: exceeded maximum items per script ({T6AnimScriptData.MaxItemsPerScript})");
        if (data.ItemCount >= T6AnimScriptData.MaxGlobalItems)
            throw new InvalidDataException($"BG_AnimParseAnimScript: exceeded maximum global items ({T6AnimScriptData.MaxGlobalItems})");
        var item = new T6AnimScriptItem();
        ParseConditions(source.ConditionTokens, tables, data, item, out int parseStance, out int parseMoveStatus);
        script.Items.Add(item);
        ++data.ItemCount;
        ParseCommands(data, inputs, item, source.Commands, parseMoveType, parseEvent, parseStance, parseMoveStatus);
    }

    // BG_ParseConditions (0082b690) over the line's tokens (commas attached as written).
    static void ParseConditions(IReadOnlyList<string> tokens, ConditionTables tables, T6AnimScriptData data, T6AnimScriptItem item,
        out int parseStance, out int parseMoveStatus)
    {
        parseStance = 0;       // ANIM_STANCE_STAND
        parseMoveStatus = 0;   // ANIM_MOVESTATUS_STATIONARY
        int position = 0;
        bool sawDefault = false;
        while (position < tokens.Count)
        {
            string token = tokens[position++];
            if (token.Equals("default", StringComparison.OrdinalIgnoreCase))
            {
                sawDefault = true;
                break;
            }
            int index = T6BgString.IndexForString(token, ConditionNames, false);
            T6AnimConditionRow row = T6AnimTables.Conditions[index];
            uint value;
            switch (row.Kind)
            {
                case T6AnimConditionKind.BitFlags:
                {
                    // BG_ParseConditionBits consumes tokens to the one ending in ','.
                    var run = new List<string>();
                    while (position < tokens.Count)
                    {
                        string t = tokens[position++];
                        run.Add(t);
                        if (t.EndsWith(','))
                            break;
                    }
                    value = ParseConditionBits(run, tables.Values(index), index, data.Defines, out int status, out int stance);
                    if (index == MoveStatus)
                        parseMoveStatus = status;
                    else if (index == Stance)
                        parseStance = stance;
                    break;
                }
                case T6AnimConditionKind.Value:
                {
                    if (position >= tokens.Count)
                        throw new InvalidDataException("BG_ParseConditions: expected condition value, found end of line");
                    string text = tokens[position++];
                    if (text.EndsWith(','))
                        text = text[..^1];
                    var values = tables.Values(index);
                    value = values.Count == 0 && !row.RuntimeValues
                        ? (uint)AtoI(text)
                        : (uint)T6BgString.IndexForString(text, values, false);
                    break;
                }
                case T6AnimConditionKind.Enabled:
                    value = 1;
                    break;
                default:
                {
                    if (position >= tokens.Count)
                        throw new InvalidDataException("BG_ParseConditions: expected condition value, found end of line");
                    string text = tokens[position++];
                    if (text.EndsWith(','))
                        text = text[..^1];
                    value = (uint)T6BgString.Hash(text);
                    break;
                }
            }
            item.Conditions.Add(new T6AnimScriptCondition(index, value));
        }
        if (item.Conditions.Count == 0 && !sawDefault)
            throw new InvalidDataException("BG_ParseConditions: no conditions found");
    }

    static int AtoI(string text)
    {
        int i = 0;
        while (i < text.Length && char.IsWhiteSpace(text[i]))
            ++i;
        int sign = 1;
        if (i < text.Length && text[i] is '-' or '+')
            sign = text[i++] == '-' ? -1 : 1;
        long value = 0;
        while (i < text.Length && char.IsAsciiDigit(text[i]))
            value = value * 10 + (text[i++] - '0');
        return (int)(sign * value);
    }

    // BG_ParseConditionBits (0082b1c0). Values are separated by AND (a union) and NOT (a subtraction: "NOT" is read as "-",
    // and once seen it applies to every later value of the group); `all` is every bit; a name is a define of the condition
    // or an entry of its table; `none` sets bit 0. The last token may end with ','. For movestatus and stance (when they are
    // bit-flag conditions) the parse also derives parseMovestatus / parseStance for the commands that follow.
    internal static uint ParseConditionBits(IReadOnlyList<string> tokens, IReadOnlyList<string> table, int condition,
        Dictionary<int, List<(string Name, uint Bits)>> defines, out int movestatus, out int stance)
    {
        uint bits = 0;
        bool negate = false;
        var current = new System.Text.StringBuilder();
        bool ended = false;
        string last = "";
        void Finish(string separator)
        {
            if (current.Length == 0)
            {
                if (ended)
                    throw new InvalidDataException("BG_ParseConditionBits: unexpected end of condition");
                if (separator == "-")
                {
                    negate = true;
                    return;
                }
                throw new InvalidDataException($"BG_ParseConditionBits: unexpected '{separator}'");
            }
            string name = current.ToString();
            uint value;
            if (name.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                value = 0xffffffff;
            }
            else
            {
                int define = -1;
                if (defines.TryGetValue(condition, out var list))
                    define = list.FindIndex(d => d.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (define < 0)
                {
                    int index = T6BgString.IndexForString(name, table, false);
                    if (index >= 32)
                        throw new InvalidDataException($"BG_ParseConditionBits: '{name}' is bit {index} of a 32-bit set");
                    value = 1u << index;
                }
                else
                {
                    value = defines[condition][define].Bits;
                }
            }
            if (negate)
            {
                if (bits == 0)
                    bits = 0xffffffff;
                bits &= ~value;
            }
            else
            {
                bits |= value;
            }
            current.Clear();
            if (separator == "-")
                negate = true;
        }
        for (int i = 0; i < tokens.Count; ++i)
        {
            string token = tokens[i];
            if (token.EndsWith(','))
            {
                ended = true;
                token = token[..^1];
            }
            last = token;
            if (token.Length == 0)
                break;
            if (token.Equals("none", StringComparison.OrdinalIgnoreCase))
            {
                bits |= 1;
                if (ended)
                    break;
                continue;
            }
            string separator = token.Equals("NOT", StringComparison.OrdinalIgnoreCase) ? "-"
                : token.Equals("AND", StringComparison.OrdinalIgnoreCase) ? "AND" : "";
            if (separator.Length == 0)
            {
                if (current.Length != 0)
                    current.Append(' ');
                current.Append(token);
            }
            if (separator.Length != 0 || ended)
                Finish(separator.Length != 0 ? separator : token);
            if (ended)
                break;
        }
        if (!ended)
        {
            // End of the line: the retail loop reads an empty token (bVar2) and finishes the pending name.
            // With nothing pending (a trailing `none`) it simply ends (0082b3c9); a trailing AND / NOT is the error.
            ended = true;
            if (current.Length != 0 || last.Equals("AND", StringComparison.OrdinalIgnoreCase) || last.Equals("NOT", StringComparison.OrdinalIgnoreCase))
                Finish(last.Equals("NOT", StringComparison.OrdinalIgnoreCase) ? "-" : last);
        }
        movestatus = condition == MoveStatus ? ((bits & 4) != 0 ? 2 : (int)((bits & 0xff) >> 1 & 1)) : 0;
        stance = condition == Stance ? ((bits & 4) == 0 ? (int)((bits & 0xff) >> 1 & 1) : 2) : 0;
        return bits;
    }

    // BG_ParseCommands (0082b920), second pass.
    static void ParseCommands(T6AnimScriptData data, IT6AnimScriptInputs inputs, T6AnimScriptItem item, IReadOnlyList<T6AnimCommand> lines,
        int parseMoveType, int parseEvent, int parseStance, int parseMoveStatus)
    {
        int i = 0;
        while (i < lines.Count)
        {
            if (item.Commands.Count >= T6AnimScriptData.MaxCommandsPerItem)
                throw new InvalidDataException($"BG_ParseCommands: exceeded maximum number of animations ({T6AnimScriptData.MaxCommandsPerItem})");
            var command = new T6AnimScriptCommand();
            item.Commands.Add(command);
            // A command is one `both` line, or a first body part and, when the next line starts with one, a second.
            for (int part = 0; part < 2 && i < lines.Count; ++part)
            {
                T6AnimCommand line = lines[i];
                int body = T6BgString.IndexForString(line.Part, T6AnimTables.BodyParts, true);
                if (part == 0 && body <= 0)
                    throw new InvalidDataException($"BG_ParseCommands: line {line.Line}: '{line.Part}' is not a body part");
                if (part == 1 && body <= 0)
                    break;
                command.BodyPart[part] = (short)body;
                ++i;
                int animation = data.AnimationIndex(line.Animation);
                command.AnimIndex[part] = (short)animation;
                T6AnimEntry entry = data.Animations[animation];
                command.AnimDuration[part] = (ushort)entry.Duration;
                if ((uint)command.AnimDuration[part] != (uint)entry.Duration)
                    entry.Flags |= FlagDuration16;
                DeriveAnimationFlags(entry, item, body, parseMoveType, parseEvent, parseStance, parseMoveStatus, inputs);
                ParseOptions(command, part, entry, line);
                if (body == BodyBoth)
                    break;
            }
        }
    }

    // The block after the animation name in BG_ParseCommands that marks the animation with how it is used.
    static void DeriveAnimationFlags(T6AnimEntry entry, T6AnimScriptItem item, int bodyPart, int parseMoveType, int parseEvent,
        int parseStance, int parseMoveStatus, IT6AnimScriptInputs inputs)
    {
        if (!(parseMoveType == MoveTypeUnused && parseEvent == 0) && bodyPart != BodyTorso)
        {
            entry.Stance |= 1u << parseStance;
            entry.MoveType |= parseMoveType < 64 ? 1UL << parseMoveType : 0;
            if (parseMoveStatus == 2)
                entry.Flags |= FlagRun;
            else if (parseMoveStatus == 1)
                entry.Flags |= FlagWalk;
            if ((parseMoveType == MoveTypeClimbUp || parseMoveType == MoveTypeClimbDown) && entry.MoveSpeed != 0f)
                entry.Flags |= FlagClimbMoveSpeed;
            foreach (T6AnimScriptCondition condition in item.Conditions)
            {
                uint value = condition.Value;
                switch (condition.Index)
                {
                    case Direction:
                        entry.Flags |= value switch { 3 => FlagDirLeft, 4 => FlagDirRight, 2 => FlagDirBack, 1 => FlagDirFront, _ => 0 };
                        break;
                    case Slope:
                        entry.Flags |= value switch { 1 => FlagSlopeUp, 2 => FlagSlopeDown, _ => 0 };
                        break;
                    case DmgDirection:
                        entry.Flags |= value switch { 3 => FlagDmgLeft, 4 => FlagDmgRight, 2 => FlagDmgBack, 1 => FlagDmgFront, _ => 0 };
                        break;
                    case MoveStatus:
                        if (value == 2)
                            entry.Flags |= FlagRun;
                        else if (value == 1)
                            entry.Flags |= FlagWalk;
                        else if (value == 0)
                            entry.Flags &= 0xf9ffffff;
                        break;
                    case Stance:
                        if (value == 1)
                            entry.Flags |= FlagCrouch;
                        else if (value == 2)
                            entry.Flags |= FlagProne;
                        else
                            entry.Flags &= 0xfe7fffff;
                        break;
                }
            }
        }
        if (parseMoveType == MoveTypeIdle || parseEvent == EventScriptEvent)
            entry.MoveSpeed = 0f;
        if (parseMoveType == MoveTypeRun)
            entry.Flags |= FlagRun;
        else if (parseMoveType == MoveTypeWalk)
            entry.Flags |= FlagWalk;
        if (parseEvent == EventFireWeapon)
        {
            entry.Flags |= FlagFire;
            entry.InitialLerp = DefaultInitialLerp;
        }
        else if (parseEvent is EventKnifeMelee or EventKnifeMeleeCharge)
        {
            entry.Flags |= FlagKnifeMelee;
        }
        else if (parseEvent == EventDeath)
        {
            entry.MoveSpeed = 0f;
            entry.RotSpeed = 0f;
            entry.Flags |= FlagDeath;
        }
        else if (parseEvent == EventReload)
        {
            entry.MoveSpeed = 0f;
            entry.Flags |= FlagReloadAnim;
        }
        else if ((uint)(parseMoveType - MoveTypeMantleUpFirst) < MoveTypeMantleUpCount)
        {
            entry.MoveSpeed = 0f;
            entry.RotSpeed = 0f;
        }
        else if ((uint)(parseEvent - EventVehicleEnter) < EventVehicleCount)
        {
            entry.MoveSpeed = 0f;
            entry.RotSpeed = 0f;
        }
        else if (parseEvent == EventScriptEvent)
        {
            entry.Flags |= FlagScriptEvent;
        }
        else if (parseEvent is EventDropWeapon or EventRaiseWeapon)
        {
            entry.Flags |= FlagAllowReloadInterrupt;
        }
        else if ((uint)(parseEvent - EventCrouchToProne) < EventPronToStandCount && inputs.StanceAllowMovementInterruptTime > 0)
        {
            entry.Flags |= FlagAllowMovementInterrupt;
        }
    }

    // The options after the animation: `duration N`, `turretanim`, `blendtime N`, `blendouttime N`, `attach <tag>`,
    // `turn_to_turret`, `throw_grenade`, `grenadeAnim`, `allowMovementInterrupt`, `allowReloadInterrupt`, `weaponTimeScale`,
    // `weaponDelayScale`, `animrate F`, then `sound <alias>`; anything else is an error.
    static void ParseOptions(T6AnimScriptCommand command, int part, T6AnimEntry entry, T6AnimCommand line)
    {
        var options = line.Options;
        for (int i = 0; i < options.Count; ++i)
        {
            string option = options[i];
            string Argument(string what) => i + 1 < options.Count ? options[++i] : throw new InvalidDataException($"BG_ParseCommands: expected {what}");
            switch (option.ToLowerInvariant())
            {
                case "duration":
                    command.AnimDuration[part] = (ushort)AtoI(Argument("duration value"));
                    break;
                case "turretanim":
                    entry.Flags |= FlagTurret;
                    if (command.BodyPart[part] != BodyBoth)
                        throw new InvalidDataException("BG_ParseCommands: Turret animations can only be played on the 'both' body part");
                    break;
                case "blendtime":
                    entry.InitialLerp = AtoI(Argument("blendtime value"));
                    break;
                case "blendouttime":
                    entry.FinalLerp = AtoI(Argument("blendtime value"));
                    break;
                case "attach":
                    command.TagName = Argument("attach tag name");
                    break;
                case "turn_to_turret":
                    command.Flags |= 2;
                    break;
                case "throw_grenade":
                    command.Flags |= 1;
                    break;
                case "grenadeanim":
                    entry.Flags |= FlagGrenadeAnim;
                    break;
                case "allowmovementinterrupt":
                    entry.Flags |= FlagAllowMovementInterrupt;
                    break;
                case "allowreloadinterrupt":
                    entry.Flags |= FlagAllowReloadInterrupt;
                    break;
                case "weapontimescale":
                    entry.Flags |= FlagWeaponTimeScale;
                    break;
                case "weapondelayscale":
                    entry.Flags |= FlagWeaponDelayScale;
                    break;
                case "animrate":
                    entry.ForceAnimRate = float.Parse(Argument("animrate value"), CultureInfo.InvariantCulture);
                    break;
                case "sound":
                {
                    string alias = Argument("sound");
                    if (alias.Contains(".wav", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("BG_ParseCommands: wav files not supported, only sound scripts");
                    command.SoundAlias = alias;
                    break;
                }
                default:
                    throw new InvalidDataException($"BG_ParseCommands: unknown parameter '{option}'");
            }
        }
    }
}
