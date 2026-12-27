// DEMONWARE platform adapter, Population (contract 1.2, FerriteOnlinePopulationV1, read only): query_counts = bdGroup::getGroupCounts (0x1c, 4), an allowlisted READ
// task, allowed in the dry run (it changes nothing on the service). The membership upload (0x1c, 1) is not part of the service and stays refused by the dispatcher.
// The task handling is in population_reader.cpp.
#include "platform_internal.hpp"

#include "bd/dw/dw_group.hpp"
#include "storage_gate.hpp"

namespace online_demonware
{
namespace detail
{
namespace
{
PlatformState& st(DemonwarePlatform& p) { return p.state(); }

PopulationReader& reader(PlatformState& s)
{
    if (!s.population)
        s.population = std::make_unique<PopulationReader>(
            [](const uint32_t* ids, uint32_t count, bd::GroupCount* destination) { return bd::dw_get_group_counts(0, ids, count, destination); },
            s.settings.storage_timeout_ms);
    return *s.population;
}
} // namespace

uint32_t population_query_counts(DemonwarePlatform& p, FerriteOnlineRequestId request, FerriteOnlineContext context, FerriteOnlineLocalUser user, const uint32_t* ids,
    uint32_t count)
{
    PlatformState& s = st(p);
    // The same gate as Storage: a signed in Demonware lobby is required, refused at once otherwise.
    if (const uint32_t code = storage_gate(context, s.context, user, kLocalUserHandle, s.sign_in_state, s.phase == LoginPhase::Connected); code != FERRITE_ONLINE_OK) return code;
    if (ids == nullptr || count == 0 || count > FERRITE_ONLINE_MAX_POPULATION_IDS) return FERRITE_ONLINE_INVALID_ARGUMENT;
    return reader(s).query(request, ids, count, s.now_us) ? FERRITE_ONLINE_PENDING : FERRITE_ONLINE_SERVICE_UNAVAILABLE;
}

void population_pump(DemonwarePlatform& p)
{
    PlatformState& s = st(p);
    if (!s.population) return;
    std::vector<PopulationResult> done;
    s.population->pump(s.now_us, done);
    for (const PopulationResult& r : done)
    {
        if (r.outcome != PopulationOutcome::Ok)
        {
            s.log(FERRITE_ONLINE_LOG_INFO, "population read failed: " + r.message + " (lobby error " + std::to_string(r.platform_code) + ")");
            s.queue_completion(r.request, make_result(r.outcome == PopulationOutcome::Timeout ? FERRITE_ONLINE_TIMEOUT : FERRITE_ONLINE_PLATFORM_ERROR, r.message.c_str(),
                                              r.platform_code, r.outcome == PopulationOutcome::Timeout));
            continue;
        }
        s.log(FERRITE_ONLINE_LOG_INFO, "population read finished: " + std::to_string(r.rows.size()) + " group counts");
        PayloadBuilder b;
        const uint32_t head = b.reserve_struct<FerriteOnlinePopulationCountsPayload>();
        const uint32_t array = b.reserve_array<FerriteOnlinePopulationEntry>(static_cast<uint32_t>(r.rows.size()));
        for (uint32_t i = 0; i < r.rows.size(); ++i) b.write_element(array, i, FerriteOnlinePopulationEntry{r.rows[i].id, r.rows[i].count});
        FerriteOnlinePopulationCountsPayload payload{};
        payload.entries = r.rows.empty() ? FerriteOnlineSpan{0, 0} : FerriteOnlineSpan{array, static_cast<uint32_t>(r.rows.size() * sizeof(FerriteOnlinePopulationEntry))};
        b.write(head, payload);
        s.queue_completion(r.request, make_result(FERRITE_ONLINE_OK), &b);
    }
}

void population_cancel(DemonwarePlatform& p, FerriteOnlineRequestId request)
{
    PlatformState& s = st(p);
    if (s.population) s.population->cancel(request); // the engine already completed the request as Cancelled
}

void population_shutdown(DemonwarePlatform& p)
{
    PlatformState& s = st(p);
    if (s.population) s.population->shutdown();
}
} // namespace detail
} // namespace online_demonware
