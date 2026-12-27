// Runtime plugin entry of OnlineSteam: a process-scoped image (ferrite_runtime_plugin_v2) that registers the "STEAM" online
// platform with the engine's online registry from process_startup. No exception crosses the image boundary.
#include "runtime_plugin_api.hpp"
#include "steam_platform.hpp"

#include <new>
#include <string>

namespace
{
struct PluginInstance
{
    online_steam::SteamPlatform platform;
    const ferrite::RuntimePluginHostV2* host = nullptr;
};

void host_log(const ferrite::RuntimePluginHostV2* host, std::uint32_t level, const std::string& text) noexcept
{
    try
    {
        if (host != nullptr && host->log != nullptr) host->log(host->engine, level, text.c_str());
    }
    catch (...) {}
}

bool process_startup(const ferrite::RuntimePluginHostV2* host, void** instance) noexcept
{
    if (instance == nullptr) return false;
    *instance = nullptr;
    if (host == nullptr || host->get_host_service == nullptr) return false;
    try
    {
        auto* created = new (std::nothrow) PluginInstance();
        if (created == nullptr) return false;
        *instance = created; // a failed startup still returns the partial owner so process_shutdown releases it
        created->host = host;
        created->platform.configure(*host);
        online_steam::build_platform_table(created->platform, created->platform.mutable_table());

        std::uint32_t minor = 0;
        const auto* registry = static_cast<const FerriteOnlineRegistryV1*>(
            host->get_host_service(host->engine, FERRITE_ONLINE_HOST_SERVICE_NAME, FERRITE_ONLINE_HOST_SERVICE_MAJOR, &minor));
        if (registry == nullptr || registry->register_platform == nullptr)
        {
            // Hosts without online services (the editor, tools) load the plugin too: stay inert instead of failing the
            // host's startup. Games always have the registry, so STEAM still registers wherever it can be used.
            host_log(host, 1, "OnlineSteam: this host has no online registry (ferrite.online); the STEAM platform stays inactive here.");
            return true;
        }
        FerriteOnlineResult result;
        std::memset(&result, 0, sizeof(result));
        const std::uint32_t code = registry->register_platform(registry->registry, &created->platform.platform_table(), &created->platform, &result);
        if (code != FERRITE_ONLINE_OK)
        {
            host_log(host, 3, std::string("OnlineSteam: registering the STEAM platform failed: ") + result.message);
            return false;
        }
        return true;
    }
    catch (...)
    {
        host_log(host, 3, "OnlineSteam: process_startup threw.");
        return false;
    }
}

void process_shutdown(void* instance) noexcept
{
    try { delete static_cast<PluginInstance*>(instance); }
    catch (...) {}
}

void session_attach(void*, std::uint64_t) noexcept {}
void session_detach(void*, std::uint64_t) noexcept {}

const ferrite::RuntimePluginApiV2 kApi{
    sizeof(ferrite::RuntimePluginApiV2), 2, "OnlineSteam", static_cast<std::uint32_t>(ferrite::RuntimePluginScope::Process), 0,
    nullptr, nullptr, process_startup, process_shutdown, session_attach, session_detach, nullptr, nullptr};
} // namespace

#ifdef _WIN32
extern "C" __declspec(dllexport)
#else
extern "C" __attribute__((visibility("default")))
#endif
const ferrite::RuntimePluginApiV2* ferrite_runtime_plugin_v2() { return &kApi; }
