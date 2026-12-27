using System.IO.Compression;
using System.Text;

namespace T6.Content;

// The anim tree rawfile (animtrees/<name>.atr): the list of XAnimParts a script may name and how they are grouped into
// XAnim nodes (BG_FindAnimTree -> Scr_FindAnimTree; parsed by Scr_LoadAnimTreeInternal 0076ee40 -> Scr_AnimTreeParse
// 0076e210 -> AnimTreeParseInternal 0076e000 / GetAnimTreeParseProperties 0076d080).
//
// Container (Scr_ReadFile_FastFile 00772990): the rawfile buffer is `u32 uncompressedLength` followed by a raw deflate
// stream (the loader calls Com_DecompressWithZLib on buffer + 4 with the rawfile's `len`); the product is the text.
// Text grammar, as read from the tree and the property table (propertyNames 00bc1cd4):
//   <node> [ ':' <property>... ] '{' <children> '}'      a group; children are nodes or leaves
//   <name>                                               a leaf: the name of an XAnimParts (an animation)
// Comments are `//` to end of line and `/* */`. Properties and the XAnim flag bits they set:
//   loopsync 0x1, nonloopsync 0x2, complete 0x8, additive 0x10, client 0x20, separate 0x40.
// (bit 0x4 XANIM_SYNC_ROOT is set by the tree structure, not by a property.)

[Flags]
public enum T6AnimNodeFlags : uint
{
    None = 0,
    LoopSyncTime = 0x1,
    NonLoopSyncTime = 0x2,
    SyncRoot = 0x4,
    Complete = 0x8,
    Additive = 0x10,
    Client = 0x20,
    Separate = 0x40,
}

/// <summary>A group node or a leaf (an animation) of the tree.</summary>
public sealed class T6AnimTreeNode(string name, T6AnimNodeFlags flags, int line)
{
    public string Name { get; } = name;
    public T6AnimNodeFlags Flags { get; } = flags;
    public int Line { get; } = line;
    public T6AnimTreeNode? Parent { get; internal set; }
    public List<T6AnimTreeNode> Children { get; } = [];
    public Dictionary<string, float> OperatorOptions { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>A leaf names an XAnimParts and has no braces.</summary>
    public bool IsLeaf { get; internal set; }
}

public sealed class T6AnimTree
{
    public const string AtrPrefix = "animtrees/", AtrExtension = ".atr";
    // propertyNames[6] in table order (GetAnimTreeParseProperties maps index i to the flag in the same position).
    static readonly (string Name, T6AnimNodeFlags Flag)[] Properties =
    [
        ("loopsync", T6AnimNodeFlags.LoopSyncTime), ("nonloopsync", T6AnimNodeFlags.NonLoopSyncTime),
        ("complete", T6AnimNodeFlags.Complete), ("additive", T6AnimNodeFlags.Additive),
        ("client", T6AnimNodeFlags.Client), ("separate", T6AnimNodeFlags.Separate),
    ];

    public string Name { get; }
    public List<T6AnimTreeNode> Roots { get; } = [];
    readonly Dictionary<string, T6AnimTreeNode> leaves_ = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, T6AnimTreeNode> groups_ = new(StringComparer.OrdinalIgnoreCase);

    T6AnimTree(string name) => Name = name;

    /// <summary>Every animation (leaf) name, in tree order.</summary>
    public IEnumerable<string> Animations => Walk(Roots).Where(n => n.IsLeaf).Select(n => n.Name);

    /// <summary>The leaf of an animation name (Scr_FindAnim), or null when the tree does not define it.</summary>
    public T6AnimTreeNode? FindAnimation(string name) => leaves_.GetValueOrDefault(name);

    /// <summary>The group of that name (Scr_FindAnimTree entries such as "main", "torso", "legs", "head").</summary>
    public T6AnimTreeNode? FindGroup(string name) => groups_.GetValueOrDefault(name);

    static IEnumerable<T6AnimTreeNode> Walk(IEnumerable<T6AnimTreeNode> nodes)
    {
        foreach (T6AnimTreeNode node in nodes)
        {
            yield return node;
            foreach (T6AnimTreeNode child in Walk(node.Children))
                yield return child;
        }
    }

    /// <summary>
    /// The text of an .atr rawfile buffer: the leading u32 is the uncompressed length, the rest a raw deflate stream.
    /// </summary>
    public static string DecodeAtr(ReadOnlySpan<byte> rawfile)
    {
        if (rawfile.Length < 5)
            throw new InvalidDataException(".atr rawfile is shorter than its length prefix");
        uint length = BitConverter.ToUInt32(rawfile[..4]);
        using var input = new MemoryStream(rawfile[4..].ToArray());
        using var inflate = new DeflateStream(input, CompressionMode.Decompress);
        var output = new byte[length];
        int read = 0;
        while (read < output.Length)
        {
            int n = inflate.Read(output, read, output.Length - read);
            if (n == 0)
                break;
            read += n;
        }
        if (read != output.Length)
            throw new InvalidDataException($".atr inflated to {read} of {length} bytes");
        return Encoding.Latin1.GetString(output);
    }

    /// <summary>Parses the tree text.</summary>
    public static T6AnimTree Parse(string text, string name)
    {
        var tree = new T6AnimTree(name);
        var tokens = Tokenize(text);
        int position = 0;
        while (position < tokens.Count)
            tree.Roots.Add(tree.ParseNode(tokens, ref position, null, name));
        foreach (T6AnimTreeNode node in Walk(tree.Roots))
        {
            var table = node.IsLeaf ? tree.leaves_ : tree.groups_;
            // A group and a leaf may share a name only across the two tables; a repeated name keeps the first (retail
            // resolves a name to its first definition).
            table.TryAdd(node.Name, node);
        }
        return tree;
    }

    T6AnimTreeNode ParseNode(List<Token> tokens, ref int position, T6AnimTreeNode? parent, string file)
    {
        Token name = tokens[position++];
        if (name.Text is "{" or "}" or ":")
            throw new InvalidDataException($"{file}({name.Line}): unexpected '{name.Text}'");
        var options = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        if (position < tokens.Count && tokens[position].Text == "[")
        {
            ++position;
            while (position < tokens.Count && tokens[position].Text != "]")
            {
                Token option = tokens[position++];
                if (position >= tokens.Count || tokens[position++].Text != "=")
                    throw new InvalidDataException($"{file}({option.Line}): Operator options must have an '=' sign after the name.");
                if (position >= tokens.Count || !float.TryParse(tokens[position++].Text,
                    System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float value))
                    throw new InvalidDataException($"{file}({option.Line}): Values can currently only be numbers.");
                options.Add(option.Text, value);
                if (position < tokens.Count && tokens[position].Text == ",") ++position;
                else if (position >= tokens.Count || tokens[position].Text != "]")
                    throw new InvalidDataException($"{file}({option.Line}): The list of values is not properly comma delimited.");
            }
            if (position >= tokens.Count) throw new InvalidDataException($"{file}: Operator option list is not closed.");
            ++position;
        }
        var flags = T6AnimNodeFlags.None;
        bool hasProperties = false;
        if (position < tokens.Count && tokens[position].Text == ":")
        {
            ++position;
            hasProperties = true;
            while (position < tokens.Count && tokens[position].Text is not ("{" or "}"))
            {
                Token property = tokens[position];
                int index = Array.FindIndex(Properties, p => p.Name.Equals(property.Text, StringComparison.OrdinalIgnoreCase));
                if (index < 0)
                    throw new InvalidDataException($"{file}({property.Line}): Unknown XAnimTree anim property: \"{property.Text}\"");
                flags |= Properties[index].Flag;
                ++position;
            }
        }
        var node = new T6AnimTreeNode(name.Text, flags, name.Line) { Parent = parent };
        foreach (var option in options) node.OperatorOptions.Add(option.Key, option.Value);
        if (position < tokens.Count && tokens[position].Text == "{")
        {
            ++position;
            while (true)
            {
                if (position >= tokens.Count)
                    throw new InvalidDataException($"{file}({name.Line}): '{name.Text}' is not closed");
                if (tokens[position].Text == "}")
                {
                    ++position;
                    break;
                }
                node.Children.Add(ParseNode(tokens, ref position, node, file));
            }
            return node;
        }
        if (hasProperties)
            throw new InvalidDataException($"{file}({name.Line}): '{name.Text}' has properties but no block");
        node.IsLeaf = true;
        return node;
    }

    readonly record struct Token(string Text, int Line);

    static List<Token> Tokenize(string text)
    {
        var tokens = new List<Token>();
        var current = new StringBuilder();
        int line = 1, tokenLine = 1;
        bool block = false;
        void End()
        {
            if (current.Length != 0)
            {
                tokens.Add(new Token(current.ToString(), tokenLine));
                current.Clear();
            }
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
                    ++line;
                }
                continue;
            }
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                End();
                while (i < text.Length && text[i] != '\n')
                    ++i;
                --i;
                continue;
            }
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                End();
                block = true;
                ++i;
                continue;
            }
            if (c == '\n')
            {
                End();
                ++line;
            }
            else if (c is ' ' or '\t' or '\r')
            {
                End();
            }
            else if (c is '{' or '}' or ':' or '[' or ']' or '=' or ',')
            {
                End();
                tokens.Add(new Token(c.ToString(), line));
            }
            else
            {
                if (current.Length == 0)
                    tokenLine = line;
                current.Append(c);
            }
        }
        End();
        if (block)
            throw new InvalidDataException("unterminated /* comment");
        return tokens;
    }
}
