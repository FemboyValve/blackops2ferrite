"""Run unchanged t6mp008323b0, including native atan and vectoangles.

Only BG_GetWeaponDef is intercepted to return a controlled speed1800 record.
The four complete velocity/angle outputs are paired in missile-attractors.
This does not start the game or patch retail instructions.
"""
import pefile, struct, sys, hashlib
from unicorn import Uc, UC_ARCH_X86, UC_MODE_32, UC_HOOK_CODE
from unicorn.x86_const import *
path=sys.argv[1] if len(sys.argv)>1 else 'E:/GudStuff/t6mp.exe'
with open(path,'rb') as binary:
 assert hashlib.sha256(binary.read()).hexdigest()=='7abd1a532487b68d86462caec7ee8bf8b5d3642882347ebfd2b300da771a8752', 'Unrecognized client image'
p=pefile.PE(path)
base=p.OPTIONAL_HEADER.ImageBase
def f(x):return struct.pack('<f',x)
expected=[(1155592892,1109033529,0,0,1067279537,0),
 (1155581382,0,1117902355,1135785523,0,0),
 (1155596287,1060610345,1043833129,1135869765,1018891043,0),
 (1155596268,0,1077809466,1135866854,0,0)]
for index,(origin,strength,attract) in enumerate([((100,100,0),1000,1),((100,0,0),1000,0),((100,40,10),37,1),((100,40,10),37,0)]):
 u=Uc(UC_ARCH_X86,UC_MODE_32);u.mem_map(base,(p.OPTIONAL_HEADER.SizeOfImage+4095)&~4095);u.mem_write(base,p.get_memory_mapped_image())
 u.mem_map(0x10000000,0x20000);u.mem_map(0x18000000,0x100000)
 ent=0x10000000;definition=0x10001000;stop=0x180ff000;stack=0x18080000
 u.mem_write(definition+0x6c4,struct.pack('<i',1800))
 u.mem_write(ent+0x24,f(1000)+f(0)+f(0));u.mem_write(0x2421f98,bytes([1,attract,0,0])+struct.pack('<i',1023)+b''.join(f(x) for x in origin)+f(strength)+f(1000))
 u.mem_write(stack,struct.pack('<I',stop));u.reg_write(UC_X86_REG_ESP,stack);u.reg_write(UC_X86_REG_EAX,ent)
 def hook(uc,a,n,data):
  if a==0x5846f0:
   if a==0x5846f0:uc.reg_write(UC_X86_REG_EAX,definition)
   sp=uc.reg_read(UC_X86_REG_ESP);ret=struct.unpack('<I',uc.mem_read(sp,4))[0];uc.reg_write(UC_X86_REG_ESP,sp+4);uc.reg_write(UC_X86_REG_EIP,ret)
 u.hook_add(UC_HOOK_CODE,hook);u.emu_start(0x8323b0,stop,count=200000)
 raw=u.mem_read(ent+0x24,12)
 assert struct.unpack('<III',raw)+struct.unpack('<III',u.mem_read(ent+0x3c,12))==expected[index]
 print(origin,strength,attract,struct.unpack('<III',raw),struct.unpack('<fff',raw),'angles',struct.unpack('<III',u.mem_read(ent+0x3c,12)))
