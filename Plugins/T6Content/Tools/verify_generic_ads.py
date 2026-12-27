"""Run the existing D3D11 bytecode/material oracle for the authenticated ADS PS.

Usage: python verify_generic_ads.py <authored-dump-dir> <verify_ui_shaders.exe>
The parent owns compiling the verifier. This never builds or launches the game.
Exercises bounds, viewport sizes, fade, and dispersion against original DXBC.
"""
from pathlib import Path
import hashlib
import re
import subprocess
import sys

dump, verifier = Path(sys.argv[1]), Path(sys.argv[2]).resolve()
ps = dump / '8A6189098ED658F0.0.ps.dxbc'
vs = dump / '8A6189098ED658F0.0.vs.dxbc'
assert hashlib.sha256(ps.read_bytes()).hexdigest() == '548113ef204aadc8f5345e8df2ff0f1691ee641400c6e6756ea01c6ea08c4cd5'
assert hashlib.sha256(vs.read_bytes()).hexdigest() == '03bdf7a3385c2879230e14bec5c56d24b07ad7994e75b11bc4fb97b542fc9db1'
source = Path(__file__).resolve().parents[1] / 'Source/T6Content/Ferrite/LuiSpecialShaders.cs'
field = source.read_text().split('LuiSpecialShader GenericAdsScope = new(', 1)[1]
hlsl = re.search(r'"""\s*(.*?)\s*"""', field, re.S).group(1)
program = dump / 'generic_scope.oracle.hlsl'
program.write_text(hlsl)
vertex = dump / 'generic_scope.oracle.vs.hlsl'
vertex.write_text(re.search(r'VertexHlsl = """\s*(.*?)\s*"""', field, re.S).group(1))
for viewport, bounds, fade, warp in [
    ((1920, 1080), (.1, .2, .9, .8), 1, (10, .9, 1, 1.1)),
    ((1280, 720), (0, 0, 1, 1), 0, (10, .9, 1, 1.1)),
    ((853, 479), (-.17, .31, 1.25, .92), .375, (10, .9, 1, 1.1)),
    ((256, 256), (.31, .49, .69, .51), .9, (-3, .2, .7, 1.4)),
]:
    constants = ','.join([
        'cameraUp:b0:111:' + ':'.join(map(str, bounds)),
        f'cameraLook:b0:112:{viewport[0]}:{viewport[1]}:0:0',
        f'scriptVector1:b1:24:.1:.2:.3:{fade}',
        'warpDispersion:b2:1:' + ':'.join(map(str, warp)),
    ])
    print(f'viewport={viewport} bounds={bounds} fade={fade} warp={warp}', flush=True)
    subprocess.run([str(verifier), str(ps), str(program), constants,
                    'Normal_Map:0:1,ResolvedScene:1:2', '--inputs', 'v0=UV', '--sweep', 'none',
                    '--retail-vs', str(vs), '--vs-hlsl', str(vertex), '--customized', '0',
                    '--projection-layout', 'scene-world'], check=True)
print('PASS: authored ADS pixel bytecode and engine material layout agree for all cases')
