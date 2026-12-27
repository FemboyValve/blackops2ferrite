// Generated from paired-client bytes by Tools/clientfield_protocol_oracle.py.
namespace T6.Game;
internal static class T6ClientFieldProtocolOracle
{
    internal const string Sha256 = "7ABD1A532487B68D86462CAEC7EE8BF8B5D3642882347EBFD2B300DA771A8752";
    internal static readonly (uint Highest, uint Version, bool Allowed)[] Versions = [
        (0x00000000u, 0x00000000u, true),
        (0x00000000u, 0x00000001u, false),
        (0x00000000u, 0x00000002u, false),
        (0x00000000u, 0x80000000u, false),
        (0x00000000u, 0xffffffffu, false),
        (0x00000001u, 0x00000000u, true),
        (0x00000001u, 0x00000001u, true),
        (0x00000001u, 0x00000002u, false),
        (0x00000001u, 0x80000000u, false),
        (0x00000001u, 0xffffffffu, false),
        (0x00000002u, 0x00000000u, true),
        (0x00000002u, 0x00000001u, true),
        (0x00000002u, 0x00000002u, true),
        (0x00000002u, 0x80000000u, false),
        (0x00000002u, 0xffffffffu, false),
        (0x80000000u, 0x00000000u, true),
        (0x80000000u, 0x00000001u, true),
        (0x80000000u, 0x00000002u, true),
        (0x80000000u, 0x80000000u, true),
        (0x80000000u, 0xffffffffu, false),
        (0xffffffffu, 0x00000000u, true),
        (0xffffffffu, 0x00000001u, true),
        (0xffffffffu, 0x00000002u, true),
        (0xffffffffu, 0x80000000u, true),
        (0xffffffffu, 0xffffffffu, true),
    ];
    internal static readonly (uint Server, uint Client, bool Demo, bool Active, bool Mismatch)[] Hashes = [
        (0x00000000u, 0x00000000u, false, false, false),
        (0x00000000u, 0x00000000u, false, true, false),
        (0x00000000u, 0x00000000u, true, false, false),
        (0x00000000u, 0x00000000u, true, true, false),
        (0x12345678u, 0x12345678u, false, false, false),
        (0x12345678u, 0x12345678u, false, true, false),
        (0x12345678u, 0x12345678u, true, false, false),
        (0x12345678u, 0x12345678u, true, true, false),
        (0x12345678u, 0x87654321u, false, false, false),
        (0x12345678u, 0x87654321u, false, true, true),
        (0x12345678u, 0x87654321u, true, false, false),
        (0x12345678u, 0x87654321u, true, true, false),
    ];
}
