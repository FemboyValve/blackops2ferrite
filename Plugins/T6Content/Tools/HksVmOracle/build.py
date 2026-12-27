import os, pathlib, sys
ROOT = pathlib.Path("E:/GitHub/BlackOps2")
sys.path.insert(0, str(ROOT / "tools"))
sys.path.insert(0, str(ROOT / "tools/lui/hks_selftest"))
import msvc_env
import build_standalone as bs
out = pathlib.Path(__file__).resolve().parent / "bin"
out.mkdir(exist_ok=True)
srcs = [str(ROOT / "Game/Client/Executable/modules/hks_pc" / f) for f in bs.VM]
srcs += [str(ROOT / "tools/lui/hks_selftest/hks_engine_seam_standalone.cpp"), str(pathlib.Path(__file__).resolve().parent / "oracle_main.cpp")]
for f in ["lui_cod_seam_standalone.cpp","lui_cod_t0_seam_standalone.cpp","lui_cod_t1_seam_standalone.cpp","lui_cod_mp_seam_standalone.cpp"]:
    srcs.append(str(ROOT / "tools/lui/hks_selftest" / f))
args = ["/std:c++17", "/W3", "/O2", "/Zi", "/MT", "/fp:strict", "/DHKS_STANDALONE",
        "/I" + str(ROOT / "Game/Client/Executable/modules/hks_pc"),
        "/Fo" + str(out) + os.sep, "/Fe" + str(out / "hks_oracle.exe"), "/Fd" + str(out / "hks_oracle.pdb")]
args += srcs + ["/link", "/DEBUG", "dbghelp.lib"]
code, text = msvc_env.run_cl(args, cwd=str(ROOT))
print(text[-3000:])
sys.exit(code)
