// Which game product (multiplayer / zombies) this process runs, derived from the engine's launch argument exactly like the OnlineSteam plugin does
// (settings "ProductArgument", default "product": --product=<name> or --product <name>; the aliases mp -> multiplayer and zm -> zombies).
// Why it matters: the Steam app id of the ticket (OnlineSteam, one app id per product) and the product the Demonware side keys the account's user files on
// must be the same product; the product also selects the installed executable the keys are read from and the console details defaults.
// Precedence: the launch argument, else the plugin setting "Product", else multiplayer. Header only so tests/product_argument_tests.cpp builds alone.
#pragma once

#include <cctype>
#include <string>
#include <vector>

namespace online_demonware
{
struct ProductChoice
{
    bool zombies = false;
    bool from_argument = false; // true when the launch argument named the product
    bool recognised = true;     // false when a name was given (argument or setting) that is neither multiplayer nor zombies
    std::string name;           // the lower case name that was used ("multiplayer" when nothing was given)
};

inline std::string product_lower(std::string text)
{
    for (char& c : text) c = static_cast<char>(std::tolower(static_cast<unsigned char>(c)));
    return text;
}

// Maps a name (alias or full) to "multiplayer" / "zombies"; anything else is returned lower cased unchanged.
inline std::string product_canonical_name(const std::string& name)
{
    const std::string lower = product_lower(name);
    if (lower == "mp") return "multiplayer";
    if (lower == "zm") return "zombies";
    return lower;
}

// `argument_name` is the settings "ProductArgument" (empty = "product"); `setting_product` the settings "Product" (may be empty).
inline ProductChoice choose_product(const std::vector<std::string>& args, const std::string& argument_name, const std::string& setting_product)
{
    const std::string key = argument_name.empty() ? std::string("product") : argument_name;
    const std::string equals_form = "--" + key + "=";
    const std::string bare_form = "--" + key;
    std::string value;
    for (size_t i = 0; i < args.size(); ++i)
    {
        if (args[i].rfind(equals_form, 0) == 0) value = args[i].substr(equals_form.size());
        else if (args[i] == bare_form && i + 1 < args.size()) value = args[i + 1];
    }
    ProductChoice choice;
    choice.from_argument = !value.empty();
    choice.name = product_canonical_name(!value.empty() ? value : (!setting_product.empty() ? setting_product : std::string("multiplayer")));
    choice.zombies = choice.name == "zombies";
    choice.recognised = choice.name == "zombies" || choice.name == "multiplayer";
    return choice;
}

// The launch arguments of this process (UTF-8; implemented in product_argument.cpp).
std::vector<std::string> process_arguments();
} // namespace online_demonware
