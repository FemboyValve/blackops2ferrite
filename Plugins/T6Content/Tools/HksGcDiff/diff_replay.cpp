// Differential replay for the C# HksGc port. T6ContentTests hks-gc trace --dump <dir> writes, for every GC
// operation, the LUI_Main heap bytes before (opNNNN.pre) and after (opNNNN.post) it. This program maps LUI_Main and
// the static string records at the SAME addresses in this x86 process, loads each pre-image, translates the t6mp /
// host function addresses the C# VM stores into this process's functions, runs the same operation on the reference
// C++ collector (hks_pc), translates back, and compares the heap byte for byte with the post-image.
#include "hks_types.h"
#include <windows.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <vector>
#include <string>

static const hks_u32 LUIMAIN = 0x2fa00000, LUIMAIN_SIZE = 0x600000;
static const hks_u32 STATIC_STRINGS = 0x0104f328, STATIC_STRINGS_END = 0x010506a0;

static int s_order[64];
static int s_norder;
static int gc_test_finalizer(lua_State *L)
{
    HksUserData *u = L->base[0].v.ud;
    s_order[s_norder++] = *(int *)((char *)u + 0x10);
    return 0;
}
static int gc_test_fn(lua_State *) { return 0; }
static void *test_alloc(void *, void *, size_t, size_t) { return 0; }
static hks_u32 no_grow(void *, hks_u32) { return 0; }
static void no_highwater(void *, hks_u32, hks_u32) {}
static void no_log(lua_State *, const char *, ...) {}

struct Map { hks_u32 from; void *to; };
static const Map s_map[] = {
    { 0x0058c620, (void *)hks_fixedheapallocator },
    { 0x009642a0, (void *)hksDefaultPanic },
    { 0x00909e90, 0 },   // per slot: log / high-water (resolved below)
    { 0x005da000, (void *)hks_luaWrapper_finalizeUserdata },
    { 0xf0000301, (void *)test_alloc },
    { 0xf0000302, (void *)gc_test_finalizer },
    { 0xf0000303, (void *)gc_test_fn },
    { 0x00968300, (void *)no_grow },
};

struct Patched { hks_u32 *slot; hks_u32 from; hks_u32 to; };
static std::vector<Patched> s_patched;

static void patch(hks_u32 *slot, void *emptyFor909e90)
{
    hks_u32 v = *slot;
    if (v == 0) return;
    for (const Map &m : s_map) {
        if (m.from == v) {
            void *to = m.to != 0 ? m.to : emptyFor909e90;
            s_patched.push_back({ slot, v, (hks_u32)(size_t)to });
            *slot = (hks_u32)(size_t)to;
            return;
        }
    }
    fprintf(stderr, "unmapped function address %08x at %p\n", v, (void *)slot);
    exit(3);
}

static void patch_closures(HksGCHeader *o)
{
    for (; o != 0; o = o->next) {
        if (((o->gch >> 2) & 0xff) == 3) {
            patch((hks_u32 *)((char *)o + 8), 0);
        }
    }
}

static std::vector<unsigned char> read_file(const std::string &path)
{
    std::vector<unsigned char> b;
    FILE *f = fopen(path.c_str(), "rb");
    if (!f) { fprintf(stderr, "cannot open %s\n", path.c_str()); exit(2); }
    fseek(f, 0, SEEK_END); long n = ftell(f); fseek(f, 0, SEEK_SET);
    b.resize(n);
    if (n) fread(b.data(), 1, n, f);
    fclose(f);
    return b;
}

int main(int argc, char **argv)
{
    if (argc < 2) { fprintf(stderr, "usage: diff_replay <dump dir>\n"); return 2; }
    std::string dir = argv[1];
    unsigned char *main = (unsigned char *)VirtualAlloc((void *)(size_t)LUIMAIN, LUIMAIN_SIZE, MEM_RESERVE | MEM_COMMIT, PAGE_READWRITE);
    hks_u32 ssPage = STATIC_STRINGS & ~0xffffu;
    unsigned char *ss = (unsigned char *)VirtualAlloc((void *)(size_t)ssPage, 0x20000, MEM_RESERVE | MEM_COMMIT, PAGE_READWRITE);
    if ((hks_u32)(size_t)main != LUIMAIN || (hks_u32)(size_t)ss != ssPage) {
        fprintf(stderr, "cannot map LUI_Main (%p) / static strings (%p) at the C# addresses\n", main, ss);
        return 2;
    }
    {
        std::vector<unsigned char> s = read_file(dir + "/static_strings.bin");
        memcpy((void *)(size_t)STATIC_STRINGS, s.data(), s.size());
    }
    FILE *ops = fopen((dir + "/ops.txt").c_str(), "r");
    char line[256];
    hks_u32 heap = 0, luimain = 0;
    fgets(line, sizeof line, ops);
    sscanf(line, "heap %x luimain %x", &heap, &luimain);
    int total = 0, bad = 0;
    while (fgets(line, sizeof line, ops)) {
        int index; char kind[32]; hks_u32 Laddr;
        if (sscanf(line, "%d %31s %x", &index, kind, &Laddr) != 3) continue;
        char name[64];
        sprintf(name, "/op%04d", index);
        std::vector<unsigned char> pre = read_file(dir + name + ".pre");
        std::vector<unsigned char> post = read_file(dir + name + ".post");
        memset(main, 0, LUIMAIN_SIZE);
        memcpy(main, pre.data(), pre.size());
        lua_State *L = (lua_State *)(size_t)Laddr;
        global_State *g = L->l_G;
        s_patched.clear();
        patch((hks_u32 *)&g->alloc, 0);
        patch((hks_u32 *)&g->panic, 0);
        patch((hks_u32 *)&g->logFn, (void *)no_log);
        patch((hks_u32 *)&g->outOfMemory, 0);
        patch((hks_u32 *)&g->gc.trigger, 0);
        patch((hks_u32 *)((char *)(size_t)heap + 0x1cc), 0);
        patch((hks_u32 *)((char *)(size_t)heap + 0x1e0), 0);
        patch((hks_u32 *)((char *)(size_t)heap + 0x1e8), (void *)no_highwater);
        patch_closures(g->rootgc);
        patch_closures(g->sweepHead.next);
        if (strcmp(kind, "step") == 0) {
            hks_lua_gc(L, 5, 0);
        } else if (strcmp(kind, "collect") == 0) {
            hks_lua_gc(L, 2, 0);
        } else if (strcmp(kind, "close") == 0) {
            hksi_lua_close(L);
        } else {
            fprintf(stderr, "unknown op %s\n", kind);
            return 2;
        }
        for (auto it = s_patched.rbegin(); it != s_patched.rend(); ++it) {
            if (*it->slot == it->to) *it->slot = it->from;
        }
        size_t n = LUIMAIN_SIZE;
        while (n > 0 && main[n - 1] == 0) --n;
        ++total;
        size_t cmp = n > post.size() ? n : post.size();
        size_t first = (size_t)-1, diffs = 0;
        for (size_t i = 0; i < cmp; ++i) {
            unsigned char a = i < n ? main[i] : 0, b = i < post.size() ? post[i] : 0;
            if (a != b) { if (first == (size_t)-1) first = i; ++diffs; }
        }
        if (diffs != 0) {
            ++bad;
            if (bad <= 10) {
                printf("op %d %s: %zu bytes differ, first at %08x (ref %02x, C# %02x)\n", index, kind, diffs,
                       (unsigned)(LUIMAIN + first), main[first], first < post.size() ? post[first] : 0);
            }
        }
    }
    printf("finalizer order:");
    for (int i = 0; i < s_norder; ++i) printf(" %d", s_order[i]);
    printf("\n%d operations replayed, %d differ\n", total, bad);
    return bad == 0 ? 0 : 1;
}
