// Runtime plugin entry of OnlineDemonware: a process-scoped image (ferrite_runtime_plugin_v2) that registers the "DEMONWARE"
// online platform with the engine's online registry from process_startup, exactly like OnlineSteam registers "STEAM".
// No exception crosses the image boundary. The project does not route to this platform yet.
#include "bd/core/core.hpp"
#include "bd/core/exe_keys.hpp"
#include "bd/lobby/auth_common.hpp"
#include "demonware_platform.hpp"
#include "runtime_plugin_api.hpp"

#include <new>
#include <string>

namespace
{
// BD_MAGIC_NUMBER provider (AuthUtility::set_magic_number_provider): read from the installed game's data (exe_keys, structurally validated).
// Both clients carry the same value; multiplayer is tried first, then zombies. The GameInstallPath setting is wired by the platform adapter
// (C5a); until then the Steam library is searched.
bool read_magic_number(void*, online_demonware::bd::uint* value, std::string* error)
{
    using namespace online_demonware::bd;
    std::string last_error;
    for (const GameProduct product : {GameProduct::Multiplayer, GameProduct::Zombies})
    {
        ExeKeys keys;
        if (keys.load(std::string(), product, &last_error) && keys.get_uint32(KeyId::MagicNumber, value, &last_error)) return true;
    }
    if (error != nullptr) *error = last_error;
    return false;
}

struct PluginInstance
{
    online_demonware::DemonwarePlatform platform;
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
        // Install the bd allocator once, before ANY bd allocation (memory.hpp: blocks are not portable between the C-heap fallback and
        // the malloc-chain allocator).
        if (!online_demonware::bd::Core::is_initialized()) online_demonware::bd::Core::init(true);
        online_demonware::bd::AuthUtility::set_magic_number_provider(&read_magic_number, nullptr);
        auto* created = new (std::nothrow) PluginInstance();
        if (created == nullptr) return false;
        *instance = created; // a failed startup still returns the partial owner so process_shutdown releases it
        created->host = host;
        created->platform.configure(*host);
        online_demonware::build_platform_table(created->platform, created->platform.mutable_table());

        std::uint32_t minor = 0;
        const auto* registry = static_cast<const FerriteOnlineRegistryV1*>(
            host->get_host_service(host->engine, FERRITE_ONLINE_HOST_SERVICE_NAME, FERRITE_ONLINE_HOST_SERVICE_MAJOR, &minor));
        if (registry == nullptr || registry->register_platform == nullptr)
        {
            host_log(host, 1, "OnlineDemonware: this host has no online registry (ferrite.online); the DEMONWARE platform stays inactive here.");
            return true;
        }
        FerriteOnlineResult result;
        std::memset(&result, 0, sizeof(result));
        const std::uint32_t code = registry->register_platform(registry->registry, &created->platform.platform_table(), &created->platform, &result);
        if (code != FERRITE_ONLINE_OK)
        {
            host_log(host, 3, std::string("OnlineDemonware: registering the DEMONWARE platform failed: ") + result.message);
            return false;
        }
        return true;
    }
    catch (...)
    {
        host_log(host, 3, "OnlineDemonware: process_startup threw.");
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
    sizeof(ferrite::RuntimePluginApiV2), 2, "OnlineDemonware", static_cast<std::uint32_t>(ferrite::RuntimePluginScope::Process), 0,
    nullptr, nullptr, process_startup, process_shutdown, session_attach, session_detach, nullptr, nullptr};
} // namespace

#ifdef _WIN32
extern "C" __declspec(dllexport)
#else
extern "C" __attribute__((visibility("default")))
#endif
const ferrite::RuntimePluginApiV2* ferrite_runtime_plugin_v2() { return &kApi; }
