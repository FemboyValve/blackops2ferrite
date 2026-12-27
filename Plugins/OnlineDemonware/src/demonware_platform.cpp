// The C ABI of the DEMONWARE platform: lifecycle slots; the service tables are filled by platform_tables.cpp (fill_service_tables).
#include "demonware_platform.hpp"

#include "platform_internal.hpp"

namespace online_demonware
{
namespace
{
#define DP(c) static_cast<DemonwarePlatform*>(c)
} // namespace

DemonwarePlatform::DemonwarePlatform() : state_(std::make_unique<PlatformState>()) { std::memset(&table_, 0, sizeof(table_)); }

DemonwarePlatform::~DemonwarePlatform() = default;

uint32_t DemonwarePlatform::initialize(const FerriteOnlineHostV1* host, FerriteOnlineResult* out_result) { return detail::core_initialize(*this, host, out_result); }

void DemonwarePlatform::shutdown() { detail::core_shutdown(*this); }

uint32_t DemonwarePlatform::create_context(uint32_t role, FerriteOnlineStr settings_json, FerriteOnlineContext* out_context, FerriteOnlineResult* out_result)
{
    return detail::core_create_context(*this, role, settings_json, out_context, out_result);
}

void build_platform_table(DemonwarePlatform&, FerriteOnlinePlatformV1& t)
{
    std::memset(&t, 0, sizeof(t));
    t.struct_size = sizeof(t);
    t.version_major = FERRITE_ONLINE_CONTRACT_MAJOR;
    t.version_minor = FERRITE_ONLINE_CONTRACT_MINOR;
    t.name = "DEMONWARE";
    t.display_name = "Demonware";
    t.init_policy = FERRITE_ONLINE_INIT_LAZY;
    t.io_threading = FERRITE_ONLINE_IO_SERIALIZED_WITH_PUMP; // the ported socket router is single threaded (pumped)
    t.supported_roles = (1u << FERRITE_ONLINE_ROLE_CLIENT);  // join first: no dedicated-server role

    t.initialize = [](void* c, const FerriteOnlineHostV1* host, FerriteOnlineResult* r) -> uint32_t
    {
        try { return DP(c)->initialize(host, r); }
        catch (...) { set_result(r, FERRITE_ONLINE_PLATFORM_ERROR, "initialize threw"); return FERRITE_ONLINE_PLATFORM_ERROR; }
    };
    t.shutdown = [](void* c) { try { DP(c)->shutdown(); } catch (...) {} };
    t.create_context = [](void* c, uint32_t role, FerriteOnlineStr settings, FerriteOnlineContext* out, FerriteOnlineResult* r) -> uint32_t
    {
        try { return DP(c)->create_context(role, settings, out, r); }
        catch (...) { set_result(r, FERRITE_ONLINE_PLATFORM_ERROR, "create_context threw"); return FERRITE_ONLINE_PLATFORM_ERROR; }
    };
    detail::fill_service_tables(t); // destroy_context, pump, cancel, has_capability, get_limits, on_host_completion and the service tables
}
} // namespace online_demonware
