// Demonware rich presence publishing for the DEMONWARE platform's PresenceContextV1 service (contract 1.2): one bdRichPresenceService::setInfo (service 0x44,
// task 1, the ONE allowlisted write, owner decision 2026-12-04) per request. This part knows nothing of the engine ABI: it starts the task through a function the
// platform glue provides, polls it and turns a finished task into a PresencePublishResult. Recomp: commit 2cbd09a (Game/Client/src/PC/cl_party_pc/cl_live_frame.cpp
// CL_dwSetRichPresence_desc, retail 005a1850); the task completes against Demonware in about 200 ms.
#pragma once

#include "bd/lobby/remote_task.hpp"

#include <cstdint>
#include <functional>
#include <memory>
#include <string>
#include <vector>

namespace online_demonware
{
enum class PresencePublishOutcome
{
    Ok,
    Timeout,
    Failed, // any lobby error
};

struct PresencePublishResult
{
    uint64_t request = 0;
    PresencePublishOutcome outcome = PresencePublishOutcome::Failed;
    int64_t platform_code = 0; // the lobby error code of a failed task
    std::string message;
};

class PresencePublisher
{
public:
    // Starts bdRichPresenceService::setInfo for the bytes; a null reference when the lobby is not connected or the dispatcher refused the pair.
    using StartSetInfo = std::function<bd::Reference<bd::RemoteTask>(const uint8_t* data, uint32_t size)>;

    static constexpr uint32_t kMaxBytes = 1024; // FERRITE_ONLINE_MAX_PRESENCE_CONTEXT_BYTES

    PresencePublisher(StartSetInfo start, uint32_t timeout_ms) : start_(std::move(start)), timeout_ms_(timeout_ms) {}
    PresencePublisher(const PresencePublisher&) = delete;
    PresencePublisher& operator=(const PresencePublisher&) = delete;

    // false: the task did not start (the caller answers SERVICE_UNAVAILABLE) or the size is 0 / above kMaxBytes.
    bool publish(uint64_t request, const uint8_t* data, uint32_t size, uint64_t now_us);
    // Moves every finished operation to `done`.
    void pump(uint64_t now_us, std::vector<PresencePublishResult>& done);
    // The engine already completed the request; the task is told to stop.
    void cancel(uint64_t request);
    void shutdown();
    [[nodiscard]] size_t pending() const { return operations_.size(); }

private:
    struct Operation
    {
        uint64_t request = 0;
        bd::Reference<bd::RemoteTask> task;
        uint64_t started_us = 0;
    };
    bool finished(Operation& op, uint64_t now_us, PresencePublishResult& out) const;

    StartSetInfo start_;
    uint32_t timeout_ms_;
    std::vector<std::unique_ptr<Operation>> operations_;
};
} // namespace online_demonware
