// Reference trace for the C# HksGc port: the same scenario as T6ContentTests hks-gc (HksGcCommand.cs), run on the
// reference C++ VM (hks_pc). Prints address-free accounting per GC step.
#include "hks_types.h"
#include <stdio.h>
#include <string.h>
#include <stdlib.h>

static char *s_base;
static int s_given;
extern "C" void *test_alloc(void *ud, void *ptr, unsigned int osize, unsigned int nsize)
{
    (void)ud; (void)ptr; (void)osize;
    if (nsize == 0) { s_given = 0; return 0; }
    if (s_given) return 0;
    s_given = 1;
    return s_base;
}

static int s_order[64];
static int s_norder;
static int gc_test_finalizer(lua_State *L)
{
    HksUserData *u = L->base[0].v.ud;
    s_order[s_norder++] = *(int *)((char *)u + 0x10);
    return 0;
}
static int gc_test_fn(lua_State *L) { (void)L; return 0; }

static HksUserData *newudata(lua_State *L, size_t size)
{
    global_State *g = L->l_G;
    size_t total = size + 0x10;
    HksUserData *u = (HksUserData *)hksM_alloc(L, total, 0x1b);
    u->gch = ((hks_u32)(total << 8) | 0x1b) * 4 | g->currentwhite;
    u->metatable = 0;
    u->env = hks_curenv(L);
    u->next = g->udataList;
    g->udataList = u;
    HksObject o; o.t = HKS_TUSERDATA; o.v.ud = u;
    *L->top = o; L->top++;
    if ((g->gc.state == 3 && g->gc.udataPrev != 0) || g->gc.state == 4) u->gch &= 0xfffffffeu;
    return u;
}

static HksString *S(lua_State *L, const char *s) { return hksS_newlstr(L, s, strlen(s)); }
static HksObject OT(HksTable *t) { HksObject o; o.t = HKS_TTABLE; o.v.tbl = t; return o; }
static HksObject OS(HksString *s) { HksObject o; o.t = HKS_TSTRING; o.v.str = s; return o; }
static HksObject ON(float n) { HksObject o; o.t = HKS_TNUMBER; o.v.number = n; return o; }
static void setg(lua_State *L, const char *name, HksObject v) { hksH_setstr(L->gt.v.tbl, L, S(L, name), &v); }

static hks_u32 s_total0;
static unsigned count_list(HksGCHeader *o) { unsigned n = 0; for (; o; o = o->next) ++n; return n; }
static unsigned count_udata(lua_State *L) { unsigned n = 0; for (HksUserData *u = L->l_G->udataList; u; u = u->next) ++n; return n; }
static unsigned count_table(HksTable *t)
{
    HksObject k, v; unsigned n = 0; k.t = 0; k.v.raw = 0;
    while (hksH_next(t, &k, &v)) ++n;
    return n;
}
static void trace(lua_State *L, const char *what, int r)
{
    global_State *g = L->l_G;
    HksGarbageCollector *gc = &g->gc;
    printf("%s r=%d state=%d debt=%d top=%d cap=%d nuse=%u dT=%d dThr=%d objs=%u sweep=%u udata=%u barrier=%d tlist=%d weak=%d est=%d fin=%d\n",
           what, r, gc->state, gc->debt, gc->grayTop, gc->grayCap, g->strt.nuse, (int)(g->totalbytes - s_total0),
           gc->threshold != 0 ? (int)(gc->threshold - s_total0) : 0, count_list(g->rootgc), count_list(g->sweepHead.next), count_udata(L),
           gc->barrierCount, gc->tableListCount, gc->weakCount, gc->estimate, s_norder);
}

int main()
{
    HksStateSettings settings;
    HksFixedHeapSettings fh;
    char name[64];
    s_base = (char *)malloc(0x600000);
    HksStateSettings_ctor(&settings);
    settings.gcPause = 100;
    settings.gcStepMul = 1000;
    settings.gcEmergencySize = 0x8000;
    settings.registrySizeArray = 0x20;
    settings.registrySizeHash = 0x2700;
    settings.globalsSizeHash = 0x200;
    settings.stringTableSize = 0x8000;
    HksFixedHeapSettings_ctor(&fh);
    fh.size = 0x600000;
    fh.alloc = test_alloc;
    void *heap = hks_fixedheapcreate(&fh);
    settings.allocUd = heap;
    settings.alloc = hks_fixedheapallocator;
    lua_State *L = hksi_lua_newstate(&settings);
    hks_lua_gc(L, 0, 0);
    s_total0 = L->l_G->totalbytes;
    hks_u32 heap0 = hks_fixedheap_bytesInUse(heap);
    trace(L, "newstate", 0);

    // Phase A (collector stopped): kept and garbage tables, strings, C closures.
    for (int i = 0; i < 300; ++i) {
        HksTable *t = hksH_new(L, 0, 2);
        *L->top = OT(t); L->top++;
        sprintf(name, "value-%d", i);
        HksObject v = OS(S(L, name));
        hksH_setstr(t, L, S(L, "name"), &v);
        if (i % 4 == 0) { sprintf(name, "keep%d", i); setg(L, name, OT(t)); }
        L->top--;
        sprintf(name, "garbage-%d", i);
        S(L, name);
        if (i % 5 == 0) {
            *L->top = ON((float)i); L->top++;
            hks_pushcclosure(L, gc_test_fn, 1, "(gc_test_fn)", 0);
            if (i % 10 == 0) { sprintf(name, "fn%d", i); setg(L, name, L->top[-1]); }
            L->top--;
        }
    }
    // Weak tables: keys "k" and values "v", half of the entries anchored elsewhere.
    HksTable *wk = hksH_new(L, 0, 0); setg(L, "weakk", OT(wk));
    HksTable *wv = hksH_new(L, 0, 0); setg(L, "weakv", OT(wv));
    HksTable *anchor = hksH_new(L, 0, 0); setg(L, "anchor", OT(anchor));
    {
        HksTable *mk = hksH_new(L, 0, 1); HksObject m = OS(S(L, "k")); hksH_setstr(mk, L, S(L, "__mode"), &m);
        HksTable *mv = hksH_new(L, 0, 1); HksObject n = OS(S(L, "v")); hksH_setstr(mv, L, S(L, "__mode"), &n);
        HksObject o = OT(wk), mt = OT(mk); hks_setmetatable(L, &o, &mt);
        o = OT(wv); mt = OT(mv); hks_setmetatable(L, &o, &mt);
    }
    for (int j = 0; j < 40; ++j) {
        HksTable *key = hksH_new(L, 0, 0);
        HksObject k = OT(key), num = ON((float)j);
        hksH_set(wk, L, &k, &num);
        hksH_setnum(wv, L, (float)(j + 1), &k);
        if (j % 2 == 0) hksH_setnum(anchor, L, (float)(j + 1), &k);
        sprintf(name, "wstr%d", j);
        HksObject s = OS(S(L, name));
        hksH_set(wk, L, &s, &num);   // string keys are never cleared
    }
    // Userdata with __gc, created in order 0..11; even ones anchored.
    HksTable *umt = hksH_new(L, 0, 1); setg(L, "umt", OT(umt));
    hks_pushcclosure(L, gc_test_finalizer, 0, "(gc_test_finalizer)", 0);
    hksH_setstr(umt, L, S(L, "__gc"), &L->top[-1]);
    L->top--;
    HksTable *uanchor = hksH_new(L, 0, 0); setg(L, "uanchor", OT(uanchor));
    for (int j = 0; j < 12; ++j) {
        HksUserData *u = newudata(L, 4);
        *(int *)((char *)u + 0x10) = j;
        HksObject mt = OT(umt);
        hks_setmetatable(L, &L->top[-1], &mt);
        if (j % 2 == 0) hksH_setnum(uanchor, L, (float)(j + 1), &L->top[-1]);
        L->top--;
    }
    trace(L, "built", 0);

    // Phase B: restart with a small step multiplier; mutate between steps (barriers, array growth back barriers).
    hks_lua_gc(L, 1, 0);
    hks_lua_gc(L, 7, 20);
    HksTable *grow = hksH_new(L, 0, 0); setg(L, "grow", OT(grow));
    int cycles = 0;
    for (int k = 0; k < 2000 && cycles < 3; ++k) {
        HksTable *t = hksH_new(L, 0, 0);
        HksObject o = OT(t);
        hksH_setnum(grow, L, (float)(k % 64 + 1), &o);
        sprintf(name, "step-%d", k);
        S(L, name);
        int r = hks_lua_gc(L, 5, 0);
        sprintf(name, "step %d", k);
        trace(L, name, r);
        if (r == 1) cycles++;
    }
    // Phase C: full collection, then verify the survivors.
    hks_lua_gc(L, 2, 0);
    trace(L, "collect", 0);
    hks_lua_gc(L, 2, 0);
    trace(L, "collect2", 0);
    printf("weakk entries %u, weakv entries %u, anchor %u\n", count_table(wk), count_table(wv), count_table(anchor));
    printf("finalizer order:");
    for (int i = 0; i < s_norder; ++i) printf(" %d", s_order[i]);
    printf("\n");
    int kept = 0;
    for (int i = 0; i < 300; i += 4) {
        sprintf(name, "keep%d", i);
        HksObject v = hksH_getstr(L->gt.v.tbl, HKS_TSTRING, S(L, name));
        if ((v.t & 0xf) == HKS_TTABLE) {
            HksObject s = hksH_getstr(v.v.tbl, HKS_TSTRING, S(L, "name"));
            char want[32]; sprintf(want, "value-%d", i);
            if ((s.t & 0xf) == HKS_TSTRING && strcmp(s.v.str->data, want) == 0) kept++;
        }
    }
    printf("kept tables intact %d/75, heap in use delta %d\n", kept, (int)(hks_fixedheap_bytesInUse(heap) - heap0));
    hksi_lua_close(L);
    printf("after close: finalizer order:");
    for (int i = 0; i < s_norder; ++i) printf(" %d", s_order[i]);
    printf("\nheap in use after close %u\n", hks_fixedheap_bytesInUse(heap));
    return 0;
}
