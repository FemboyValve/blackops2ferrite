// Which Steam app id this process runs as, decided once from the project settings and the launch arguments.
//
// Settings (plugin settings json):
//   "AppId": 480                                   the app id when "AppIds" is absent (a game with one app id).
//   "AppIds": {"multiplayer": 202990, ...}         one app id per product. A process runs ONE product, chosen by the launch argument.
//   "ProductArgument": "product"                   the launch argument that names the product (--product=<name> or --product <name>).
//   "ProductAliases": {"mp": "multiplayer", ...}   optional short names for a product.
// With "AppIds" present and no product argument the plugin does not initialise Steam at all: the game shows its product chooser
// first and starts again with the argument (Engine.RequestRelaunch). Steam is initialised once per process and never again.
//
// Header only and free of Steamworks, so tests/product_selection_tests.cpp builds and runs without the SDK.
#pragma once

#include <cctype>
#include <cstdint>
#include <cstdlib>
#include <string>
#include <string_view>
#include <vector>

namespace online_steam
{
enum class ProductState
{
    SingleAppId,    // no "AppIds": the "AppId" setting (default 480) applies, as before
    Chosen,         // a product was named and has an app id
    NoProduct,      // "AppIds" present, no product argument: Steam stays uninitialised
    UnknownProduct, // the product argument names nothing in "AppIds": Steam stays uninitialised
};

struct ProductSelection
{
    ProductState state = ProductState::SingleAppId;
    int64_t app_id = 480;
    std::string product; // the lower-case product name (Chosen, UnknownProduct)
    std::string message; // what to log
    bool enabled() const { return state == ProductState::SingleAppId || state == ProductState::Chosen; }
};

namespace product_detail
{
inline size_t find_value(std::string_view json, std::string_view key)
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

// The text of the flat object "key": { ... } (no nesting), braces excluded; false when absent or not an object.
inline bool find_object(std::string_view json, std::string_view key, std::string_view& out)
{
    const size_t p = find_value(json, key);
    if (p == std::string_view::npos || p >= json.size() || json[p] != '{') return false;
    const size_t end = json.find('}', p);
    if (end == std::string_view::npos) return false;
    out = json.substr(p + 1, end - p - 1);
    return true;
}

inline bool find_string(std::string_view json, std::string_view key, std::string& out)
{
    size_t p = find_value(json, key);
    if (p == std::string_view::npos || p >= json.size() || json[p] != '"') return false;
    const size_t end = json.find('"', p + 1);
    if (end == std::string_view::npos) return false;
    out.assign(json.substr(p + 1, end - p - 1));
    return true;
}

inline bool find_int(std::string_view json, std::string_view key, int64_t& out)
{
    size_t p = find_value(json, key);
    if (p == std::string_view::npos) return false;
    if (p < json.size() && json[p] == '"') ++p;
    const std::string tail(json.substr(p, 24));
    char* end = nullptr;
    const long long v = std::strtoll(tail.c_str(), &end, 10);
    if (end == tail.c_str()) return false;
    out = v;
    return true;
}

inline std::string lower(std::string_view text)
{
    std::string result(text);
    for (char& c : result) c = static_cast<char>(std::tolower(static_cast<unsigned char>(c)));
    return result;
}
} // namespace product_detail

// `args` are the process arguments without the program name.
inline ProductSelection select_product(std::string_view settings_json, const std::vector<std::string>& args)
{
    using namespace product_detail;
    ProductSelection selection;
    std::string_view app_ids;
    if (!find_object(settings_json, "AppIds", app_ids))
    {
        find_int(settings_json, "AppId", selection.app_id);
        selection.state = ProductState::SingleAppId;
        selection.message = "Steam app id " + std::to_string(selection.app_id) + " (no per-product app ids).";
        return selection;
    }
    std::string argument_name = "product";
    find_string(settings_json, "ProductArgument", argument_name);
    const std::string equals_form = "--" + argument_name + "=";
    const std::string bare_form = "--" + argument_name;
    std::string value;
    for (size_t i = 0; i < args.size(); ++i)
    {
        if (args[i].rfind(equals_form, 0) == 0) value = args[i].substr(equals_form.size());
        else if (args[i] == bare_form && i + 1 < args.size()) value = args[i + 1];
    }
    if (value.empty())
    {
        selection.state = ProductState::NoProduct;
        selection.app_id = 0;
        selection.message = "No --" + argument_name + " launch argument: Steam is not initialised (the game chooses its product, then starts again).";
        return selection;
    }
    std::string name = lower(value);
    std::string_view aliases;
    if (find_object(settings_json, "ProductAliases", aliases))
    {
        std::string target;
        if (find_string(aliases, name, target)) name = lower(target);
    }
    int64_t app_id = 0;
    if (!find_int(app_ids, name, app_id) || app_id <= 0)
    {
        selection.state = ProductState::UnknownProduct;
        selection.app_id = 0;
        selection.product = name;
        selection.message = "The product '" + name + "' has no app id in AppIds: Steam is not initialised.";
        return selection;
    }
    selection.state = ProductState::Chosen;
    selection.app_id = app_id;
    selection.product = name;
    selection.message = "Product '" + name + "' runs as Steam app id " + std::to_string(app_id) + ".";
    return selection;
}
} // namespace online_steam
