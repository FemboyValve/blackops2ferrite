// Read-only Demonware population counts for the DEMONWARE platform's PopulationV1 service (contract 1.2): one bdGroup::getGroupCounts (service 0x1c, task 4, an
// allowlisted READ) per request. This part knows nothing of the engine ABI: it starts the task through a function the platform glue provides, polls it and turns a
// finished task into a PopulationResult. Recomp: Engine/src/Online/live_groups_dw.cpp (LiveGroups_GetCounts 007d7a10 / client t6zm 0084D400 starts the request,
// LiveGroups_GetGroupCountsComplete 007d79b0 reads the rows). The membership upload (bdGroup::setGroups, 0x1c / 1) is not reachable from here.
#pragma once

#include "bd/lobby/group_count.hpp"
#include "bd/lobby/remote_task.hpp"

#include <cstdint>
#include <functional>
#include <memory>
#include <string>
#include <vector>

namespace online_demonware
{
enum class PopulationOutcome
{
    Ok,
    Timeout,
    Failed, // any lobby error
};

struct PopulationRow
{
    uint32_t id = 0;
    uint32_t count = 0;
};

struct PopulationResult
{
    uint64_t request = 0;
    PopulationOutcome outcome = PopulationOutcome::Failed;
    int64_t platform_code = 0; // the lobby error code of a failed task
    std::string message;
    std::vector<PopulationRow> rows; // one per row the server answered, in the server's order
};

class PopulationReader
{
public:
    // Starts bdGroup::getGroupCounts for `ids` into destination[0 .. count); a null reference when the lobby is not connected or the dispatcher refused the pair.
    using StartCounts = std::function<bd::Reference<bd::RemoteTask>(const uint32_t* ids, uint32_t count, bd::GroupCount* destination)>;

    static constexpr uint32_t kMaxIds = 1024; // FERRITE_ONLINE_MAX_POPULATION_IDS, retail's groupIDs[1024]

    PopulationReader(StartCounts start, uint32_t timeout_ms) : start_(std::move(start)), timeout_ms_(timeout_ms) {}
    PopulationReader(const PopulationReader&) = delete;
    PopulationReader& operator=(const PopulationReader&) = delete;

    // false: the task did not start (the caller answers SERVICE_UNAVAILABLE) or the id count is 0 / above kMaxIds.
    bool query(uint64_t request, const uint32_t* ids, uint32_t count, uint64_t now_us);
    // Moves every finished operation to `done`.
    void pump(uint64_t now_us, std::vector<PopulationResult>& done);
    // The engine already completed the request; the task is told to stop and its buffers are kept until it ends.
    void cancel(uint64_t request);
    // Drops everything (the lobby was destroyed first, so no task writes into the buffers any more).
    void shutdown();
    [[nodiscard]] size_t pending() const { return operations_.size(); }
    [[nodiscard]] size_t orphans() const { return orphans_.size(); }

private:
    struct Operation
    {
        uint64_t request = 0;
        std::vector<bd::GroupCount> groups;
        bd::Reference<bd::RemoteTask> task;
        uint64_t started_us = 0;
    };
    bool finished(Operation& op, uint64_t now_us, PopulationResult& out) const;

    StartCounts start_;
    uint32_t timeout_ms_;
    std::vector<std::unique_ptr<Operation>> operations_;
    std::vector<std::unique_ptr<Operation>> orphans_;
};
} // namespace online_demonware
