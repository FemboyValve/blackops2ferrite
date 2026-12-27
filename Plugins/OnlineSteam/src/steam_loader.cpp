#include "steam_loader.hpp"

#if defined(_WIN32)
#ifndef NOMINMAX
#define NOMINMAX
#endif
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#else
#include <dlfcn.h>
#endif

#include <cstdio>
#include <vector>

namespace online_steam
{
namespace
{
#if defined(_WIN32)
constexpr const char* kLibraryName = "steam_api64.dll";
constexpr const char* kRedistFolder = "win64";
#elif defined(__APPLE__)
constexpr const char* kLibraryName = "libsteam_api.dylib";
constexpr const char* kRedistFolder = "osx";
#elif defined(__aarch64__)
constexpr const char* kLibraryName = "libsteam_api.so";
constexpr const char* kRedistFolder = "linuxarm64";
#else
constexpr const char* kLibraryName = "libsteam_api.so";
constexpr const char* kRedistFolder = "linux64";
#endif

void* open_library(const std::string& path)
{
#if defined(_WIN32)
    const int wide = MultiByteToWideChar(CP_UTF8, 0, path.c_str(), -1, nullptr, 0);
    if (wide <= 0) return nullptr;
    std::vector<wchar_t> buffer(static_cast<size_t>(wide));
    MultiByteToWideChar(CP_UTF8, 0, path.c_str(), -1, buffer.data(), wide);
    // Altered search path: the library's own dependencies resolve next to it.
    return reinterpret_cast<void*>(LoadLibraryExW(buffer.data(), nullptr, LOAD_WITH_ALTERED_SEARCH_PATH));
#else
    return dlopen(path.c_str(), RTLD_NOW | RTLD_LOCAL);
#endif
}

void* find_symbol(void* handle, const char* name)
{
#if defined(_WIN32)
    return reinterpret_cast<void*>(GetProcAddress(static_cast<HMODULE>(handle), name));
#else
    return dlsym(handle, name);
#endif
}

bool file_exists(const std::string& path)
{
#if defined(_WIN32)
    const int wide = MultiByteToWideChar(CP_UTF8, 0, path.c_str(), -1, nullptr, 0);
    if (wide <= 0) return false;
    std::vector<wchar_t> buffer(static_cast<size_t>(wide));
    MultiByteToWideChar(CP_UTF8, 0, path.c_str(), -1, buffer.data(), wide);
    const DWORD attributes = GetFileAttributesW(buffer.data());
    return attributes != INVALID_FILE_ATTRIBUTES && (attributes & FILE_ATTRIBUTE_DIRECTORY) == 0;
#else
    void* probe = dlopen(path.c_str(), RTLD_LAZY | RTLD_NOLOAD);
    if (probe != nullptr) { dlclose(probe); return true; }
    FILE* file = std::fopen(path.c_str(), "rb");
    if (file == nullptr) return false;
    std::fclose(file);
    return true;
#endif
}

std::string join(const std::string& directory, const std::string& tail)
{
    if (directory.empty()) return tail;
    const char last = directory.back();
    return (last == '/' || last == '\\') ? directory + tail : directory + "/" + tail;
}
} // namespace

bool SteamLibrary::load(const std::string& plugin_directory, std::string& error)
{
    if (loaded()) return true;
    if (handle_ == nullptr)
    {
        std::vector<std::string> candidates;
        if (!plugin_directory.empty())
        {
            candidates.push_back(join(join(plugin_directory, "Binaries"), kLibraryName));
            candidates.push_back(join(join(join(join(plugin_directory, "Thirdparty/steamworks-1.63/redistributable_bin"), kRedistFolder), ""), kLibraryName));
        }
        for (const std::string& candidate : candidates)
        {
            if (!file_exists(candidate)) continue;
            handle_ = open_library(candidate);
            if (handle_ != nullptr) break;
        }
        if (handle_ == nullptr) handle_ = open_library(kLibraryName); // system loader path
        if (handle_ == nullptr)
        {
            error = std::string("The Steam client library (") + kLibraryName + ") was not found next to the OnlineSteam plugin binary.";
            return false;
        }
    }

    SteamApi resolved;
    const char* missing = nullptr;
#define STEAM_FN(name) \
    if (missing == nullptr) \
    { \
        resolved.name = reinterpret_cast<decltype(resolved.name)>(find_symbol(handle_, #name)); \
        if (resolved.name == nullptr) missing = #name; \
    }
#include "steam_functions.inc"
#undef STEAM_FN
    if (missing != nullptr)
    {
        error = std::string(kLibraryName) + " does not export " + missing + " (Steamworks SDK 1.63 library required).";
        return false;
    }
    api_ = resolved;
    complete_ = true;
    return true;
}
} // namespace online_steam
