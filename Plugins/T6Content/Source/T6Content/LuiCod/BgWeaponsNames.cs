using System.Text;
using T6.Content.Hks;
using WV = T6.Content.Loader.L.WeaponVariantDef;

namespace T6.Content.LuiCod;

// ============================================================================
// Weapon full names ("an94_mp+acog+grip") as the bgame resolves them: the name is split at '+' into a base weapon
// name and attachment components, the base is resolved through the registering callback (the game's
// G_GetWeaponForName_Internal registers the weapon on first use), and the attachments become the three 6-bit
// attachment fields of the Weapon (sorted ascending). Transcribed from the decrypted t6mp image
// (BG_GetWeaponForFullName 00424bb0, BG_WeaponNameToIdentifiedComponentList 004be8c0 with its attachment-name lookup
// 00618240, BG_SortWeaponAttachments 0046cff0); names and layouts from the recovered bg_weapons_util.obj /
// bg_weapons.obj (server 00871c80, 00875050, 00871bc0) and ghidra_types.h WeaponComponent / WeaponComponentList.
// ============================================================================

internal sealed partial class BgWeapons
{
    /// <summary>eWeaponComponentType.</summary>
    public const int WEAPON_COMPONENT_UNKNOWN = 0, WEAPON_COMPONENT_ATTACHMENT = 1, WEAPON_COMPONENT_BASE = 2;

    /// <summary>WeaponComponent (0x4c bytes): a 64-byte name, the type, the attachment and its attachment point.</summary>
    public sealed class WeaponComponent
    {
        public readonly byte[] name = new byte[64];
        public int type;
        public int attachment;
        public int attachmentPoint;

        public string NameText
        {
            get
            {
                int n = Array.IndexOf(name, (byte)0);
                return Encoding.Latin1.GetString(name, 0, n < 0 ? name.Length : n);
            }
        }
    }

    /// <summary>WeaponComponentList (0x268 bytes): numComponents, numAttachments and 8 components.</summary>
    public sealed class WeaponComponentList
    {
        public int numComponents;
        public int numAttachments;
        public readonly WeaponComponent[] components = [.. Enumerable.Range(0, 8).Select(_ => new WeaponComponent())];
    }

    static BgWeaponAttachments Attachments => LuiCodEngine.Current.WeaponAttachments;

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00618240: the attachment named by the component: the name hashed (Com_HashString 005baac0, lower-cased); the
    // first s_attachmentNameHashes (0326bd78, 30 entries) entry equal to it, else 0x1e. A NULL or empty name is 0x1e.
    // The callers accept an index that is neither 0 (ATTACHMENT_NONE) nor 0x1e (ATTACHMENT_INVALID).
    // ---------------------------------------------------------------------------------------------------------------
    static int AttachmentIndexOfComponent(WeaponComponent component)
    {
        if (component.name[0] == 0)
            return BgWeaponAttachments.ATTACHMENT_COUNT;
        int length = Array.IndexOf(component.name, (byte)0);
        int hash = BgParse.HashLower(component.name.AsSpan(0, length < 0 ? component.name.Length : length), false);
        for (int a = 0; a < BgWeaponAttachments.ATTACHMENT_COUNT; ++a)
            if (Attachments.s_attachmentNameHashes[a] == hash)
                return a;
        return BgWeaponAttachments.ATTACHMENT_COUNT;
    }

    static WeaponComponent ComponentAt(WeaponComponentList list, int index) =>
        index < list.components.Length ? list.components[index]
            : throw new HksTrapException(0x004be8fa, $"BG_WeaponNameToIdentifiedComponentList: more than {list.components.Length} components (retail overruns the list)");

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004be8c0: BG_WeaponNameToIdentifiedComponentList(name, list): numComponents = numAttachments = 0; the name's
    // characters fill the current component's name; at a '+' the component ends: the first one is the BASE (type 2);
    // any later one is an ATTACHMENT (type 1, attachment, point 0, numAttachments + 1) when its name resolves to an
    // attachment other than NONE / INVALID, else UNKNOWN (all three fields 0); numComponents + 1. At the end of the
    // string the last component is closed the same way, except that one of an index above 0 is identified by
    // BG_WeaponIdentifyComponent (an attachment: type 1, attachment, point 0, numAttachments + 1; else UNKNOWN) and
    // that the first component stays untyped (type 0); numComponents + 1.
    // ---------------------------------------------------------------------------------------------------------------
    static void BG_WeaponNameToIdentifiedComponentList(ReadOnlySpan<byte> name, WeaponComponentList list)
    {
        list.numComponents = 0;
        list.numAttachments = 0;
        foreach (var c in list.components)
        {
            Array.Clear(c.name);
            c.type = 0;
            c.attachment = 0;
            c.attachmentPoint = 0;
        }
        int used = 0;
        var component = list.components[0];
        foreach (byte c in name)
        {
            if (c == 0)
                break;
            if (c == (byte)'+')
            {
                component.name[used] = 0;
                if (list.numComponents == 0)
                {
                    component.type = WEAPON_COMPONENT_BASE;
                    ++list.numComponents;
                    component = ComponentAt(list, list.numComponents);
                    used = 0;
                    continue;
                }
                int attachment = AttachmentIndexOfComponent(component);
                if (attachment != 0 && attachment != BgWeaponAttachments.ATTACHMENT_COUNT)
                {
                    component.type = WEAPON_COMPONENT_ATTACHMENT;
                    component.attachment = attachment;
                    component.attachmentPoint = 0;
                    ++list.numAttachments;
                }
                else
                {
                    component.type = WEAPON_COMPONENT_UNKNOWN;
                    component.attachment = 0;
                    component.attachmentPoint = 0;
                }
                ++list.numComponents;
                component = ComponentAt(list, list.numComponents);
                used = 0;
                continue;
            }
            if (used >= component.name.Length - 1)
                throw new HksTrapException(0x004be94f, "BG_WeaponNameToIdentifiedComponentList: a component name of 64 characters or more (retail overruns it)");
            component.name[used++] = c;
        }
        component.name[used] = 0;
        if (list.numComponents > 0)
        {
            int attachment = AttachmentIndexOfComponent(component);
            if (attachment != 0 && attachment != BgWeaponAttachments.ATTACHMENT_COUNT)
            {
                component.type = WEAPON_COMPONENT_ATTACHMENT;
                component.attachment = attachment;
                component.attachmentPoint = 0;
                ++list.numAttachments;
            }
            else
            {
                component.type = WEAPON_COMPONENT_UNKNOWN;
                component.attachment = 0;
                component.attachmentPoint = 0;
            }
        }
        ++list.numComponents;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0046cff0: BG_SortWeaponAttachments(weapon): a three-step compare-exchange of the attachment fields
    // (bits 8, 14, 20; 6 bits each) into ascending order with an empty (0) field sorting last: (1) fields 1 and 2
    // swap when field 1 is 0 or (field 2 is non-zero and below field 1); (2) fields 2 and 3 likewise; (3) fields 1
    // and 2 once more.
    // ---------------------------------------------------------------------------------------------------------------
    public static uint BG_SortWeaponAttachments(uint weapon)
    {
        uint a = (weapon >> 8) & 0x3f;
        uint b = (weapon >> 14) & 0x3f;
        if (a == 0 || (b < a && b != 0))
            weapon = ((weapon >> 6) & 0x3f00) | ((weapon & 0x3f00) << 6) | (weapon & 0xfff000ff);
        a = (weapon >> 14) & 0x3f;
        b = (weapon >> 20) & 0x3f;
        if (a == 0 || (b < a && b != 0))
            weapon = (weapon & 0xfc003fff) | ((weapon >> 6) & 0xfc000) | ((weapon & 0xfc000) << 6);
        a = (weapon >> 8) & 0x3f;
        b = (weapon >> 14) & 0x3f;
        if (a == 0 || (b < a && b != 0))
            weapon = (weapon & 0xfff000ff) | ((weapon >> 6) & 0x3f00) | ((weapon & 0x3f00) << 6);
        return weapon;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00424bb0: BG_GetWeaponForFullName(name, resolve): NULL -> 0. The component list of the name; the base
    // component's name (the first, copied with I_strncat into a 128-byte buffer) goes to resolve (the game's
    // registering lookup); more than 3 attachments is a warning (Com_PrintWarning 0x1a "More than %d attachments on
    // weapon named %s"; the port reports it through <paramref name="warn"/>). A result with a weapon index and at
    // least one attachment keeps the leading attachments (the ATTACHMENT components, in order, whose attachment type
    // the base variant offers: variant->attachments[type] != NULL; at most the first three are packed) in the
    // weapon's three fields, sorted (BG_SortWeaponAttachments), over the low byte and the top 6 bits of the weapon
    // resolve returned (weapon &amp; 0xfc0000ff).
    // ---------------------------------------------------------------------------------------------------------------
    public uint BG_GetWeaponForFullName(ReadOnlySpan<byte> name, Func<byte[], uint> resolve, Action<string>? warn = null)
    {
        var list = new WeaponComponentList();
        BG_WeaponNameToIdentifiedComponentList(name, list);
        var baseName = new List<byte>(0x80);
        if (list.numComponents != 0)
        {
            var first = list.components[0];
            int n = Array.IndexOf(first.name, (byte)0);
            for (int i = 0; i < (n < 0 ? first.name.Length : n) && baseName.Count < 0x7f; ++i)
                baseName.Add(first.name[i]);
        }
        if ((uint)list.numAttachments > 3)
            warn?.Invoke($"More than 3 attachments on weapon named {Encoding.Latin1.GetString(name)}\n");
        baseName.Add(0);
        uint weapon = resolve([.. baseName]);
        if (weapon == 0 || (weapon & 0xff) == 0 || list.numAttachments == 0)
            return weapon;

        uint variant = bg_weaponVariantDefs[weapon & 0xff];
        uint attachmentsArray = Z.U32(variant + WV.attachments);
        var packed = new ushort[4];
        int count = 0;
        for (int i = 1; i < list.numComponents; ++i)
        {
            var component = list.components[i];
            if (component.type == WEAPON_COMPONENT_ATTACHMENT && Z.U32(attachmentsArray + (uint)component.attachment * 4) != 0)
            {
                if (count >= packed.Length)
                    throw new HksTrapException(0x00424c55, "BG_GetWeaponForFullName: more than 4 matching attachments (retail overruns its stack list)");
                packed[count++] = (ushort)component.attachment;
            }
        }
        uint fields = ((uint)(packed[2] & 0x3f) << 6 | (uint)(packed[1] & 0x3f)) << 6 | (uint)(packed[0] & 0x3f);
        return BG_SortWeaponAttachments(fields << 8 | (weapon & 0xfc0000ff));
    }

    /// <summary>The full-name entry point for an ordinary string.</summary>
    public uint BG_GetWeaponForFullName(string name, Func<byte[], uint> resolve, Action<string>? warn = null) =>
        BG_GetWeaponForFullName(Encoding.Latin1.GetBytes(name), resolve, warn);
}
