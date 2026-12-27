// DEMONWARE platform adapter, Storage (contract 1.2, FerriteOnlineStorageV1, read only): title files = bdStorage::getPublisherFile (0x0a, 7), user files =
// bdStorage::getFile (0x0a, 3) (owner 0 = the signed in account's own file, which is how the retail client reads mpstatsCompressed / zmstatsCompressed),
// title file listing = bdStorage::listAllPublisherFiles (0x0a, 6). All three are allowlisted READ tasks and are allowed in the dry run (they change
// nothing on the service). Writes (0x0a, 1) are not part of the service and stay refused by the dispatcher. The task handling is in storage_reader.cpp.
#include "platform_internal.hpp"

#include "bd/dw/dw_storage.hpp"
#include "storage_gate.hpp"

#include <algorithm>
#include <cstring>

namespace online_demonware
{
namespace detail
{
namespace
{
PlatformState& st(DemonwarePlatform& p) { return p.state(); }

StorageReader& reader(PlatformState& s)
{
    if (!s.storage)
    {
        s.storage = std::make_unique<StorageReader>(
            [](const std::string& name, bool user_file, uint64_t owner, bd::FileData* destination)
            { return bd::dw_get_file(0, name.c_str(), user_file, owner, destination); },
            [](const std::string& prefix, bd::FileInfo* destination, uint16_t max) { return bd::dw_list_publisher_files(0, prefix.c_str(), destination, max, 0); },
            s.settings.storage_max_file_bytes, s.settings.storage_timeout_ms);
    }
    return *s.storage;
}

// 1..128 printable ASCII bytes, no backslash, colon, wildcard, quote or angle bracket; '/' separates folders (the engine validates the same rules).
bool name_ok(const std::string& name)
{
    if (name.empty() || name.size() > FERRITE_ONLINE_MAX_STORAGE_NAME_BYTES) return false;
    for (const char ch : name)
    {
        const unsigned char c = static_cast<unsigned char>(ch);
        if (c < 0x21 || c > 0x7e || std::strchr("\\:*?\"<>|", ch) != nullptr) return false;
    }
    return name.front() != '/' && name.back() != '/' && name.find("//") == std::string::npos && name.find("..") == std::string::npos;
}

// A signed in lobby connection is required: the storage service is a lobby service of the connected account.
uint32_t ready(PlatformState& s, FerriteOnlineContext context, FerriteOnlineLocalUser user)
{
    return storage_gate(context, s.context, user, kLocalUserHandle, s.sign_in_state, s.phase == LoginPhase::Connected);
}

FerriteOnlineResult to_result(const StorageResult& r)
{
    switch (r.outcome)
    {
    case StorageOutcome::Ok: return make_result(FERRITE_ONLINE_OK);
    case StorageOutcome::NotFound: return make_result(FERRITE_ONLINE_NOT_FOUND, "no such file", r.platform_code);
    case StorageOutcome::TooLarge: return make_result(FERRITE_ONLINE_INVALID_ARGUMENT, "the file is larger than the storage limit");
    case StorageOutcome::Timeout: return make_result(FERRITE_ONLINE_TIMEOUT, "the storage request timed out", 0, true);
    case StorageOutcome::Failed:
    default: return make_result(FERRITE_ONLINE_PLATFORM_ERROR, r.message.c_str(), r.platform_code);
    }
}
} // namespace

uint32_t storage_read_title_file(DemonwarePlatform& p, FerriteOnlineRequestId request, FerriteOnlineContext context, FerriteOnlineLocalUser user, FerriteOnlineStr name)
{
    PlatformState& s = st(p);
    if (const uint32_t code = ready(s, context, user); code != FERRITE_ONLINE_OK) return code;
    const std::string text = to_string(name);
    if (!name_ok(text)) return FERRITE_ONLINE_INVALID_ARGUMENT;
    return reader(s).read(request, text, false, 0, s.now_us) ? FERRITE_ONLINE_PENDING : FERRITE_ONLINE_SERVICE_UNAVAILABLE;
}

uint32_t storage_read_user_file(DemonwarePlatform& p, FerriteOnlineRequestId request, FerriteOnlineContext context, FerriteOnlineLocalUser user,
    const FerriteOnlineUserId* owner, FerriteOnlineStr name)
{
    PlatformState& s = st(p);
    if (const uint32_t code = ready(s, context, user); code != FERRITE_ONLINE_OK) return code;
    const std::string text = to_string(name);
    if (!name_ok(text)) return FERRITE_ONLINE_INVALID_ARGUMENT;
    uint64_t owner_id = 0; // 0 = the signed in account's own file (what the retail client sends for its stats)
    if (owner != nullptr)
    {
        if (owner->platform != s.platform_index || owner->size != 8) return FERRITE_ONLINE_INVALID_ARGUMENT;
        for (int i = 7; i >= 0; --i) owner_id = (owner_id << 8) | owner->bytes[i]; // the account id, 8 bytes little endian (identity_user_id)
        // The engine names the signed in user as the owner of its own files; the retail client sends owner 0 for them (dwReadFileInternal ownerUID 0).
        if (owner_id == s.user_id_value) owner_id = 0;
    }
    return reader(s).read(request, text, true, owner_id, s.now_us) ? FERRITE_ONLINE_PENDING : FERRITE_ONLINE_SERVICE_UNAVAILABLE;
}

uint32_t storage_list_title_files(DemonwarePlatform& p, FerriteOnlineRequestId request, FerriteOnlineContext context, FerriteOnlineLocalUser user, FerriteOnlineStr prefix)
{
    PlatformState& s = st(p);
    if (const uint32_t code = ready(s, context, user); code != FERRITE_ONLINE_OK) return code;
    const std::string text = to_string(prefix);
    if (text.size() > FERRITE_ONLINE_MAX_STORAGE_NAME_BYTES) return FERRITE_ONLINE_INVALID_ARGUMENT;
    return reader(s).list(request, text, s.now_us) ? FERRITE_ONLINE_PENDING : FERRITE_ONLINE_SERVICE_UNAVAILABLE;
}

void storage_pump(DemonwarePlatform& p)
{
    PlatformState& s = st(p);
    if (!s.storage) return;
    std::vector<StorageResult> done;
    s.storage->pump(s.now_us, done);
    for (const StorageResult& r : done)
    {
        if (!r.is_list)
            s.log(FERRITE_ONLINE_LOG_INFO, "storage read finished: task status " + std::to_string(r.task_status) + ", lobby error " + std::to_string(r.task_error) +
                                               ", result rows " + std::to_string(r.num_results) + ", file data " + (r.file_received ? "received" : "absent") +
                                               ", wire size " + std::to_string(r.file_size));
        const FerriteOnlineResult result = to_result(r);
        if (r.outcome != StorageOutcome::Ok)
        {
            s.queue_completion(r.request, result);
            continue;
        }
        PayloadBuilder b;
        if (r.is_list)
        {
            const uint32_t head = b.reserve_struct<FerriteOnlineStorageListPayload>();
            const uint32_t array = b.reserve_array<FerriteOnlineStorageEntry>(static_cast<uint32_t>(r.entries.size()));
            for (uint32_t i = 0; i < r.entries.size(); ++i)
            {
                FerriteOnlineStorageEntry e{};
                e.name = b.add_string(r.entries[i].name);
                e.size = r.entries[i].size;
                e.modified_unix_time = r.entries[i].modified_unix_time;
                b.write_element(array, i, e);
            }
            FerriteOnlineStorageListPayload payload{};
            payload.entries = r.entries.empty() ? FerriteOnlineSpan{0, 0} : FerriteOnlineSpan{array, static_cast<uint32_t>(r.entries.size() * sizeof(FerriteOnlineStorageEntry))};
            payload.truncated = r.truncated ? 1u : 0u;
            b.write(head, payload);
        }
        else
        {
            const uint32_t head = b.reserve_struct<FerriteOnlineStorageFilePayload>();
            FerriteOnlineStorageFilePayload payload{};
            payload.data = b.add_bytes(r.data.data(), static_cast<uint32_t>(r.data.size()));
            b.write(head, payload);
        }
        s.queue_completion(r.request, result, &b);
    }
}

void storage_cancel(DemonwarePlatform& p, FerriteOnlineRequestId request)
{
    PlatformState& s = st(p);
    if (s.storage) s.storage->cancel(request); // the engine already completed the request as Cancelled
}

void storage_shutdown(DemonwarePlatform& p)
{
    PlatformState& s = st(p);
    if (s.storage) s.storage->shutdown();
}
} // namespace detail
} // namespace online_demonware
