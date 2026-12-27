using System.Numerics;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // A typed bridge to the actual synchronous server owners, not a configurable
    // candidate/geometry callback. Gent geometry is GGjkEntityGeometry (005284b0);
    // auxiliary query owners (client, dynamic, glass) remain refused.
    internal sealed class ServerGjkSource(T6ServerGame game) : T6GjkEntitySource
    {
        internal override bool IsSentientSource(T6GjkEntityInfo info) =>
            game.mem.U32(info.Entity + GL.gentity_t.sentient) != 0;                                 // 0058e5cd [ent + 15c]

        internal override int PassOwner(int number)
        {
            if (number == 0x3ff) return 0x3ff;
            if (number is < 0 or >= 0x400) throw Trap(0x0050c6f0, "GJK pass entity outside g_entities");
            int owner = game.mem.U16(T6GameMemory.Ent(number) + GE.r_ownerNum);
            return owner == 0 ? 0x3ff : owner - 1;
        }

        // Whole actual ZM0050c6f0. +154 is gclient*, +1a0 is ps.clientNum.
        // Neither is an actor pointer or a team number.
        internal override bool ShouldPass(T6GjkQueryInput input, uint entity)
        {
            int pass = input.PassEntityNum;
            if (pass != 0x3ff)
            {
                if (game.mem.I32(entity + GE.s_number) == pass) return true;
                int owner = game.mem.U16(entity + GE.r_ownerNum);
                if (owner != 0 && (owner - 1 == pass || owner - 1 == input.PassOwnerNum)) return true;
            }
            if ((game.mem.U32(entity + 8) & 0x1000000) != 0 || (game.mem.U8(entity + 4) & 1) != 0)
                return true;
            if (game.mem.I32(entity + 0xbc) != 0 && pass is >= 0 and < 18)
            {
                uint client = game.mem.U32(T6GameMemory.Ent(pass) + GL.gentity_t.client);
                if (client != 0)
                {
                    int clientNumber = game.mem.I32(client + 0x1a0);
                    if ((game.mem.U32(unchecked(entity + 0xbc + (uint)(clientNumber >> 5) * 4)) &
                        (1u << (clientNumber & 31))) != 0) return true;
                }
            }
            return false;
        }

        internal override void Validate(T6GjkEntityInfo info)
        {
            if (game.mem.U8(info.Entity + GE.r_inuse) == 0 ||
                game.mem.I32(info.Entity + GE.useCount) != info.UseCount ||
                game.mem.I32(info.Entity + GE.birthTime) != info.BirthTime)
                throw Trap(0x006c7700, "GJK entity retired or reused before cache epilog");
        }

        internal T6GjkEntityInfo Capture(uint entity) => game.Gjk_CaptureEntityInfo(entity);

        internal override void PreflightAuxiliary(T6GjkQueryInput input)
        {
            if (!input.IsServerThread)
                throw Trap(0x00468830, "GJK client entity query owner is not ported");
            if ((input.QueryFlags & 4) != 0)
                throw Trap(0x00468830, "GJK dynamic entity query owner is not ported");
        }

        // Before physics/cache publication: the frame's sv_movers (visited without the contents selection, GMoverInfo.cs)
        // and every entity in use the contents select.
        internal override void PreflightRegularDomain(T6GjkQueryInput input)
        {
            PreflightAuxiliary(input);
            PreflightMovers(input);
            for (int number = 0; number < game.level_num_entities; ++number)
            {
                uint entity = T6GameMemory.Ent(number);
                if (game.mem.U8(entity + GE.r_inuse) == 0) continue;
                if (
                    (game.mem.I32(entity + GE.r_contents) & input.Contents) == 0 || ShouldPass(input, entity)) continue;
                PreflightEntity(input, entity);
            }
        }

        void PreflightMovers(T6GjkQueryInput input)
        {
            for (int i = 0; i < game.SvMoversCount; ++i)
            {
                uint entity = T6GameMemory.Ent(game.SvMover(i));
                if (ShouldPass(input, entity)) continue;
                PreflightEntity(input, entity);
            }
        }

        // The candidate's create_gjk_geom (005284b0) branches are all ported but for the residual owners
        // Gjk_PreflightGeom refuses; a candidate the DObj filter drops never reaches them.
        void PreflightEntity(T6GjkQueryInput input, uint entity)
        {
            if (!game.Gjk_GentPassesDObjFilter(entity, input.Contents)) return;
            game.Gjk_PreflightGeom(entity);
        }

        internal override void Query(T6GjkQueryInput input, T6GjkQueryOutput output)
        {
            PreflightAuxiliary(input);
            var candidates = new List<int>();
            Vector3 lo = output.QueryAabbMin, hi = output.QueryAabbMax;
            using (T6Profile.Scope("gjk.query.area"))
                game.SV_AreaEntities([lo.X, lo.Y, lo.Z], [hi.X, hi.Y, hi.Z], input.Contents, candidates, 1024);
            using (T6Profile.Scope("gjk.query.preflight"))
            {
                PreflightMovers(input);
                foreach (int number in candidates)
                {
                    uint entity = T6GameMemory.Ent(number);
                    if (ShouldPass(input, entity)) continue;
                    PreflightEntity(input, entity);
                }
            }
            using var addScope = T6Profile.Scope("gjk.query.add");
            // 0046daf0: the area list gathered (0046db6c 005d5fe0); then sv_movers (0046db7e..0046dc05: sv_moversCount
            // 03401330, sv_movers 03400f30) and the area list (0046dc07..0046dc90), each through the pass filter (0050c6f0),
            // the DObj filter (006dea00 / 00543ed0 / 0056bd40) and gjk_query_output::add (006c7700).
            output.BeginGentQuery();
            for (int i = 0; i < game.SvMoversCount; ++i)
            {
                uint entity = T6GameMemory.Ent(game.SvMover(i));
                if (ShouldPass(input, entity) || !game.Gjk_GentPassesDObjFilter(entity, input.Contents)) continue;
                game.Gjk_AddGent(input, entity, output);
            }
            foreach (int number in candidates)
            {
                uint entity = T6GameMemory.Ent(number);
                if (ShouldPass(input, entity) || !game.Gjk_GentPassesDObjFilter(entity, input.Contents)) continue;
                game.Gjk_AddGent(input, entity, output);
            }
            game.Gjk_QueryGlasses(input, output);                                                // 0046891d 006d30a0
        }
    }

    ServerGjkSource? serverGjkSource;
    internal ServerGjkSource ServerCollisionSource => serverGjkSource ??= new(this);
}
