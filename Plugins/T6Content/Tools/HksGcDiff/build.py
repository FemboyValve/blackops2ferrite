import os, pathlib, sys
ROOT = pathlib.Path(r"E:\GitHub\BlackOps2")
sys.path.insert(0, str(ROOT / "tools"))
sys.path.insert(0, str(ROOT / "tools/lui/hks_selftest"))
import msvc_env
import build_standalone as bs
out = pathlib.Path(sys.argv[1]).resolve(); out.mkdir(parents=True, exist_ok=True)
srcs = [str(ROOT / "Game/Client/Executable/modules/hks_pc" / f) for f in bs.VM]
srcs += [str(ROOT / "tools/lui/hks_selftest" / f) for f in ["hks_engine_seam_standalone.cpp", "lui_cod_seam_standalone.cpp",
         "lui_cod_t0_seam_standalone.cpp", "lui_cod_t1_seam_standalone.cpp", "lui_cod_mp_seam_standalone.cpp"]]
main = sys.argv[2] if len(sys.argv) > 2 else "gc_trace"
srcs += [str(pathlib.Path(__file__).resolve().parent / (main + ".cpp"))]
args = ["/std:c++17", "/W3", "/Od", "/Zi", "/MT", "/fp:strict", "/DHKS_STANDALONE",
        "/I" + str(ROOT / "Game/Client/Executable/modules/hks_pc"),
        "/Fo" + str(out) + os.sep, "/Fe" + str(out / (main + ".exe")), "/Fd" + str(out / (main + ".pdb"))]
args += srcs + ["/link", "/DEBUG", "dbghelp.lib", "/BASE:0x60000000", "/DYNAMICBASE:NO", "/FIXED"]
code, text = msvc_env.run_cl(args, cwd=str(ROOT))
print("\n".join(l for l in text.splitlines() if "error" in l or "warning" in l))
sys.exit(code)
