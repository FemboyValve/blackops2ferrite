// T6 pmove differential oracle launcher (x86): starts the retail dedicated server on a map, injects
// pmove_oracle.dll, waits until the DLL reports that every scenario of the job file ran, then ends the server
// process it started.
//
// usage: pmove_oracle_run.exe <game dir> <map> <job file> <log file> [timeout seconds]
#include <windows.h>
#include <cstdio>
#include <string>

static std::wstring Widen(const char* s)
{
    int n = MultiByteToWideChar(CP_UTF8, 0, s, -1, nullptr, 0);
    std::wstring w(n, L'\0');
    MultiByteToWideChar(CP_UTF8, 0, s, -1, w.data(), n);
    w.resize(n - 1);
    return w;
}

int main(int argc, char** argv)
{
    if (argc < 5)
    {
        fprintf(stderr, "usage: pmove_oracle_run.exe <game dir> <map> <job file> <log file> [timeout seconds]\n");
        return 2;
    }
    std::wstring game = Widen(argv[1]);
    std::string map = argv[2];
    std::string jobs = argv[3];
    std::string log = argv[4];
    int timeout = argc > 5 ? atoi(argv[5]) : 600;
    std::string done = log + ".done";
    DeleteFileA(done.c_str());

    wchar_t self[MAX_PATH];
    GetModuleFileNameW(nullptr, self, MAX_PATH);
    std::wstring dll(self);
    dll = dll.substr(0, dll.find_last_of(L"\\/") + 1) + L"pmove_oracle.dll";

    SetEnvironmentVariableA("T6_PMOVE_ORACLE_JOBS", jobs.c_str());
    SetEnvironmentVariableA("T6_PMOVE_ORACLE_LOG", log.c_str());
    SetEnvironmentVariableA("T6_PMOVE_ORACLE_DONE", done.c_str());
    SetEnvironmentVariableA("T6_PMOVE_ORACLE_MAP", map.c_str());

    std::wstring exe = game + L"\\CoDMPServer_s_PC.exe";
    std::wstring cmd = L"\"" + exe + L"\" license:test env:dev clientPlatform:pc serverid:1 +set logfile 2 +set sv_maxclients 18 +map " +
        Widen(map.c_str());
    STARTUPINFOW si{sizeof(si)};
    PROCESS_INFORMATION pi{};
    if (!CreateProcessW(exe.c_str(), cmd.data(), nullptr, nullptr, FALSE, BELOW_NORMAL_PRIORITY_CLASS | CREATE_NO_WINDOW,
            nullptr, game.c_str(), &si, &pi))
    {
        fprintf(stderr, "CreateProcess failed: %lu\n", GetLastError());
        return 1;
    }

    // Inject: LoadLibraryW(dll) in the server (both processes are x86, so kernel32's address is shared).
    size_t bytes = (dll.size() + 1) * sizeof(wchar_t);
    void* remote = VirtualAllocEx(pi.hProcess, nullptr, bytes, MEM_COMMIT, PAGE_READWRITE);
    WriteProcessMemory(pi.hProcess, remote, dll.c_str(), bytes, nullptr);
    auto loadLibrary = reinterpret_cast<LPTHREAD_START_ROUTINE>(
        GetProcAddress(GetModuleHandleW(L"kernel32.dll"), "LoadLibraryW"));
    HANDLE thread = CreateRemoteThread(pi.hProcess, nullptr, 0, loadLibrary, remote, 0, nullptr);
    if (!thread)
    {
        fprintf(stderr, "CreateRemoteThread failed: %lu\n", GetLastError());
        TerminateProcess(pi.hProcess, 1);
        return 1;
    }
    WaitForSingleObject(thread, 30000);
    DWORD module = 0;
    GetExitCodeThread(thread, &module);
    CloseHandle(thread);
    if (!module)
    {
        fprintf(stderr, "pmove_oracle.dll did not load\n");
        TerminateProcess(pi.hProcess, 1);
        return 1;
    }

    int result = 1;
    for (int waited = 0; waited < timeout * 10; ++waited)
    {
        if (GetFileAttributesA(done.c_str()) != INVALID_FILE_ATTRIBUTES)
        {
            result = 0;
            break;
        }
        if (WaitForSingleObject(pi.hProcess, 100) == WAIT_OBJECT_0)
        {
            fprintf(stderr, "server exited before the oracle finished\n");
            break;
        }
    }
    if (result != 0)
        fprintf(stderr, "oracle did not finish (see %s)\n", log.c_str());
    TerminateProcess(pi.hProcess, 0);
    WaitForSingleObject(pi.hProcess, 10000);
    CloseHandle(pi.hThread);
    CloseHandle(pi.hProcess);
    return result;
}
