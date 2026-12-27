"""Paired t6mp definition command transactions, retaining complete definitions.

Command argument storage is supplied through the real engine TLS accessor.
Command parsing, numeric conversion and definition stores execute original
client instructions. The CRT thread-local storage owner is supplied separately;
its locale and ctype tables are the image's original immutable C locale.
No body exists in the empty original intrusive pool.
"""
import base64, json, os, sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage, TEB
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_EAX, UC_X86_REG_EIP, UC_X86_REG_ESP

t = T6mpImage()
tls, thread, values, args = t.alloc(4), t.alloc(256), t.alloc(32), t.alloc(512)
t.w32(TEB + 0x2c, tls)
t.w32(0x343aa74, 0)
t.w32(tls, thread)
t.w32(thread + 0x58, values)
t.w32(values + 16, args)
t.w32(0xd67ec4, 0xd67ec4)
t.w32(0xd67ec8, 0xd67ec4)
handlers = dict(ragdoll_clear=0x622110, ragdoll_bone=0x8ec7d0,
    ragdoll_baselerp_bone=0x8ec5a0, ragdoll_pin_bone=0x8ec6d0,
    ragdoll_joint=0x8eca60, ragdoll_limit=0x8ecb20, ragdoll_selfpair=0x8ecca0)
argv = t.alloc(256)
rows = []
string_tokens = {}
crt_thread = t.alloc(0x214)
t.w32(crt_thread + 0x6c, t.r32(0x1053404))
t.w32(crt_thread + 0x68, t.r32(0x1053408))
def crt_storage(uc, address, size, data):
    if address not in (0xa81835, 0x5c0680):
        return
    sp = uc.reg_read(UC_X86_REG_ESP)
    result = crt_thread
    if address == 0x5c0680:
        p = t.r32(sp + 4)
        data = bytearray()
        while t.read(p, 1) != b'\0':
            data += t.read(p, 1)
            p += 1
        result = string_tokens.setdefault(data.decode('ascii'), len(string_tokens) + 100)
    uc.reg_write(UC_X86_REG_EAX, result)
    uc.reg_write(UC_X86_REG_EIP, t.r32(sp))
    uc.reg_write(UC_X86_REG_ESP, sp + 4)
t.uc.hook_add(UC_HOOK_CODE, crt_storage)

def command(words):
    t.w32(args, 0)
    t.w32(args + 0x84, len(words))
    t.w32(args + 0xa4, argv)
    for i, word in enumerate(words):
        data = word.encode('ascii') + b'\0'
        p = t.alloc(len(data))
        t.write(p, data)
        t.w32(argv + i * 4, p)
    before = t.read(0x2c12a58, 0xf08 * 2)
    t.call(handlers[words[0]])
    rows.append(dict(argv=words, before=base64.b64encode(before).decode(),
        after=base64.b64encode(t.read(0x2c12a58, 0xf08 * 2)).decode()))

t.write(0x2c12a58, bytes(0xf08 * 2))
command(['ragdoll_bone', '1', 'j_mainroot', 'j_spinelower', '5', '1',
    '10', '.4', '-1', '0', 'cap', '0'])
for i in range(1, 14):
    command(['ragdoll_bone', '1', 'j_spinelower', 'j_spineupper', str(1+i/4), '.5',
        str(1+i), '.3', str(i-1), str(i%2), 'cap', '.25'])
assert t.r32(0x2c12a58 + 0xf08 + 4) == 14
command(['ragdoll_joint', '1', '1', 'hinge'])
command(['ragdoll_limit', '1', '0', 'z', '-45', '45', '2'])
command(['ragdoll_selfpair', '1', '0', '1'])
command(['ragdoll_pin_bone', '1', 'j_mainroot', '2'])
command(['ragdoll_baselerp_bone', '1', 'j_spineupper', '1500', '1'])
assert t.r32(0x2c12a58 + 0xf08 + 0x590 + 8) == 1
print('Unchanged original definition command transactions:', len(rows))
if len(sys.argv) > 1:
    with open(sys.argv[1], 'w') as output:
        json.dump(dict(handlers={k: '%08x' % v for k,v in handlers.items()}, cases=rows), output)
