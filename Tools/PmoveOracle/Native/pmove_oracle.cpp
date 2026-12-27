// T6 pmove differential oracle, retail side.
//
// This DLL is injected into the retail Black Ops II dedicated server (CoDMPServer_s_PC.exe, fixed image base
// 0x400000; symbols from E:/GitHub/BlackOps2/Retail/CoDMPServer_s_PC.map). Once the server runs a level it
// replays every scenario of the job file through the retail `Pmove` (0x008521f0) with the map's real clipMap,
// exactly as ClientThink_real (0x00574d00) drives it, and writes one playerState row per usercmd.
//
// Nothing in the movement path is reimplemented here: the DLL only builds the pmove_t the way ClientThink_real
// does (memset 0x280, localClientNum = INVALID, cmd/oldcmd, handler 1, tracemask, ps->speed) and reads the
// playerState_s back. Offsets are the retail PDB layout (E:/GitHub/BlackOps2/Engine/Checks/pdb_layout_checks.cpp).
//
// Environment (inherited from pmove_oracle_run.exe):
//   T6_PMOVE_ORACLE_JOBS  text file, one "<scenario path>\t<trace output path>" per line
//   T6_PMOVE_ORACLE_LOG   log file
//   T6_PMOVE_ORACLE_DONE  written last; the runner waits for it and then ends the server
#include <windows.h>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <cstdint>
#include <string>
#include <vector>

namespace
{
// ---- retail addresses (CoDMPServer_s_PC.map) ----
constexpr uintptr_t kG_RunFrame = 0x005a5190;   // ?G_RunFrame@@YAXH@Z
constexpr uintptr_t kPmove = 0x008521f0;        // ?Pmove@@YAXPAUpmove_t@@@Z (pm in EDI; ClientThink_real 00575xxx)
constexpr uintptr_t kCbuf_AddText = 0x00661490; // ?Cbuf_AddText@@YAXW4LocalClientNum_t@@PBD@Z
constexpr uintptr_t kG_pmove = 0x027e2590;      // ?g_pmove@@3PAUpmove_t@@A (pmove_t[MAX_CLIENTS])
constexpr uintptr_t kG_clients = 0x027f0758;    // ?g_clients@@3PAUgclient_t@@A (gclient_t[MAX_CLIENTS])

// G_RunFrame's first 6 bytes: push ebp / mov ebp,esp / and esp,0FFFFFFF8h (relocation-free).
constexpr unsigned char kG_RunFramePrologue[6] = {0x55, 0x8b, 0xec, 0x83, 0xe4, 0xf8};

// ---- retail layouts (pdb_layout_checks.cpp) ----
constexpr size_t kSizeofPlayerState = 10760;
constexpr size_t kSizeofGclient = 22536;
constexpr size_t kSizeofPmove = 3200;
constexpr size_t kPmoveClearBytes = 0x280; // ClientThink_real: memset(g_pmove + n, 0, 0x280)

namespace ps_off
{
constexpr int commandTime = 0, pm_type = 4, pm_flags = 12, weapFlags = 16, otherFlags = 24, pm_time = 28;
constexpr int origin = 40, velocity = 52, weaponTime = 76, gravity = 140, leanf = 144, speed = 148;
constexpr int delta_angles = 152, groundEntityNum = 164, moverEntityNum = 168, jumpTime = 192, jumpOriginZ = 196;
constexpr int eFlags = 252, eFlags2 = 256, vehicleStateEntity = 260 + 72, clientNum = 416, weapon = 440;
constexpr int weaponstate = 464, viewangles = 504, viewHeightTarget = 516, viewHeightCurrent = 520;
constexpr int viewHeightLerpTime = 524, viewlocked_entNum = 1140, proneDirection = 1124;
constexpr int sprintState = 1208; // SprintState: +0 buttonUpRequired +4 delay +8 lastStart +12 lastEnd +16 startMaxLength +20 duration +24 cooldown
constexpr int fTorsoPitch = 1240, fWaistPitch = 1244, moveSpeedScaleMultiplier = 1292, mantleState = 1296;
constexpr int perks = 1352, aimSpreadScale = 1416, waterlevel = 1464;
} // namespace ps_off

namespace pm_off
{
constexpr int ps = 0, cmd = 4, oldcmd = 72, tracemask = 140, mins = 408, maxs = 420, handler = 620, localClientNum = 624;
} // namespace pm_off

constexpr size_t kSizeofUsercmd = 68;
namespace cmd_off
{
constexpr int serverTime = 0, button_bits = 4, angles = 12, weapon = 24, forwardmove = 36, rightmove = 37;
} // namespace cmd_off

template <class T> T& At(void* base, int offset) { return *reinterpret_cast<T*>(static_cast<char*>(base) + offset); }

FILE* g_log;
void Log(const char* fmt, ...)
{
    if (!g_log)
        return;
    va_list args;
    va_start(args, fmt);
    vfprintf(g_log, fmt, args);
    va_end(args);
    fputc('\n', g_log);
    fflush(g_log);
}

std::string Env(const char* name)
{
    char buffer[4096];
    DWORD n = GetEnvironmentVariableA(name, buffer, sizeof(buffer));
    return n && n < sizeof(buffer) ? std::string(buffer, n) : std::string();
}

// ---- scenario (the t6pmove-scenario text format, Tools/PmoveOracle/README in PmoveParity.md) ----
struct Cmd
{
    int serverTime = 0;
    uint32_t buttons0 = 0, buttons1 = 0;
    int forward = 0, right = 0;
    int angles[3] = {};
    uint32_t weapon = 0;
};

struct Scenario
{
    std::string name;
    int clientNum = 0;
    int commandTime = 0;
    float origin[3] = {}, velocity[3] = {}, viewangles[3] = {}, deltaAngles[3] = {};
    uint32_t pmFlags = 0;
    int pmType = 0, gravity = 800, speed = 190;
    int viewHeightTarget = 60;
    float viewHeightCurrent = 60.f;
    int sprintDuration = 0, sprintCooldown = 0;
    float moveSpeedScaleMultiplier = 1.f;
    uint32_t weapon = 0;
    std::vector<Cmd> cmds;
};

bool ParseScenario(const char* path, Scenario& s, std::string& error)
{
    FILE* f = fopen(path, "r");
    if (!f)
    {
        error = "cannot open scenario";
        return false;
    }
    char line[1024];
    bool header = false;
    while (fgets(line, sizeof(line), f))
    {
        char key[128] = {};
        if (line[0] == '#' || sscanf(line, "%127s", key) != 1)
            continue;
        const char* rest = line + strlen(key);
        if (!header)
        {
            if (strcmp(key, "t6pmove-scenario") != 0)
            {
                error = "missing t6pmove-scenario header";
                fclose(f);
                return false;
            }
            header = true;
            continue;
        }
        if (!strcmp(key, "name")) { char v[256] = {}; sscanf(rest, "%255s", v); s.name = v; }
        else if (!strcmp(key, "map")) {}
        else if (!strcmp(key, "clientNum")) sscanf(rest, "%d", &s.clientNum);
        else if (!strcmp(key, "ps.commandTime")) sscanf(rest, "%d", &s.commandTime);
        else if (!strcmp(key, "ps.origin")) sscanf(rest, "%f %f %f", &s.origin[0], &s.origin[1], &s.origin[2]);
        else if (!strcmp(key, "ps.velocity")) sscanf(rest, "%f %f %f", &s.velocity[0], &s.velocity[1], &s.velocity[2]);
        else if (!strcmp(key, "ps.viewangles")) sscanf(rest, "%f %f %f", &s.viewangles[0], &s.viewangles[1], &s.viewangles[2]);
        else if (!strcmp(key, "ps.delta_angles")) sscanf(rest, "%f %f %f", &s.deltaAngles[0], &s.deltaAngles[1], &s.deltaAngles[2]);
        else if (!strcmp(key, "ps.pm_flags")) sscanf(rest, "%x", &s.pmFlags);
        else if (!strcmp(key, "ps.pm_type")) sscanf(rest, "%d", &s.pmType);
        else if (!strcmp(key, "ps.gravity")) sscanf(rest, "%d", &s.gravity);
        else if (!strcmp(key, "ps.speed")) sscanf(rest, "%d", &s.speed);
        else if (!strcmp(key, "ps.viewHeightTarget")) sscanf(rest, "%d", &s.viewHeightTarget);
        else if (!strcmp(key, "ps.viewHeightCurrent")) sscanf(rest, "%f", &s.viewHeightCurrent);
        else if (!strcmp(key, "ps.sprintDuration")) sscanf(rest, "%d", &s.sprintDuration);
        else if (!strcmp(key, "ps.sprintCooldown")) sscanf(rest, "%d", &s.sprintCooldown);
        else if (!strcmp(key, "ps.moveSpeedScaleMultiplier")) sscanf(rest, "%f", &s.moveSpeedScaleMultiplier);
        else if (!strcmp(key, "ps.weapon")) sscanf(rest, "%u", &s.weapon);
        else if (!strcmp(key, "cmd"))
        {
            Cmd c;
            // cmd <serverTime> <buttons0 hex> <buttons1 hex> <forward> <right> <angle0> <angle1> <angle2> <weapon> [stance]
            if (sscanf(rest, "%d %x %x %d %d %d %d %d %u", &c.serverTime, &c.buttons0, &c.buttons1, &c.forward, &c.right,
                    &c.angles[0], &c.angles[1], &c.angles[2], &c.weapon) != 9)
            {
                error = std::string("bad cmd line: ") + line;
                fclose(f);
                return false;
            }
            s.cmds.push_back(c);
        }
        else
        {
            error = std::string("unknown key: ") + key;
            fclose(f);
            return false;
        }
    }
    fclose(f);
    if (!header)
        error = "empty scenario";
    return header;
}

void WriteUsercmd(void* dst, const Cmd& c)
{
    memset(dst, 0, kSizeofUsercmd);
    At<int>(dst, cmd_off::serverTime) = c.serverTime;
    At<uint32_t>(dst, cmd_off::button_bits) = c.buttons0;
    At<uint32_t>(dst, cmd_off::button_bits + 4) = c.buttons1;
    for (int i = 0; i < 3; ++i)
        At<int>(dst, cmd_off::angles + 4 * i) = c.angles[i];
    At<uint32_t>(dst, cmd_off::weapon) = c.weapon;
    At<signed char>(dst, cmd_off::forwardmove) = static_cast<signed char>(c.forward);
    At<signed char>(dst, cmd_off::rightmove) = static_cast<signed char>(c.right);
}

void CallPmove(void* pm)
{
    __asm {
        pushad
        mov edi, pm
        mov eax, kPmove
        call eax
        popad
    }
}

// The t6pmove-trace columns; the C# replay writes the same names (T6PmoveOracleFormat.TraceColumns).
const char* kColumns =
    "idx serverTime commandTime origin.x origin.y origin.z velocity.x velocity.y velocity.z pm_flags pm_time pm_type "
    "groundEntityNum viewHeightTarget viewHeightCurrent jumpTime jumpOriginZ sprint.buttonUpRequired sprint.delay "
    "sprint.lastStart sprint.lastEnd sprint.startMaxLength viewangles.pitch viewangles.yaw waterlevel eFlags "
    "proneDirection maxs.z";

void WriteRow(FILE* out, int idx, const Cmd& c, void* ps, void* pm)
{
    auto f = [&](int off) { return At<float>(ps, off); };
    auto i = [&](int off) { return At<int>(ps, off); };
    fprintf(out,
        "row %d %d %d %.9g %.9g %.9g %.9g %.9g %.9g %08x %d %d %d %d %.9g %d %.9g %d %d %d %d %d %.9g %.9g %d %08x %.9g %.9g\n",
        idx, c.serverTime, i(ps_off::commandTime), f(ps_off::origin), f(ps_off::origin + 4), f(ps_off::origin + 8),
        f(ps_off::velocity), f(ps_off::velocity + 4), f(ps_off::velocity + 8), At<uint32_t>(ps, ps_off::pm_flags),
        i(ps_off::pm_time), i(ps_off::pm_type), i(ps_off::groundEntityNum), i(ps_off::viewHeightTarget),
        f(ps_off::viewHeightCurrent), i(ps_off::jumpTime), f(ps_off::jumpOriginZ), i(ps_off::sprintState),
        i(ps_off::sprintState + 4), i(ps_off::sprintState + 8), i(ps_off::sprintState + 12), i(ps_off::sprintState + 16),
        f(ps_off::viewangles), f(ps_off::viewangles + 4), i(ps_off::waterlevel), At<uint32_t>(ps, ps_off::eFlags),
        f(ps_off::proneDirection), At<float>(pm, pm_off::maxs + 8));
}

int RunCommands(Scenario& s, FILE* out, void* ps, void* pm, std::vector<unsigned char>& oldcmd, int& idx)
{
    __try
    {
        for (; idx < static_cast<int>(s.cmds.size()); ++idx)
        {
            const Cmd& c = s.cmds[idx];
            // ClientThink_real (00574d00): memset(pm, 0, 0x280); localClientNum = INVALID; ps; cmd; oldcmd;
            // handler = 1; tracemask = ((pm_type < 10) - 1 & 0xfdff8000) + 0x2818011; ps->speed = g_speed.
            memset(pm, 0, kPmoveClearBytes);
            At<int>(pm, pm_off::localClientNum) = -1;
            At<void*>(pm, pm_off::ps) = ps;
            WriteUsercmd(static_cast<char*>(pm) + pm_off::cmd, c);
            memcpy(static_cast<char*>(pm) + pm_off::oldcmd, oldcmd.data(), kSizeofUsercmd);
            At<unsigned char>(pm, pm_off::handler) = 1;
            int pmType = At<int>(ps, ps_off::pm_type);
            At<uint32_t>(pm, pm_off::tracemask) = ((pmType < 10 ? 1u : 0u) - 1u & 0xfdff8000u) + 0x2818011u;
            At<int>(ps, ps_off::speed) = s.speed;
            CallPmove(pm);
            // sess.oldcmd for the next think is this think's command (ClientThink / SV_ClientThink).
            WriteUsercmd(oldcmd.data(), c);
            WriteRow(out, idx, c, ps, pm);
        }
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        return static_cast<int>(GetExceptionCode());
    }
    return 0;
}

void RunScenario(const std::string& scenarioPath, const std::string& outPath)
{
    Scenario s;
    std::string error;
    if (!ParseScenario(scenarioPath.c_str(), s, error))
    {
        Log("FAIL %s: %s", scenarioPath.c_str(), error.c_str());
        return;
    }
    FILE* out = fopen(outPath.c_str(), "w");
    if (!out)
    {
        Log("FAIL %s: cannot write %s", scenarioPath.c_str(), outPath.c_str());
        return;
    }
    void* ps = reinterpret_cast<char*>(kG_clients) + kSizeofGclient * s.clientNum; // gclient_t::ps at +0
    void* pm = reinterpret_cast<char*>(kG_pmove) + kSizeofPmove * s.clientNum;

    memset(ps, 0, kSizeofPlayerState);
    At<int>(ps, ps_off::commandTime) = s.commandTime;
    At<int>(ps, ps_off::pm_type) = s.pmType;
    At<uint32_t>(ps, ps_off::pm_flags) = s.pmFlags;
    for (int k = 0; k < 3; ++k)
    {
        At<float>(ps, ps_off::origin + 4 * k) = s.origin[k];
        At<float>(ps, ps_off::velocity + 4 * k) = s.velocity[k];
        At<float>(ps, ps_off::viewangles + 4 * k) = s.viewangles[k];
        At<float>(ps, ps_off::delta_angles + 4 * k) = s.deltaAngles[k];
    }
    At<int>(ps, ps_off::gravity) = s.gravity;
    At<int>(ps, ps_off::speed) = s.speed;
    At<int>(ps, ps_off::groundEntityNum) = 0x3ff;
    At<int>(ps, ps_off::moverEntityNum) = 0x3ff;
    At<int>(ps, ps_off::vehicleStateEntity) = 0x3ff;
    At<int>(ps, ps_off::viewlocked_entNum) = 0x3ff;
    At<int>(ps, ps_off::clientNum) = s.clientNum;
    At<uint32_t>(ps, ps_off::weapon) = s.weapon;
    At<int>(ps, ps_off::viewHeightTarget) = s.viewHeightTarget;
    At<float>(ps, ps_off::viewHeightCurrent) = s.viewHeightCurrent;
    At<int>(ps, ps_off::sprintState + 20) = s.sprintDuration;
    At<int>(ps, ps_off::sprintState + 24) = s.sprintCooldown;
    At<float>(ps, ps_off::moveSpeedScaleMultiplier) = s.moveSpeedScaleMultiplier;

    fprintf(out, "t6pmove-trace 1\nsource retail CoDMPServer_s_PC.exe Pmove 0x008521f0\nscenario %s\ncolumns %s\n",
        s.name.c_str(), kColumns);
    std::vector<unsigned char> oldcmd(kSizeofUsercmd, 0);
    int idx = 0;
    int code = RunCommands(s, out, ps, pm, oldcmd, idx);
    if (code != 0)
    {
        fprintf(out, "fault %d 0x%08x\n", idx, code);
        Log("FAULT %s at cmd %d: exception 0x%08x", s.name.c_str(), idx, code);
    }
    else
        Log("OK %s: %d commands", s.name.c_str(), static_cast<int>(s.cmds.size()));
    fclose(out);
    // Leave the slot as an unused client again.
    memset(ps, 0, kSizeofPlayerState);
    memset(pm, 0, kPmoveClearBytes);
}

int g_frames;
bool g_done;
uintptr_t g_resume = kG_RunFrame + sizeof(kG_RunFramePrologue);

void __cdecl OracleTick()
{
    if (g_done)
        return;
    // Let the level run a few frames first (G_InitGame, entity spawns, level scripts start).
    if (++g_frames < 20)
        return;
    g_done = true;
    std::string jobs = Env("T6_PMOVE_ORACLE_JOBS");
    Log("level running (%d G_RunFrame calls); jobs %s", g_frames, jobs.c_str());
    if (FILE* f = fopen(jobs.c_str(), "r"))
    {
        char line[2048];
        while (fgets(line, sizeof(line), f))
        {
            std::string text(line);
            while (!text.empty() && (text.back() == '\n' || text.back() == '\r'))
                text.pop_back();
            size_t tab = text.find('\t');
            if (tab == std::string::npos)
                continue;
            RunScenario(text.substr(0, tab), text.substr(tab + 1));
        }
        fclose(f);
    }
    else
        Log("FAIL cannot open job file");
    std::string done = Env("T6_PMOVE_ORACLE_DONE");
    if (FILE* f = fopen(done.c_str(), "w"))
    {
        fputs("done\n", f);
        fclose(f);
    }
    Log("done");
}

__declspec(naked) void G_RunFrameHook()
{
    __asm {
        pushad
        pushfd
        call OracleTick
        popfd
        popad
        push ebp
        mov ebp, esp
        and esp, 0xfffffff8
        jmp dword ptr [g_resume]
    }
}

// Queue the level load through the server's own command buffer once the engine is up, in case the command line
// did not start one (Cbuf_AddText(LOCAL_CLIENT_0, text) is cdecl: 00661490 reads both arguments from the stack).
DWORD WINAPI MapThread(void*)
{
    std::string map = Env("T6_PMOVE_ORACLE_MAP");
    if (map.empty())
        return 0;
    Sleep(15000);
    if (g_frames == 0)
    {
        std::string text = "map " + map + "\n";
        Log("no level after 15 s; Cbuf_AddText(\"%s\")", map.c_str());
        using CbufAddText = void(__cdecl*)(int, const char*);
        reinterpret_cast<CbufAddText>(kCbuf_AddText)(0, text.c_str());
    }
    return 0;
}

bool InstallHook()
{
    unsigned char* target = reinterpret_cast<unsigned char*>(kG_RunFrame);
    if (memcmp(target, kG_RunFramePrologue, sizeof(kG_RunFramePrologue)) != 0)
    {
        Log("FAIL G_RunFrame prologue differs: not the retail CoDMPServer_s_PC.exe image");
        return false;
    }
    DWORD old;
    VirtualProtect(target, sizeof(kG_RunFramePrologue), PAGE_EXECUTE_READWRITE, &old);
    target[0] = 0xe9;
    *reinterpret_cast<int32_t*>(target + 1) =
        static_cast<int32_t>(reinterpret_cast<uintptr_t>(&G_RunFrameHook) - (kG_RunFrame + 5));
    target[5] = 0x90;
    VirtualProtect(target, sizeof(kG_RunFramePrologue), old, &old);
    FlushInstructionCache(GetCurrentProcess(), target, sizeof(kG_RunFramePrologue));
    return true;
}
} // namespace

BOOL WINAPI DllMain(HINSTANCE, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH)
    {
        std::string log = Env("T6_PMOVE_ORACLE_LOG");
        if (!log.empty())
            g_log = fopen(log.c_str(), "w");
        Log("pmove oracle attached");
        if (InstallHook())
        {
            Log("G_RunFrame hook installed");
        }
    }
    return TRUE;
}
