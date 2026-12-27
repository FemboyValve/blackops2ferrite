using System.Text;

namespace T6.Content;

// The player animation script (rawfile "mp/playeranim.script", Docs/T6ModelAnimScope.md section 2.7 / 8): the text the
// retail client and server parse with BG_AnimParseAnimScript (0082c8a0, ES/CIL_library/source_part09.cpp:1140) into
// animScriptData_t, and that BG_AnimScriptAnimation / BG_AnimScriptEvent evaluate.
//
// This is the STRUCTURAL layer: a lossless syntax tree with the retail nesting rules. It keeps every condition as the
// retail text (name plus its value tokens) and every command as written, and does not resolve a condition name to its
// animConditionsTable kind / value table (the table lives in the t6mp image: ledger A-1) or expand the
// #FOR_ALL_VEHICLES loops (A-2). Those are the next layers (T6AnimConditions, evaluation); they consume this tree and
// are not guessed here.
//
// Syntax (BG_AnimParseAnimScript):
//   mode keyword (animParseModesStr): DEFINES | ANIMATIONS | CANNED_ANIMATIONS | STATECHANGES | EVENTS | FORCELOAD
//   DEFINES:                `set <condition> <name> = <value> [AND|NOT <value> ...]`, `#ADD_VEHICLE ...`, `#IF ...`, `#END_IF`
//   ANIMATIONS / CANNED:    `STATE <state> {  <movetype> {  <conditions> {  <command>*  }*  }*  }`
//   STATECHANGES:           `statechange <state> <state> {  <conditions> {  <command>*  }*  }`
//   EVENTS:                 `<event> {  <conditions> {  <command>*  }*  }`
//   conditions:             `default` or `<name> [<value tokens>] , <name> ...` on one line (a token ending in ',' ends a value)
//   command:                `<both|legs|torso|turret> <animation> [options...]`
// Comments are `//` to end of line and `/* ... */` (Com_ParseExt).
public static class T6PlayerAnimScript
{
    public static T6AnimScriptFile Parse(string text, string name = "playeranim.script")
    {
        var lines = ExpandVehicles(Tokenize(text, name), name);
        var file = new T6AnimScriptFile(name);
        var cursor = new Cursor(lines, name);
        T6AnimScriptMode mode = T6AnimScriptMode.None;
        while (cursor.More)
        {
            Line line = cursor.Peek();
            // A mode keyword is a line with exactly that token (BG_IndexForString(token, animParseModesStr, 1)).
            if (line.Tokens.Count == 1 && TryMode(line.Tokens[0], out var next))
            {
                cursor.Next();
                mode = next;
                continue;
            }
            switch (mode)
            {
                case T6AnimScriptMode.Defines:
                    cursor.Next();
                    ParseDefineLine(file, line);
                    break;
                case T6AnimScriptMode.Animations:
                case T6AnimScriptMode.CannedAnimations:
                    ParseState(file, cursor, canned: mode == T6AnimScriptMode.CannedAnimations);
                    break;
                case T6AnimScriptMode.StateChanges:
                    ParseStateChange(file, cursor);
                    break;
                case T6AnimScriptMode.Events:
                    ParseEvent(file, cursor);
                    break;
                case T6AnimScriptMode.ForceLoad:
                    cursor.Next();
                    file.ForceLoad.AddRange(line.Tokens);
                    break;
                default:
                    throw cursor.Error(line, $"text before any mode keyword: '{line.Tokens[0]}'");
            }
        }
        return file;
    }

    static readonly string[] ModeNames = ["defines", "animations", "canned_animations", "statechanges", "events", "forceload"];

    static bool TryMode(string token, out T6AnimScriptMode mode)
    {
        int index = Array.FindIndex(ModeNames, m => string.Equals(m, token, StringComparison.OrdinalIgnoreCase));
        mode = index < 0 ? T6AnimScriptMode.None : (T6AnimScriptMode)(index + 1);
        return index >= 0;
    }

    static void ParseDefineLine(T6AnimScriptFile file, Line line)
    {
        string first = line.Tokens[0];
        if (first.StartsWith('#'))
        {
            file.Directives.Add(new T6AnimDirective(line.Number, first, [.. line.Tokens.Skip(1)]));
            return;
        }
        if (!string.Equals(first, "set", StringComparison.OrdinalIgnoreCase) || line.Tokens.Count < 5 || line.Tokens[3] != "=")
            throw new InvalidDataException($"{file.Name}({line.Number}): expected 'set <condition> <name> = <values>', got '{string.Join(' ', line.Tokens)}'");
        file.Defines.Add(new T6AnimDefine(line.Number, line.Tokens[1], line.Tokens[2], [.. line.Tokens.Skip(4)]));
    }

    static void ParseState(T6AnimScriptFile file, Cursor cursor, bool canned)
    {
        Line header = cursor.Next();
        if (IsDirective(header))
        {
            file.Directives.Add(new T6AnimDirective(header.Number, header.Tokens[0], [.. header.Tokens.Skip(1)]));
            return;
        }
        if (header.Tokens.Count != 2 || !string.Equals(header.Tokens[0], "state", StringComparison.OrdinalIgnoreCase))
            throw cursor.Error(header, "expected 'state <type>'");
        cursor.ExpectOpen(header);
        var state = new T6AnimState(header.Number, header.Tokens[1]);
        while (!cursor.TryClose())
        {
            Line moveLine = cursor.Next();
            if (IsDirective(moveLine))
            {
                state.Directives.Add(new T6AnimDirective(moveLine.Number, moveLine.Tokens[0], [.. moveLine.Tokens.Skip(1)]));
                continue;
            }
            if (moveLine.Tokens.Count != 1)
                throw cursor.Error(moveLine, "expected a movement type");
            cursor.ExpectOpen(moveLine);
            var move = new T6AnimMoveType(moveLine.Number, moveLine.Tokens[0]);
            ParseItems(cursor, move.Items, move.Directives);
            state.MoveTypes.Add(move);
        }
        (canned ? file.CannedStates : file.States).Add(state);
    }

    static void ParseStateChange(T6AnimScriptFile file, Cursor cursor)
    {
        Line header = cursor.Next();
        if (header.Tokens.Count != 3 || !string.Equals(header.Tokens[0], "statechange", StringComparison.OrdinalIgnoreCase))
            throw cursor.Error(header, "expected 'statechange <state> <state>'");
        cursor.ExpectOpen(header);
        var change = new T6AnimStateChange(header.Number, header.Tokens[1], header.Tokens[2]);
        ParseItems(cursor, change.Items, change.Directives);
        file.StateChanges.Add(change);
    }

    static void ParseEvent(T6AnimScriptFile file, Cursor cursor)
    {
        Line header = cursor.Next();
        if (IsDirective(header))
        {
            file.Directives.Add(new T6AnimDirective(header.Number, header.Tokens[0], [.. header.Tokens.Skip(1)]));
            return;
        }
        if (header.Tokens.Count != 1)
            throw cursor.Error(header, "expected an event name");
        cursor.ExpectOpen(header);
        var scriptEvent = new T6AnimEvent(header.Number, header.Tokens[0]);
        ParseItems(cursor, scriptEvent.Items, scriptEvent.Directives);
        file.Events.Add(scriptEvent);
    }

    // The items of a block whose '{' was consumed: `<conditions> { <commands> }` until the closing '}'.
    static void ParseItems(Cursor cursor, List<T6AnimItem> items, List<T6AnimDirective> directives)
    {
        while (!cursor.TryClose())
        {
            Line conditions = cursor.Next();
            if (IsDirective(conditions))
            {
                directives.Add(new T6AnimDirective(conditions.Number, conditions.Tokens[0], [.. conditions.Tokens.Skip(1)]));
                continue;
            }
            cursor.ExpectOpen(conditions);
            var item = new T6AnimItem(conditions.Number, ParseConditions(conditions, cursor), conditions.Tokens);
            while (!cursor.TryClose())
            {
                Line command = cursor.Next();
                if (IsDirective(command))
                {
                    item.Directives.Add(new T6AnimDirective(command.Number, command.Tokens[0], [.. command.Tokens.Skip(1)]));
                    continue;
                }
                if (command.Tokens.Count < 2)
                    throw cursor.Error(command, "expected '<both|legs|torso|turret> <animation> [options]'");
                // The animation is the tokens joined by '+' (BG_ParseCommands appends each token and continues while the next is "+").
                var tokens = command.Tokens;
                string animation = tokens[1];
                int next = 2;
                while (next + 1 < tokens.Count && tokens[next] == "+")
                {
                    animation += tokens[next + 1];
                    next += 2;
                }
                item.Commands.Add(new T6AnimCommand(command.Number, tokens[0], animation, [.. tokens.Skip(next)]));
            }
            items.Add(item);
        }
    }

    // BG_ParseConditions: `default` ends the list; otherwise `name value...` groups separated by a token ending in ','.
    static List<T6AnimCondition> ParseConditions(Line line, Cursor cursor)
    {
        var conditions = new List<T6AnimCondition>();
        var current = new List<string>();
        void Flush()
        {
            if (current.Count == 0)
                return;
            conditions.Add(new T6AnimCondition(current[0], [.. current.Skip(1)]));
            current.Clear();
        }
        foreach (string token in line.Tokens)
        {
            string text = token.EndsWith(',') ? token[..^1] : token;
            if (text.Length != 0)
                current.Add(text);
            if (token.EndsWith(','))
                Flush();
        }
        Flush();
        if (conditions.Count == 0)
            throw cursor.Error(line, "no conditions found");
        return conditions;
    }

    const string ForAllVehicles = "#FOR_ALL_VEHICLES", EndForAllVehicles = "#END_FOR_ALL_VEHICLES", VehicleVariable = "%vehicle_name";

    // #FOR_ALL_VEHICLES ... #END_FOR_ALL_VEHICLES (BG_AnimParseAnimScript): the enclosed lines are parsed once per vehicle
    // registered by #ADD_VEHICLE so far, in registration order, with %vehicle_name standing for that vehicle's name; the
    // markers themselves vanish. %vehicle_name outside a loop is an error (BG_ParseConditions / BG_ParseCommands).
    static List<Line> ExpandVehicles(List<Line> lines, string name)
    {
        var vehicles = new List<string>();
        var result = new List<Line>();
        for (int i = 0; i < lines.Count; ++i)
        {
            Line line = lines[i];
            string first = line.Tokens[0];
            if (first.Equals("#ADD_VEHICLE", StringComparison.OrdinalIgnoreCase))
            {
                if (line.Tokens.Count < 3)
                    throw new InvalidDataException($"{name}({line.Number}): expected #ADD_VEHICLE <vehicle_name> <default/tank>");
                if (!vehicles.Contains(line.Tokens[1], StringComparer.OrdinalIgnoreCase))
                    vehicles.Add(line.Tokens[1]);
            }
            if (first.Equals(EndForAllVehicles, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"{name}({line.Number}): {EndForAllVehicles} without {ForAllVehicles}");
            if (!first.Equals(ForAllVehicles, StringComparison.OrdinalIgnoreCase))
            {
                if (line.Tokens.Any(t => t.Contains(VehicleVariable, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException($"{name}({line.Number}): {VehicleVariable} used outside a {ForAllVehicles} loop");
                result.Add(line);
                continue;
            }
            int end = i + 1;
            while (end < lines.Count && !lines[end].Tokens[0].Equals(EndForAllVehicles, StringComparison.OrdinalIgnoreCase))
                ++end;
            if (end >= lines.Count)
                throw new InvalidDataException($"{name}({line.Number}): expected {EndForAllVehicles}, reached end of file");
            foreach (string vehicle in vehicles)
                for (int k = i + 1; k < end; ++k)
                    result.Add(new Line(lines[k].Number, [.. lines[k].Tokens.Select(t => t.Replace(VehicleVariable, vehicle, StringComparison.OrdinalIgnoreCase))]));
            i = end;
        }
        return result;
    }

    static bool IsDirective(Line line) => line.Tokens[0].StartsWith('#');

    sealed record Line(int Number, List<string> Tokens);

    // Com_ParseExt: whitespace-separated tokens, '{' and '}' always tokens of their own, `//` and `/* */` comments.
    static List<Line> Tokenize(string text, string name)
    {
        var lines = new List<Line>();
        var tokens = new List<string>();
        var token = new StringBuilder();
        int number = 1, tokenLine = 1;
        bool block = false;
        void EndToken()
        {
            if (token.Length != 0)
            {
                tokens.Add(token.ToString());
                token.Clear();
            }
        }
        void EndLine()
        {
            EndToken();
            if (tokens.Count != 0)
                lines.Add(new Line(tokenLine, [.. tokens]));
            tokens.Clear();
        }
        for (int i = 0; i < text.Length; ++i)
        {
            char c = text[i];
            if (block)
            {
                if (c == '*' && i + 1 < text.Length && text[i + 1] == '/')
                {
                    block = false;
                    ++i;
                }
                else if (c == '\n')
                {
                    ++number;
                }
                continue;
            }
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                while (i < text.Length && text[i] != '\n')
                    ++i;
                --i;
                continue;
            }
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                EndToken();
                block = true;
                ++i;
                continue;
            }
            if (c == '\n')
            {
                EndLine();
                ++number;
                tokenLine = number;
            }
            else if (c is ' ' or '\t' or '\r')
            {
                EndToken();
            }
            else if (c is '{' or '}')
            {
                EndToken();
                if (tokens.Count == 0)
                    tokenLine = number;
                tokens.Add(c.ToString());
            }
            else
            {
                if (tokens.Count == 0 && token.Length == 0)
                    tokenLine = number;
                token.Append(c);
            }
        }
        EndLine();
        if (block)
            throw new InvalidDataException($"{name}: unterminated /* comment");
        // A line holding braces next to other tokens ("state COMBAT {", "} }") becomes one line per brace.
        var split = new List<Line>();
        foreach (Line line in lines)
        {
            var run = new List<string>();
            foreach (string t in line.Tokens)
            {
                if (t is "{" or "}")
                {
                    if (run.Count != 0)
                        split.Add(new Line(line.Number, [.. run]));
                    run.Clear();
                    split.Add(new Line(line.Number, [t]));
                }
                else
                {
                    run.Add(t);
                }
            }
            if (run.Count != 0)
                split.Add(new Line(line.Number, [.. run]));
        }
        return split;
    }

    sealed class Cursor(List<Line> lines, string name)
    {
        int position_;

        public bool More => position_ < lines.Count;

        public Line Peek() => lines[position_];

        public Line Next() => position_ < lines.Count ? lines[position_++]
            : throw new InvalidDataException($"{name}: unexpected end of file");

        public InvalidDataException Error(Line line, string message) => new($"{name}({line.Number}): {message}");

        public void ExpectOpen(Line header)
        {
            if (!More || Peek().Tokens is not ["{"])
                throw Error(header, "expected '{' after the header");
            ++position_;
        }

        // Consumes a '}' when it is next.
        public bool TryClose()
        {
            if (!More)
                throw new InvalidDataException($"{name}: unexpected end of file (missing '}}')");
            if (Peek().Tokens is ["}"])
            {
                ++position_;
                return true;
            }
            return false;
        }
    }
}

/// <summary>animParseModesStr order.</summary>
public enum T6AnimScriptMode { None = 0, Defines, Animations, CannedAnimations, StateChanges, Events, ForceLoad }

/// <summary>The parsed script (structure only).</summary>
public sealed class T6AnimScriptFile(string name)
{
    public string Name { get; } = name;
    public List<T6AnimDefine> Defines { get; } = [];
    public List<T6AnimDirective> Directives { get; } = [];
    public List<T6AnimState> States { get; } = [];
    public List<T6AnimState> CannedStates { get; } = [];
    public List<T6AnimStateChange> StateChanges { get; } = [];
    public List<T6AnimEvent> Events { get; } = [];
    public List<string> ForceLoad { get; } = [];
}

/// <summary>`set &lt;condition&gt; &lt;name&gt; = &lt;value expression&gt;`: a named bit set of one bit-flag condition.</summary>
public sealed record T6AnimDefine(int Line, string Condition, string Name, IReadOnlyList<string> Expression);

/// <summary>A `#` pre-processor line (#ADD_VEHICLE, #IF, #END_IF, #FOR_ALL_VEHICLES, ...), kept verbatim.</summary>
public sealed record T6AnimDirective(int Line, string Name, IReadOnlyList<string> Arguments);

public sealed class T6AnimState(int line, string name)
{
    public int Line { get; } = line;
    public string Name { get; } = name;
    public List<T6AnimMoveType> MoveTypes { get; } = [];
    public List<T6AnimDirective> Directives { get; } = [];
}

public sealed class T6AnimMoveType(int line, string name)
{
    public int Line { get; } = line;
    public string Name { get; } = name;
    public List<T6AnimItem> Items { get; } = [];
    public List<T6AnimDirective> Directives { get; } = [];
}

public sealed class T6AnimStateChange(int line, string from, string to)
{
    public int Line { get; } = line;
    public string From { get; } = from;
    public string To { get; } = to;
    public List<T6AnimItem> Items { get; } = [];
    public List<T6AnimDirective> Directives { get; } = [];
}

public sealed class T6AnimEvent(int line, string name)
{
    public int Line { get; } = line;
    public string Name { get; } = name;
    public List<T6AnimItem> Items { get; } = [];
    public List<T6AnimDirective> Directives { get; } = [];
}

/// <summary>One condition group of an item: its name and value tokens as written ("weaponclass" ["pistol", "AND", "pistol_spread"]).</summary>
public sealed record T6AnimCondition(string Name, IReadOnlyList<string> Values)
{
    public bool IsDefault => string.Equals(Name, "default", StringComparison.OrdinalIgnoreCase);
}

/// <summary>`&lt;conditions&gt; { commands }`: retail picks the first item of a block whose conditions match (BG_FirstValidItem).</summary>
public sealed class T6AnimItem(int line, IReadOnlyList<T6AnimCondition> conditions, IReadOnlyList<string> conditionTokens)
{
    public int Line { get; } = line;
    /// <summary>The condition line's tokens exactly as written (commas attached): what BG_ParseConditions consumes.</summary>
    public IReadOnlyList<string> ConditionTokens { get; } = conditionTokens;
    public IReadOnlyList<T6AnimCondition> Conditions { get; } = conditions;
    public List<T6AnimCommand> Commands { get; } = [];
    public List<T6AnimDirective> Directives { get; } = [];
}

/// <summary>`&lt;both|legs|torso|turret&gt; &lt;animation&gt; [options]`.</summary>
public sealed record T6AnimCommand(int Line, string Part, string Animation, IReadOnlyList<string> Options);
