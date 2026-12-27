// Runtime loader for the Steam client library (steam_api64.dll / libsteam_api.so / libsteam_api.dylib). The plugin links no
// import library: a missing library or symbol makes the platform's initialize fail with a clear message and the engine falls
// back per its routing.
#pragma once

#include "steam_includes.hpp"

#include <string>

namespace online_steam
{
struct SteamApi
{
#define STEAM_FN(name) decltype(&::name) name = nullptr;
#include "steam_functions.inc"
#undef STEAM_FN
};

class SteamLibrary
{
public:
    // Idempotent. plugin_directory is the plugin root (host->plugin_directory). Search order: <plugin>/Binaries (shipping layout,
    // staged by the build), then the vendored redistributable folder (development checkout), then the system loader path.
    bool load(const std::string& plugin_directory, std::string& error);
    bool loaded() const { return handle_ != nullptr && complete_; }
    const SteamApi& api() const { return api_; }

private:
    void* handle_ = nullptr;
    bool complete_ = false;
    SteamApi api_;
};
} // namespace online_steam
