#include "common.hpp"

#include <cctype>
#include <cstdlib>

namespace online_steam
{
namespace
{
// Position just after the ':' following "key", or npos.
size_t find_value(std::string_view json, std::string_view key)
{
    const std::string needle = "\"" + std::string(key) + "\"";
    size_t at = 0;
    while ((at = json.find(needle, at)) != std::string_view::npos)
    {
        size_t p = at + needle.size();
        while (p < json.size() && std::isspace(static_cast<unsigned char>(json[p]))) ++p;
        if (p < json.size() && json[p] == ':')
        {
            ++p;
            while (p < json.size() && std::isspace(static_cast<unsigned char>(json[p]))) ++p;
            return p;
        }
        at += needle.size();
    }
    return std::string_view::npos;
}
} // namespace

bool json_find_int(std::string_view json, std::string_view key, int64_t& out)
{
    size_t p = find_value(json, key);
    if (p == std::string_view::npos) return false;
    if (p < json.size() && json[p] == '"') ++p; // tolerate a quoted number
    const std::string tail(json.substr(p, 24));
    char* end = nullptr;
    const long long v = std::strtoll(tail.c_str(), &end, 10);
    if (end == tail.c_str()) return false;
    out = v;
    return true;
}

bool json_find_bool(std::string_view json, std::string_view key, bool& out)
{
    const size_t p = find_value(json, key);
    if (p == std::string_view::npos) return false;
    if (json.substr(p, 4) == "true") { out = true; return true; }
    if (json.substr(p, 5) == "false") { out = false; return true; }
    return false;
}
} // namespace online_steam
