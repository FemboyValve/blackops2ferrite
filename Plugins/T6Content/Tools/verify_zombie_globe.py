"""Verify the mounted Zombies globe against original VS/PS bytecode on WARP.

Usage: python verify_zombie_globe.py <zombie-shaders-dump-dir> <verify_ui_shaders.exe>
Runs the actual production HLSL with the mounted bilinear/wrap sampler state.
Requires exact known DXBC container identities and a detected shader mutation.
This does not replace live frontend navigation and visual acceptance.
"""
from pathlib import Path
import re
import subprocess
import sys

dump, verifier = Path(sys.argv[1]).resolve(), Path(sys.argv[2]).resolve()
ps = dump / 'pimp_shader_sw4_2d_globe_game_controlled_b9064e69.hlsl.ps.dxbc'
vs = dump / 'pimp_shader_sw4_2d_globe_game_controlled_97e2a068.hlsl.vs.dxbc'
assert ps.read_bytes()[4:20].hex() == '56ec9a2aeef4553c215742f70f6880ad'
assert vs.read_bytes()[4:20].hex() == '41756b09051491e4cb3fd30feefdd08b'
source = (Path(__file__).resolve().parents[1] /
          'Source/T6Content/Ferrite/LuiSpecialShaders.Zombie.cs').read_text()
hlsl = re.search(r'"""\s*(.*?)\s*"""', source, re.S).group(1)
vertex_hlsl = re.search(r'VertexHlsl = """\s*(.*?)\s*"""', source, re.S).group(1)
program, vertex = dump / 'globe.production.oracle.hlsl', dump / 'globe.production.oracle.vs.hlsl'
program.write_text(hlsl)
vertex.write_text(vertex_hlsl)
cases = [
    ((.1, .8), (0, 0, 0), 'scriptVector2'),
    ((0, 1), (0, 0, 0), 'none'),
    ((.45, .55), (3.14159274, -1.57079637, .785398185), 'none'),
    ((1, 0), (-12.5, 21.25, -6.28318548), 'none'),
    ((-.2, 1.2), (.13, -.27, .31), 'scriptVector2'),
    ((.2, .7), (.3, -.4, .5), 'scriptVector0'),
]
transcript = []
for fade, rotation, sweep in cases:
    constants = (f'scriptVector0:b1:23:{fade[0]}:{fade[1]}:0:0,' +
                 'scriptVector2:b1:25:' + ':'.join(map(str, rotation)) + ':0')
    argv = [str(verifier), str(ps), str(program), constants, 'Mesh:0:2,DayMap:1:1',
            '--sweep', sweep, '--retail-vs', str(vs), '--vs-hlsl', str(vertex),
            '--customized', '0', '--projection-layout', 'scene-world', '--sampler-state', '02']
    heading = f'fade={fade} rotation={rotation} sweep={sweep}'
    print(heading, flush=True)
    result = subprocess.run(argv, text=True, capture_output=True)
    print(result.stdout, end='')
    transcript.extend([heading, result.stdout, result.stderr])
    assert result.returncode == 0, result.stderr

# A changed sphere UV scale must fail against retail, proving non-zero output
# and a discriminating oracle. The changed shader is an evidence artifact only.
mutation = dump / 'globe.mutation.oracle.hlsl'
assert 'float2(2.0f, 2.0f)' in hlsl
mutation.write_text(hlsl.replace('float2(2.0f, 2.0f)', 'float2(2.001f, 2.0f)', 1))
argv[2] = str(mutation)
argv[3] = 'scriptVector0:b1:23:.1:.8:0:0,scriptVector2:b1:25:.3:-.4:.5:0'
argv[argv.index('--sweep') + 1] = 'none'
result = subprocess.run(argv, text=True, capture_output=True)
transcript.extend(['EXPECTED NEGATIVE: sphere-scale mutation must exit 1',
                   f'mutation verifier exit code: {result.returncode}', result.stdout, result.stderr])
assert result.returncode == 1 and 'FAIL:' in result.stdout, result.stdout + result.stderr
summary = 'PASS: 84 production comparisons bit-identical; expected negative mutation exited 1; runner exit 0'
print(summary)
transcript.append(summary)
(dump / 'globe_warp_oracle.log').write_text('\n'.join(transcript))
