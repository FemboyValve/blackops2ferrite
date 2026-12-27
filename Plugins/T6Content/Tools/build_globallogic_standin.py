#!/usr/bin/env python3
"""
Builds the NOT RETAIL stand-in for maps/mp/gametypes/_globallogic.gsc into a local, gitignored folder.

Why: the retail PC install ships every MP gametype script except _globallogic.gsc (no on-disk fastfile has it; see
Docs/T6GameplayScope.md §1.4). No public source of the retail compiled object was found (2026-09-26 search: the public
dumps are decompiled sources, and the fastfile-extracted dump AlexAnimateMp4/t6-gsc-dump has no _globallogic.gsc either).
The stand-in is the plutoniummod/t6-scripts decompilation (MP/Core, pinned commit below; its header says it was
generated with gsc-tool) compiled with gsc-tool for T6 PC with developer blocks (-d): retail objects carry their /# #/
code (a -d compile of the same sources lands within 80-130 bytes of the retail objects' sizes, a non-dev compile
thousands below).

Evidence that the pinned sources are this install's script version: gsc-tool 1.4.10 decompiles of all 296 retail MP
objects on disk compared with the pinned MP/Core sources (comments, blank lines, whitespace and /# #/ markers ignored):
274 identical, 22 differ only by decompiler artefacts (string escapes, createfx / art developer helpers). _globallogic.gsc
cannot be compared (no retail copy), so it stays a stand-in: the loader must report it as NOT RETAIL whenever it serves it.

Nothing downloaded or produced here is committed (licence: the sources are decompiled Activision/Treyarch game code with
no licence file in the repository; gsc-tool is GPL-3.0). Output: <project>/main/standin/maps/mp/gametypes/_globallogic.gsc
(the project .gitignore excludes /main/standin/); the only edit after compiling is the object's name (name_object). To use retail bytes instead, put the retail object at the same path
(or, better, load the zone that carries it) and the hashes below stop matching: the loader reports which one it serves.

Zombies mode separately prepares maps/mp/gametypes_zm/_globallogic.gsc from pinned ZM/Core source.
It omits developer blocks (-d is MP-only), verifies source/compiler/raw-output/named-output hashes,
and writes globallogic-zombies-content-receipt.json. The Zombies loader requires that receipt and
serves this reconstruction only when the mounted database has no real definition. This object also
remains NOT RETAIL: source reconstruction and successful linking do not establish retail byte parity.

Usage: python Tools/build_globallogic_standin.py [--mode mp|zombies] [--work SCRATCH_PARENT] [--out DIR] [--check]
Project entry point: Tools/PrepareScriptContent.ps1. Preparation is idempotent for the pinned object;
--check performs no downloads. An object with a different hash is never overwritten.
"""
import argparse
import hashlib
import io
import json
import os
import shutil
import subprocess
import sys
import tarfile
import tempfile
import urllib.request
import zipfile

HERE = os.path.dirname(os.path.abspath(__file__))
PROJECT = os.path.normpath(os.path.join(HERE, '..', '..', '..'))

SCRIPTS_COMMIT = '2d8440321602f22f63f5335817110d60ddf223d5'   # plutoniummod/t6-scripts, 2025-08-13 "add missing dvar hashes (#1)"
SCRIPTS_URL = 'https://codeload.github.com/plutoniummod/t6-scripts/tar.gz/' + SCRIPTS_COMMIT
SOURCE_PATH = 'MP/Core/maps/mp/gametypes/_globallogic.gsc'
SOURCE_SHA256 = '2a702c8774ea5af585b88d3a265644152e120227c47e2fe9487e99ca15a96bf0'

GSCTOOL_URL = 'https://github.com/xensik/gsc-tool/releases/download/1.4.10/windows-x64-release.zip'
GSCTOOL_SHA256 = '3eff023c3f21cd8f7759fbe6466de37f43b15c4cd6ddfa64b7a44e421b6611ec'   # gsc-tool.exe 1.4.10.333

COMPILED_SHA256 = '01e20614ebfa6408e7cf3ea578cd8d74b0a00ccb4220c2ed60949ab138f95b6d'   # gsc-tool output, 52126 bytes
OUTPUT_SHA256 = '5e8e3a5c805de123b4720c04b8aeb47bbc37b8f6412b6255930355c809c61c47'   # the named object, 52161 bytes
TARGET = 'maps/mp/gametypes/_globallogic.gsc'
OUTPUT_BYTES = 52161

# Complete source-derived Zombies object, never a replacement for a real mounted definition.
ZOMBIES_SOURCE_COMMIT = 'd8e72bcb38d041dcd63a9447ec52dbb8bbeaeb0d'
ZOMBIES_SOURCE_PATH = 'ZM/Core/maps/mp/gametypes_zm/_globallogic.gsc'
ZOMBIES_SOURCE_SHA256 = '0da7dfc88ed618ac101649387582f7bff3c4213568ae1d155ebf92ef0225248b'
ZOMBIES_COMPILED_SHA256 = '7edc633b3f925682e20cd6526d1e23b50132bb615e84a7dd72e6da88ca7c3d8d'
ZOMBIES_OUTPUT_SHA256 = 'a9e2e769312690ac87da3bc1ad2ca64a7239e8223d4259dc1589024d601f62a9'


def sha256(data):
    return hashlib.sha256(data).hexdigest()


def name_object(obj):
    """gsc-tool leaves GSC_OBJ.name (u16 at +0x30) pointing at an empty string; every retail object names itself with
    its asset name ("maps/mp/gametypes/tdm.gsc"). Append that string after the object's last byte and point name at
    it, so nothing else in the object moves (the stand-in's only edit after compiling)."""
    import struct
    if len(obj) + len(TARGET) + 1 > 0xffff:
        raise SystemExit('object too large to name with a u16 offset')
    named = bytearray(obj) + TARGET.encode('ascii') + b'\0'
    struct.pack_into('<H', named, 0x30, len(obj))
    return bytes(named)


def fetch(url):
    with urllib.request.urlopen(url) as r:
        return r.read()


def main():
    global SCRIPTS_COMMIT, SCRIPTS_URL, SOURCE_PATH, SOURCE_SHA256, COMPILED_SHA256, OUTPUT_SHA256, TARGET, OUTPUT_BYTES
    ap = argparse.ArgumentParser()
    ap.add_argument('--mode', choices=['mp', 'zombies'], default='mp')
    ap.add_argument('--work', default=None, help='scratch folder (default: a temporary one)')
    ap.add_argument('--out', default=os.path.join(PROJECT, 'main', 'standin'))
    ap.add_argument('--check', action='store_true', help='verify prepared content without downloading or compiling')
    ap.add_argument('--compiler', help='native gsc-tool 1.4.10 built from the pinned source; output hashes remain mandatory')
    ap.add_argument('--compiler-source', help='unchanged gsc-tool source checkout used to build --compiler')
    a = ap.parse_args()
    compiler_url = GSCTOOL_URL
    compiler_hash = GSCTOOL_SHA256
    compiler_source_commit = None
    if a.compiler:
        if not a.compiler_source:
            raise SystemExit('--compiler requires --compiler-source for provenance verification')
        compiler_source_commit = subprocess.check_output(
            ['git', '-C', a.compiler_source, 'rev-parse', 'HEAD'], text=True).strip()
        if compiler_source_commit != 'b8596387037ce2a5400605b8a0b53ef79387256b':
            raise SystemExit('Native compiler source does not match the pinned gsc-tool 1.4.10 commit')
        subprocess.run(['git', '-C', a.compiler_source, 'diff', '--exit-code', 'HEAD'], check=True)
        a.compiler = os.path.abspath(a.compiler)
        version = subprocess.check_output([a.compiler, '--version'], text=True)
        if '1.4.10.' not in version:
            raise SystemExit('Native compiler must be gsc-tool 1.4.10; got: ' + version)
        with open(a.compiler, 'rb') as stream:
            compiler_hash = sha256(stream.read())
        compiler_url = 'https://github.com/xensik/gsc-tool/tree/' + compiler_source_commit
    compiler_arguments = ['-m', 'comp', '-g', 't6', '-s', 'pc']
    if a.mode == 'mp':
        compiler_arguments.append('-d')
    compiler_arguments.append('src')
    if a.mode == 'zombies':
        SCRIPTS_COMMIT = ZOMBIES_SOURCE_COMMIT
        SCRIPTS_URL = 'https://codeload.github.com/plutoniummod/t6-scripts/tar.gz/' + SCRIPTS_COMMIT
        SOURCE_PATH = ZOMBIES_SOURCE_PATH
        SOURCE_SHA256 = ZOMBIES_SOURCE_SHA256
        COMPILED_SHA256 = ZOMBIES_COMPILED_SHA256
        OUTPUT_SHA256 = ZOMBIES_OUTPUT_SHA256
        TARGET = 'maps/mp/gametypes_zm/_globallogic.gsc'
        OUTPUT_BYTES = 41984
    out = os.path.join(os.path.abspath(a.out), TARGET)
    def record():
        receipt = dict(schema_version=1, asset=TARGET, classification='NOT RETAIL',
                       source_commit=SCRIPTS_COMMIT, source_sha256=SOURCE_SHA256,
                       compiler_url=compiler_url, compiler_sha256=compiler_hash,
                       compiler_arguments=compiler_arguments,
                       source_path=SOURCE_PATH, compiled_sha256=COMPILED_SHA256,
                       object_sha256=OUTPUT_SHA256, object_bytes=OUTPUT_BYTES)
        if compiler_source_commit:
            receipt['compiler_source_commit'] = compiler_source_commit
        receipt_name = 'globallogic-zombies-content-receipt.json' if a.mode == 'zombies' else 'globallogic-content-receipt.json'
        receipt_path = os.path.join(os.path.abspath(a.out), receipt_name)
        with open(receipt_path + '.tmp', 'w', encoding='utf-8') as f:
            json.dump(receipt, f, indent=2)
            f.write('\n')
        os.replace(receipt_path + '.tmp', receipt_path)
        print('NOT RETAIL prepared content verified -> %s (sha256 %s)' % (out, OUTPUT_SHA256))
    if os.path.exists(out):
        with open(out, 'rb') as f:
            digest = sha256(f.read())
        if digest != OUTPUT_SHA256:
            raise SystemExit('Existing object %s has sha256 %s. Preserving it; use a separate --out directory for the pinned NOT RETAIL replacement.' % (out, digest))
        # A check of an existing object must not replace native build provenance
        # with the default Windows compiler identity.
        receipt_name = 'globallogic-zombies-content-receipt.json' if a.mode == 'zombies' else 'globallogic-content-receipt.json'
        receipt_path = os.path.join(os.path.abspath(a.out), receipt_name)
        if not a.compiler and os.path.exists(receipt_path):
            with open(receipt_path, encoding='utf-8') as stream:
                receipt = json.load(stream)
            if (receipt.get('object_sha256') != OUTPUT_SHA256 or
                    receipt.get('source_commit') != SCRIPTS_COMMIT or
                    receipt.get('source_sha256') != SOURCE_SHA256):
                raise SystemExit('Existing preparation receipt does not match the pinned source/output: ' + receipt_path)
            print('NOT RETAIL prepared content verified -> %s (sha256 %s)' % (out, OUTPUT_SHA256))
        else:
            record()
        return
    if a.check:
        raise SystemExit('Missing required script content: %s. Run this tool without --check to prepare the pinned NOT RETAIL replacement.' % out)
    # --work is a scratch parent; never erase a caller-owned src/compiled directory.
    if a.work:
        os.makedirs(a.work, exist_ok=True)
    work = tempfile.mkdtemp(prefix='t6_globallogic_', dir=a.work)
    os.makedirs(work, exist_ok=True)

    with tarfile.open(fileobj=io.BytesIO(fetch(SCRIPTS_URL)), mode='r:gz') as tar:
        member = next(m for m in tar.getmembers() if m.name.split('/', 1)[-1] == SOURCE_PATH)
        source = tar.extractfile(member).read()
    if sha256(source) != SOURCE_SHA256:
        raise SystemExit('source %s: sha256 %s, expected %s' % (SOURCE_PATH, sha256(source), SOURCE_SHA256))

    if a.compiler:
        tool_path = a.compiler
    else:
        with zipfile.ZipFile(io.BytesIO(fetch(GSCTOOL_URL))) as z:
            tool = z.read('gsc-tool.exe')
        if sha256(tool) != GSCTOOL_SHA256:
            raise SystemExit('gsc-tool.exe: sha256 %s, expected %s' % (sha256(tool), GSCTOOL_SHA256))
        tool_path = os.path.join(work, 'gsc-tool.exe')
        open(tool_path, 'wb').write(tool)

    src = os.path.join(work, 'src')
    shutil.rmtree(src, ignore_errors=True)
    os.makedirs(os.path.join(src, os.path.dirname(TARGET)))
    open(os.path.join(src, TARGET), 'wb').write(source)
    shutil.rmtree(os.path.join(work, 'compiled'), ignore_errors=True)
    subprocess.run([tool_path] + compiler_arguments, cwd=work, check=True,
                   stdout=subprocess.DEVNULL)
    compiled = open(os.path.join(work, 'compiled', 't6', TARGET), 'rb').read()
    if sha256(compiled) != COMPILED_SHA256:
        raise SystemExit('compiled object: sha256 %s, expected %s (gsc-tool output changed?)' % (sha256(compiled), COMPILED_SHA256))
    obj = name_object(compiled)
    if sha256(obj) != OUTPUT_SHA256:
        raise SystemExit('named object: sha256 %s, expected %s' % (sha256(obj), OUTPUT_SHA256))

    os.makedirs(os.path.dirname(out), exist_ok=True)
    # Publish a complete object without replacing a file another preparation
    # or user supplied while the compiler was running.
    fd, temporary_object = tempfile.mkstemp(prefix='_globallogic-', dir=os.path.dirname(out))
    try:
        with os.fdopen(fd, 'wb') as f:
            f.write(obj)
        try:
            os.link(temporary_object, out)
        except FileExistsError:
            with open(out, 'rb') as f:
                if sha256(f.read()) != OUTPUT_SHA256:
                    raise SystemExit('Existing object appeared during preparation; preserving %s.' % out)
    finally:
        os.unlink(temporary_object)
    record()
    print('NOT RETAIL stand-in %s (%d bytes, sha256 %s) -> %s' % (TARGET, len(obj), OUTPUT_SHA256, out))


if __name__ == '__main__':
    main()
