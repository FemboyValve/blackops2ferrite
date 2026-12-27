#include "population_reader.hpp"

#include "bd/lobby/lobby_error_code.hpp"
#include "bd/lobby/task_status.hpp"

#include <algorithm>

namespace online_demonware
{
bool PopulationReader::query(uint64_t request, const uint32_t* ids, uint32_t count, uint64_t now_us)
{
    if (!start_ || ids == nullptr || count == 0 || count > kMaxIds) return false;
    auto op = std::make_unique<Operation>();
    op->request = request;
    op->started_us = now_us;
    op->groups.resize(count);
    op->task = start_(ids, count, op->groups.data());
    if (!op->task) return false;
    operations_.push_back(std::move(op));
    return true;
}

bool PopulationReader::finished(Operation& op, uint64_t now_us, PopulationResult& out) const
{
    out = PopulationResult{};
    out.request = op.request;
    const bd::TaskStatus status = op.task->get_status();
    if (status == bd::TaskStatus::Pending)
    {
        if ((now_us - op.started_us) / 1000ull <= timeout_ms_) return false;
        op.task->cancel_task();
        out.outcome = PopulationOutcome::Timeout;
        out.message = "the population request timed out";
        return true;
    }
    const bd::LobbyErrorCode error = op.task->get_error_code();
    if (status == bd::TaskStatus::TimedOut)
    {
        out.outcome = PopulationOutcome::Timeout;
        out.message = "the population request timed out";
        return true;
    }
    if (status != bd::TaskStatus::Done || error != bd::LobbyErrorCode::NoError)
    {
        out.outcome = PopulationOutcome::Failed;
        out.platform_code = static_cast<int64_t>(error);
        out.message = bd::lobby_error_code_to_string(error);
        return true;
    }
    // Retail LiveGroups_GetGroupCountsComplete (live_groups_dw.cpp:109): one (groupID, groupCount) row per answered group.
    const uint32_t rows = std::min<uint32_t>(op.task->get_num_results(), static_cast<uint32_t>(op.groups.size()));
    out.rows.reserve(rows);
    for (uint32_t i = 0; i < rows; ++i) out.rows.push_back(PopulationRow{op.groups[i].m_groupID, op.groups[i].m_groupCount});
    out.outcome = PopulationOutcome::Ok;
    return true;
}

void PopulationReader::pump(uint64_t now_us, std::vector<PopulationResult>& done)
{
    for (auto it = operations_.begin(); it != operations_.end();)
    {
        PopulationResult result;
        if (finished(**it, now_us, result))
        {
            done.push_back(std::move(result));
            // A timed out task may still be listed by the task manager: keep its buffers until it has ended.
            if ((*it)->task->get_status() == bd::TaskStatus::Pending || (*it)->task->get_status() == bd::TaskStatus::Cancelled) orphans_.push_back(std::move(*it));
            it = operations_.erase(it);
        }
        else
            ++it;
    }
    orphans_.erase(std::remove_if(orphans_.begin(), orphans_.end(),
                       [](const std::unique_ptr<Operation>& op) { return op->task->get_status() != bd::TaskStatus::Pending && op->task->get_status() != bd::TaskStatus::Cancelled; }),
        orphans_.end());
}

void PopulationReader::cancel(uint64_t request)
{
    for (auto it = operations_.begin(); it != operations_.end(); ++it)
        if ((*it)->request == request)
        {
            (*it)->task->cancel_task();
            orphans_.push_back(std::move(*it));
            operations_.erase(it);
            return;
        }
}

void PopulationReader::shutdown()
{
    operations_.clear();
    orphans_.clear();
}
} // namespace online_demonware
