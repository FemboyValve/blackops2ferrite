import sys, struct; sys.argv=['x']
import composites as C, random
from h_oracle import Oracle
from t6mp_oracle import Twin
from unicorn import UcError
from unicorn.x86_const import *
import capstone
def fault(img, what):
    eip=img.uc.reg_read(UC_X86_REG_EIP)
    md=capstone.Cs(capstone.CS_ARCH_X86,capstone.CS_MODE_32)
    for i in md.disasm(bytes(img.uc.mem_read(eip,16)),eip): print(what,'FAULT at',hex(eip),i.mnemonic,i.op_str); break
    esp=img.uc.reg_read(UC_X86_REG_ESP); print(' ret chain',[hex(x) for x in struct.unpack('<6I',bytes(img.uc.mem_read(esp,24)))])
o=Oracle(); t=Twin(); rng=random.Random(5)
c=C.walk_case(rng)
try: C.walk_server(o.img,c)
except UcError as e: fault(o.img,'server')
try: C.walk_t6mp(t.t,c)
except UcError as e: fault(t.t,'t6mp')
