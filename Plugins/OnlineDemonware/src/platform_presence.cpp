// DEMONWARE platform adapter, PresenceContext (contract 1.2, FerriteOnlinePresenceContextV1): set_context = bdRichPresenceService::setInfo (0x44, 1), the ONE
// allowlisted Demonware write (owner decision 2026-12-04: "we port it as faithfully as possible", recomp commit 2cbd09a). It publishes only the presence bytes the
// game hands over; no stats, storage, party session, message or group data. The task handling is in presence_publisher.cpp.
#include "platform_internal.hpp"

#include "bd/dw/dw_rich_presence.hpp"
#include "storage_gate.hpp"

namespace online_demonware
{
namespace detail
{
namespace
{
PlatformState& st(DemonwarePlatform& p) { return p.state(); }

PresencePublisher& publisher(PlatformState& s)
{
    if (!s.presence)
        s.presence = std::make_unique<PresencePublisher>(
            [](const uint8_t* data, uint32_t size) { return bd::dw_set_rich_presence(0, data, size); }, s.settings.storage_timeout_ms);
    return *s.presence;
}
} // namespace

uint32_t presence_set_context(DemonwarePlatform& p, FerriteOnlineRequestId request, FerriteOnlineContext context, FerriteOnlineLocalUser user, FerriteOnlineBlob data)
{
    PlatformState& s = st(p);
    // The same gate as Storage: a signed in Demonware lobby is required, refused at once otherwise (retail publishes only with connection state 10).
    if (const uint32_t code = storage_gate(context, s.context, user, kLocalUserHandle, s.sign_in_state, s.phase == LoginPhase::Connected); code != FERRITE_ONLINE_OK) return code;
    if (data.data == nullptr || data.size == 0 || data.size > FERRITE_ONLINE_MAX_PRESENCE_CONTEXT_BYTES) return FERRITE_ONLINE_INVALID_ARGUMENT;
    // A dry run sends nothing beyond the sign-in and (with DryRunAllowSearch) the search: the presence write is refused like a join or a connect.
    if (s.settings.dry_run)
    {
        static bool logged = false;
        if (!logged) { logged = true; s.log(FERRITE_ONLINE_LOG_INFO, "dry run: the presence publish is refused (set DryRun to false to allow it)"); }
        return FERRITE_ONLINE_ACCESS_DENIED;
    }
    return publisher(s).publish(request, data.data, data.size, s.now_us) ? FERRITE_ONLINE_PENDING : FERRITE_ONLINE_SERVICE_UNAVAILABLE;
}

void presence_pump(DemonwarePlatform& p)
{
    PlatformState& s = st(p);
    if (!s.presence) return;
    std::vector<PresencePublishResult> done;
    s.presence->pump(s.now_us, done);
    for (const PresencePublishResult& r : done)
    {
        if (r.outcome != PresencePublishOutcome::Ok)
        {
            s.log(FERRITE_ONLINE_LOG_INFO, "presence publish failed: " + r.message + " (lobby error " + std::to_string(r.platform_code) + ")");
            s.queue_completion(r.request, make_result(r.outcome == PresencePublishOutcome::Timeout ? FERRITE_ONLINE_TIMEOUT : FERRITE_ONLINE_PLATFORM_ERROR, r.message.c_str(),
                                              r.platform_code, r.outcome == PresencePublishOutcome::Timeout));
            continue;
        }
        s.log(FERRITE_ONLINE_LOG_INFO, "presence publish finished");
        s.queue_completion(r.request, make_result(FERRITE_ONLINE_OK));
    }
}

void presence_cancel(DemonwarePlatform& p, FerriteOnlineRequestId request)
{
    PlatformState& s = st(p);
    if (s.presence) s.presence->cancel(request); // the engine already completed the request as Cancelled
}

void presence_shutdown(DemonwarePlatform& p)
{
    PlatformState& s = st(p);
    if (s.presence) s.presence->shutdown();
}
} // namespace detail
} // namespace online_demonware
