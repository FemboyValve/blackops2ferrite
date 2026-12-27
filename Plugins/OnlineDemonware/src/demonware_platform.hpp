// The "DEMONWARE" online platform: implements FerriteOnlinePlatformV1 (ferrite_online_platform_abi.h) over the ported Demonware client stack (src/bd/**).
// Chunk C5a implements Identity (login through the Steam ticket seam), Sessions (public match search + join), and Connections (game traffic over the
// socket router). The service functions live in platform_core.cpp / platform_sessions.cpp / platform_connections.cpp, the C tables in platform_tables.cpp
// (see platform_internal.hpp for the mapping and the ABI gaps). Only chunk C5a edits this file.
#pragma once

#include "ferrite_online_platform_abi.h"
#include "runtime_plugin_api.hpp"

#include <cstring>
#include <memory>

namespace online_demonware
{
struct PlatformState;

inline void set_result(FerriteOnlineResult* out, uint32_t code, const char* message = nullptr)
{
    if (out == nullptr) return;
    std::memset(out, 0, sizeof(*out));
    out->code = code;
    if (message != nullptr)
    {
        std::strncpy(out->message, message, sizeof(out->message) - 1);
        out->message[sizeof(out->message) - 1] = '\0';
    }
}

class DemonwarePlatform
{
public:
    DemonwarePlatform();
    ~DemonwarePlatform();
    DemonwarePlatform(const DemonwarePlatform&) = delete;
    DemonwarePlatform& operator=(const DemonwarePlatform&) = delete;

    void configure(const ferrite::RuntimePluginHostV2& host) { host_ = &host; }
    const FerriteOnlinePlatformV1& platform_table() const { return table_; }
    FerriteOnlinePlatformV1& mutable_table() { return table_; }
    const ferrite::RuntimePluginHostV2* runtime_host() const { return host_; }
    PlatformState& state() { return *state_; }

    uint32_t initialize(const FerriteOnlineHostV1* host, FerriteOnlineResult* out_result);
    void shutdown();
    uint32_t create_context(uint32_t role, FerriteOnlineStr settings_json, FerriteOnlineContext* out_context, FerriteOnlineResult* out_result);

private:
    const ferrite::RuntimePluginHostV2* host_ = nullptr;
    FerriteOnlinePlatformV1 table_;
    std::unique_ptr<PlatformState> state_;
};

// Fills the C ABI table (demonware_platform.cpp + platform_tables.cpp).
void build_platform_table(DemonwarePlatform& platform, FerriteOnlinePlatformV1& table);
} // namespace online_demonware
