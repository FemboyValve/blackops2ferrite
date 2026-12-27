"""Paired client callback oracle. Only called UI/demo/drop owners are isolated."""
import hashlib, pathlib, struct, sys
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[1] / 'Tests/ViewOracle'))
from t6mp_image import T6mpImage, T6MP
t = T6mpImage()
sha = hashlib.sha256(pathlib.Path(T6MP).read_bytes()).hexdigest().upper()
def returns(address, value):
    t.write(address, b'\xb8' + struct.pack('<I', value) + b'\xc3')
    # These isolated owner predicates change per scenario; invalidate Unicorn's
    # translated instructions as well as replacing the original machine bytes.
    t.uc.ctl_remove_cache(address, address + 6)
versions = []
for highest in (0, 1, 2, 0x80000000, 0xffffffff):
    t.w32(0x01226d08, highest)
    for version in (0, 1, 2, 0x80000000, 0xffffffff):
        versions.append((highest, version, t.call(0x006e02c0, (version,)) != 0))
hashes = []
returns(0x006b40f0, 0)
returns(0x005c5ec0, 0xdeadbeef)
for server, client in ((0, 0), (0x12345678, 0x12345678), (0x12345678, 0x87654321)):
    t.w32(0x01226d04, server)
    for demo in (False, True):
        returns(0x00510790, int(demo))
        for active in (False, True):
            returns(0x005630f0, int(active))
            hashes.append((server, client, demo, active, t.call(0x0056d000, (client,)) == 0xdeadbeef))
b = lambda value: 'true' if value else 'false'
lines = ['// Generated from paired-client bytes by Tools/clientfield_protocol_oracle.py.',
         'namespace T6.Game;', 'internal static class T6ClientFieldProtocolOracle', '{',
         f'    internal const string Sha256 = "{sha}";',
         '    internal static readonly (uint Highest, uint Version, bool Allowed)[] Versions = [']
lines += [f'        (0x{h:08x}u, 0x{v:08x}u, {b(a)}),' for h, v, a in versions]
lines += ['    ];', '    internal static readonly (uint Server, uint Client, bool Demo, bool Active, bool Mismatch)[] Hashes = [']
lines += [f'        (0x{s:08x}u, 0x{c:08x}u, {b(d)}, {b(a)}, {b(m)}),' for s, c, d, a, m in hashes]
lines += ['    ];', '}']
output = pathlib.Path(__file__).resolve().parents[1] / 'Source/BlackOps2CSharp/Client/T6ClientFieldProtocolOracle.g.cs'
output.write_text('\n'.join(lines) + '\n', encoding='utf-8')
print(f'{len(versions)} version, {len(hashes)} hash cases; paired SHA256 {sha}')
