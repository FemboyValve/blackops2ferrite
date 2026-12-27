// Standalone checks of src/product_argument.hpp (product choice from the launch argument). Build with run_tests.ps1 -Test product_argument.
#include "product_argument.hpp"

#include <cstdio>

using namespace online_demonware;

namespace
{
int failures = 0;
void check(bool condition, const char* label)
{
    if (condition) return;
    ++failures;
    std::printf("FAIL: %s\n", label);
}
} // namespace

int main()
{
    ProductChoice c = choose_product({"game.exe", "--product=zombies"}, "", "");
    check(c.zombies && c.from_argument && c.recognised && c.name == "zombies", "--product=zombies");
    c = choose_product({"game.exe", "--product", "zm"}, "", "");
    check(c.zombies && c.from_argument && c.name == "zombies", "--product zm (bare form + alias)");
    c = choose_product({"game.exe", "--product=MP"}, "", "zombies");
    check(!c.zombies && c.from_argument && c.name == "multiplayer", "the launch argument beats the plugin setting, case insensitive");
    c = choose_product({"game.exe"}, "", "Zombies");
    check(c.zombies && !c.from_argument, "the setting is the fallback");
    c = choose_product({"game.exe"}, "", "");
    check(!c.zombies && !c.from_argument && c.name == "multiplayer" && c.recognised, "default is multiplayer");
    c = choose_product({"game.exe", "--mode=zm"}, "mode", "");
    check(c.zombies && c.from_argument, "a custom ProductArgument name");
    c = choose_product({"game.exe", "--product=campaign"}, "", "");
    check(!c.zombies && !c.recognised && c.name == "campaign", "an unknown product is flagged");
    c = choose_product({"game.exe", "--product"}, "", "");
    check(!c.from_argument, "a bare --product without a value names nothing");
    if (failures == 0) std::printf("product_argument_tests: all checks passed\n");
    return failures == 0 ? 0 : 1;
}
