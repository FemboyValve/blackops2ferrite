"""Complete original master execution with one declared OS import boundary.

Only QueryPerformanceCounter is adapted: call the real Windows API and copy its
actual 64-bit result into the original caller's emulator memory. No DSP/math
instructions/callees are patched or substituted. Do not label this transitively
unhooked: its external OS boundary is explicit and all returned timestamps saved.
"""
import argparse
import base64
import ctypes
import hashlib
import json
import struct
import zlib
from pathlib import Path
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EIP, UC_X86_REG_EAX
from t6mp_image import T6mpImage


def packed(data):
    return base64.b64encode(zlib.compress(data, 9)).decode('ascii')


def run_case(flags, enabled):
    image = T6mpImage()
    buses, output, planar = image.alloc(9 * 6144), image.alloc(6144), image.alloc(6144)
    temp, param, state, meters = image.alloc(6144), image.alloc(512), image.alloc(0x7080), image.alloc(192)
    image.wf(buses, *[((i * 7 + i // 256 * 11) % 71 - 35) / 512 for i in range(13824)])
    image.write(output, b'\x35' * 6144)
    image.write(planar, b'\x53' * 6144)
    image.write(temp, b'\x3c' * 6144)
    image.w32(state, 0x12345678)
    image.wf(param + 0x140, .7)
    image.w32(param + 0x74 + 72, flags & 1)
    image.w32(param + 0x74 + 76, (flags >> 1) & 1)
    image.w32(param + 0x74 + 80, (flags >> 2) & 1)
    if enabled:
        for a in (param + 0xc8, param + 0xe4):
            image.w32(a, 1)
            image.wf(a + 4, .8, 1.1, .4, 4, .01, .2)
        for a in (param + 0x100, param + 0x110, param + 0x120, param + 0x130):
            image.w32(a, 1)
            image.wf(a + 4, -3, 900, .707)
        image.wf(param + 0x144, 900, .4, .707, .01, .01, .2)
        for a in (param + 0x15c, param + 0x19c):
            image.wf(a, .5, 900, .707, -3, 250, .8, .4, .9, 1.1, .8, .95, .02, .3)
        for a in (state + 0x6980, state + 0x6ae8):
            for c in range(6):
                image.wf(a + c * 60, 100, .8, 0, 0, .02, .1, 500)
    else:
        # Disabled EQ bands must clear all six histories, including LFE.
        image.write(state + 0x6680, b'\x35' * 768)
    addresses = {'buses': (buses, 9 * 6144), 'output': (output, 6144), 'planar': (planar, 6144),
                 'temp': (temp, 6144), 'param': (param, 512), 'state': (state, 0x7080), 'meters': (meters, 192)}
    before = {n: packed(image.read(a, size)) for n, (a, size) in addresses.items()}
    timestamps = []
    kernel = ctypes.WinDLL('kernel32', use_last_error=True)
    query = kernel.QueryPerformanceCounter
    query.argtypes, query.restype = [ctypes.POINTER(ctypes.c_longlong)], ctypes.c_int

    def os_counter(uc, address, size, _):
        sp = uc.reg_read(UC_X86_REG_ESP)
        return_address, destination = struct.unpack('<II', image.read(sp, 8))
        value = ctypes.c_longlong()
        ok = query(ctypes.byref(value))
        if not ok:
            raise ctypes.WinError(ctypes.get_last_error())
        image.write(destination, struct.pack('<q', value.value))
        timestamps.append(value.value)
        uc.reg_write(UC_X86_REG_EAX, ok)
        uc.reg_write(UC_X86_REG_ESP, sp + 8)
        uc.reg_write(UC_X86_REG_EIP, return_address)

    imported_address = image.r32(0xb701e0)
    image.uc.hook_add(UC_HOOK_CODE, os_counter, begin=imported_address, end=imported_address)
    image.call(0x64e680, [buses, output, planar, temp, param, state, meters], limit=150_000_000)
    if len(timestamps) != 1:
        raise RuntimeError('Original master OS import count changed')
    after = {n: packed(image.read(a, size)) for n, (a, size) in addresses.items()}
    return {'flags': flags, 'enabled': enabled, 'osCounterValues': timestamps, 'before': before, 'after': after}


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--output', required=True)
    args = parser.parse_args()
    cases = [run_case(flags, enabled) for enabled in (False, True) for flags in range(8)]
    image = T6mpImage()
    Path(args.output).write_text(json.dumps({'source': 'complete unmodified master/DSP/math code; one real Windows QueryPerformanceCounter import adapter',
        'imageSha256': hashlib.sha256(image.img).hexdigest(), 'encoding': 'base64(zlib(full original bytes))',
        'externalBoundary': 'QueryPerformanceCounter via original IAT 00b701e0; actual host timestamp copied to original caller local; no DSP substitution',
        'cases': cases}, indent=2) + '\n', encoding='utf-8')
    print(f'{len(cases)} complete original master transactions; real Windows timestamp OS boundary only')


if __name__ == '__main__':
    main()
