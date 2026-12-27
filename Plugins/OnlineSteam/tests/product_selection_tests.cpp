// Standalone check of the product -> Steam app id decision (src/product_selection.hpp); no Steamworks SDK needed.
//   Windows: cl /nologo /std:c++20 /EHsc /I src tests\product_selection_tests.cpp && product_selection_tests.exe
//   POSIX:   c++ -std=c++20 -I src tests/product_selection_tests.cpp -o /tmp/product_selection_tests && /tmp/product_selection_tests
#include "product_selection.hpp"

#include <cstdio>

using namespace online_steam;

namespace
{
int failures = 0;
void check(bool condition, const char* label)
{
    if (condition) return;
    ++failures;
    std::printf("FAIL: %s\n", label);
}
const char* kSettings =
    R"({"AppIds": {"multiplayer": 202990, "zombies": 212910}, "ProductArgument": "product", "ProductAliases": {"mp": "multiplayer", "zm": "zombies"}, "RelayNetworkAccess": true})";
}

int main()
{
    const ProductSelection mp = select_product(kSettings, {"--project=BlackOps2CSharp.femproj", "--product=multiplayer"});
    check(mp.state == ProductState::Chosen && mp.app_id == 202990 && mp.enabled(), "multiplayer picks 202990");
    const ProductSelection zm = select_product(kSettings, {"--product=zombies", "--frames=10"});
    check(zm.state == ProductState::Chosen && zm.app_id == 212910, "zombies picks 212910");
    check(select_product(kSettings, {"--product", "Zombies"}).app_id == 212910, "the bare form and any case work");
    check(select_product(kSettings, {"--product=mp"}).app_id == 202990 && select_product(kSettings, {"--product=zm"}).app_id == 212910,
        "the aliases map to their products");
    check(select_product(kSettings, {"--product=multiplayer", "--product=zombies"}).app_id == 212910, "the last argument wins");

    const ProductSelection none = select_product(kSettings, {"--project=x.femproj", "--frames=5"});
    check(none.state == ProductState::NoProduct && !none.enabled() && none.app_id == 0, "no product argument: Steam is not initialised");
    const ProductSelection unknown = select_product(kSettings, {"--product=campaign"});
    check(unknown.state == ProductState::UnknownProduct && !unknown.enabled(), "an unknown product: Steam is not initialised");
    check(!select_product(kSettings, {"--product="}).enabled(), "an empty product is no product");
    check(!select_product(kSettings, {"--other=zombies"}).enabled(), "only the named argument counts");

    const ProductSelection legacy = select_product(R"({"AppId": 4242})", {});
    check(legacy.state == ProductState::SingleAppId && legacy.app_id == 4242 && legacy.enabled(), "without AppIds the AppId setting applies");
    check(select_product("{}", {}).app_id == 480, "without any setting the default is 480");
    check(select_product(R"({"AppIds": {"a": 1}, "ProductArgument": "mode"})", {"--mode=a"}).app_id == 1, "ProductArgument renames the argument");

    std::printf(failures == 0 ? "product_selection_tests: all passed\n" : "product_selection_tests: %d failed\n", failures);
    return failures == 0 ? 0 : 1;
}
