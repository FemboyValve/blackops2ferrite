using System.Numerics;

namespace T6.Game;

// Avoid.obj. Game-owned 2D reciprocal-velocity constraints, not engine collision steering.
internal sealed class T6Avoidance
{
    internal const byte Invalid = 0x61;
    internal const int Capacity = 96;
    internal sealed class Agent
    {
        internal Vector3 Position;
        internal float Radius, MaxSpeed, TimeHorizon = 2f;
        internal Vector2 Velocity, PreferredVelocity;
        internal int Priority = 1, Entity = 0x3ff, Flags;
    }
    internal readonly record struct Plane(Vector2 Point, Vector2 Direction);
    internal readonly Agent[] Agents = Enumerable.Range(0, Capacity).Select(_ => new Agent()).ToArray();
    internal int Count { get; private set; }

    internal void Reset()
    {
        Count = 0;
        foreach (Agent agent in Agents) agent.Entity = 0x3ff;
    }
    internal byte Allocate(bool enabled, int entity, Vector3 position, float radius, float maxSpeed, bool stubborn)
    {
        if (!enabled) return Invalid;
        for (byte i = 0; i < Capacity; ++i)
        {
            Agent agent = Agents[i];
            if (agent.Entity != 0x3ff) continue;
            ++Count;
            agent.Entity = entity;
            agent.Position = position;
            agent.Radius = radius; agent.MaxSpeed = maxSpeed; agent.TimeHorizon = 2f;
            agent.Priority = 1; agent.Flags = stubborn ? 1 : 0;
            agent.Velocity = agent.PreferredVelocity = default;
            return i;
        }
        return Invalid;
    }
    internal Agent? Get(int handle)
    {
        if (handle == Invalid) return null;
        if ((uint)handle >= Capacity) throw new ArgumentOutOfRangeException(nameof(handle));
        return Agents[handle].Entity == 0x3ff ? null : Agents[handle];
    }
    internal void Free(int handle)
    {
        if (Get(handle) is not Agent agent) return;
        --Count; agent.Entity = 0x3ff;
    }
    internal void Disable(int handle)
    {
        if (Get(handle) is Agent agent) agent.Flags |= 2;
    }
    internal void UpdateNoGoal(int handle, Vector3 position, Vector3 velocity)
    {
        if (Get(handle) is not Agent agent) return;
        agent.Position = position;
        agent.Velocity = agent.PreferredVelocity = new(velocity.X, velocity.Y);
        agent.Flags = (agent.Flags & ~2) | 1;
    }
    internal Agent[] GetNeighbors(Agent agent, int team, Func<int, int> entityTeam)
    {
        float speed = MathF.Sqrt(agent.PreferredVelocity.X * agent.PreferredVelocity.X + agent.PreferredVelocity.Y * agent.PreferredVelocity.Y);
        float distance = (speed + agent.MaxSpeed) * 0.5f * agent.TimeHorizon;
        var result = new List<Agent>(32);
        foreach (Agent neighbor in Agents)
        {
            if (neighbor == agent || neighbor.Entity == 0x3ff || (neighbor.Flags & 2) != 0) continue;
            if (team != 0x1fe && entityTeam(neighbor.Entity) != team) continue;
            float x = neighbor.Position.X - agent.Position.X, y = neighbor.Position.Y - agent.Position.Y;
            if (y * y + x * x < distance * distance && MathF.Abs(agent.Position.Z - neighbor.Position.Z) < 90f
                && agent.Priority <= neighbor.Priority && result.Count < 32) result.Add(neighbor);
        }
        return result.ToArray();
    }
    internal void UpdateGoal(int handle, Vector3 position, Vector3 velocity, ref Vector3 goal, ref float speed,
        int team, Func<int, int> entityTeam, Func<Agent, float, Plane[]> staticPlanes)
    {
        if (handle == Invalid) return; // The actual client has this guard at 0040181a.
        Agent agent = Get(handle) ?? throw new InvalidOperationException("Avoid_UpdateGoal on a freed avoidance handle");
        agent.Flags &= ~3;
        agent.Position = position;
        float x = goal.X - position.X, y = goal.Y - position.Y, distance = 0;
        float squared = x * x + y * y;
        if (squared > 1f)
        {
            distance = MathF.Sqrt(squared);
            float inverse = 1f / (distance > 0 ? distance : 1f);
            x *= inverse; y *= inverse;
        }
        agent.Velocity = new(velocity.X, velocity.Y);
        agent.PreferredVelocity = new(x * speed, y * speed);
        Agent[] neighbors = GetNeighbors(agent, team, entityTeam);
        UpdateOne(agent, neighbors, staticPlanes(agent, 1f / agent.TimeHorizon));
        x = agent.Velocity.X; y = agent.Velocity.Y;
        speed = MathF.Sqrt(x * x + y * y);
        float divisor = speed > 0 ? speed : 1f;
        if (speed > 0.01f) { goal.X = x * (1f / divisor) * distance + position.X; goal.Y = y * (1f / divisor) * distance + position.Y; }
        agent.Velocity = new(velocity.X, velocity.Y); // Source restores actual velocity after the solved goal is consumed.
    }

    internal static void UpdateOne(Agent agent, ReadOnlySpan<Agent> neighbors, ReadOnlySpan<Plane> staticPlanes)
    {
        if (neighbors.Length > 32 || staticPlanes.Length > 32) throw new ArgumentOutOfRangeException("source avoidance constraint admission");
        // Each source lane admits 32 constraints. Managed storage retains every admitted constraint;
        // it does not reproduce the recovered native local-array overrun when both lanes are full.
        var planes = new Plane[staticPlanes.Length + neighbors.Length];
        staticPlanes.CopyTo(planes);
        float inverseHorizon = 1f / agent.TimeHorizon;
        for (int i = 0; i < neighbors.Length; ++i)
        {
            Agent other = neighbors[i];
            float px = other.Position.X - agent.Position.X, py = other.Position.Y - agent.Position.Y;
            float distanceSquared = py * py + px * px, radius = other.Radius + agent.Radius;
            float radiusSquared = radius * radius;
            float vx = other.Velocity.X - agent.Velocity.X, vy = other.Velocity.Y - agent.Velocity.Y;
            float share = (other.Flags & 1) != 0 ? 1f : 0.5f;
            Vector2 direction, point;
            if (radiusSquared <= distanceSquared)
            {
                float wx = px * inverseHorizon + vx, wy = py * inverseHorizon + vy;
                float dot = px * wx + py * wy, wSquared = wx * wx + wy * wy;
                float correctionX, correctionY;
                if (dot < 0 || dot * dot <= wSquared * radiusSquared)
                {
                    float inverseDistance = 1f / distanceSquared;
                    float leg = MathF.Sqrt(distanceSquared - radiusSquared) * inverseDistance;
                    float projectedRadius = inverseDistance * radius;
                    if (px * -wy + py * wx < 0) leg = -leg;
                    float dy = projectedRadius * px + py * leg;
                    float dx = px * leg - py * projectedRadius;
                    float projection = vy * dy + vx * dx;
                    correctionX = projection * dx - vx; correctionY = projection * dy - vy;
                    direction = new(dx, dy);
                }
                else
                {
                    float length = MathF.Sqrt(wSquared), inverse = 1f / (length > 0 ? length : 1f);
                    float ny = inverse * wy, nx = inverse * wx;
                    direction = new(-ny, nx);
                    float correction = radius * inverseHorizon - length;
                    correctionX = correction * nx; correctionY = correction * ny;
                }
                point = new(agent.Velocity.X - correctionX * share, agent.Velocity.Y - correctionY * share);
            }
            else
            {
                float length = MathF.Sqrt(distanceSquared), inverse = 1f / (length > 0 ? length : 1f);
                direction = new(-(inverse * py), inverse * px);
                point = new(((vx - agent.Velocity.X) - agent.Velocity.X) * share + agent.Velocity.X,
                    ((vy - agent.Velocity.Y) - agent.Velocity.Y) * share + agent.Velocity.Y);
            }
            planes[staticPlanes.Length + i] = new(point, direction);
        }
        Solve(agent, planes);
    }

    internal static void Solve(Agent agent, ReadOnlySpan<Plane> planes)
    {
        float radiusSquared = agent.MaxSpeed * agent.MaxSpeed;
        agent.Velocity = agent.PreferredVelocity;
        if (radiusSquared < agent.PreferredVelocity.X * agent.PreferredVelocity.X + agent.PreferredVelocity.Y * agent.PreferredVelocity.Y)
        {
            float length = MathF.Sqrt(agent.Velocity.X * agent.Velocity.X + agent.Velocity.Y * agent.Velocity.Y);
            float inverse = 1f / (length > 0 ? length : 1f);
            agent.Velocity = new(agent.Velocity.X * inverse * agent.MaxSpeed, agent.Velocity.Y * inverse * agent.MaxSpeed);
        }
        for (int i = 0; i < planes.Length; ++i)
        {
            Plane plane = planes[i];
            float px = plane.Point.X, py = plane.Point.Y, nx = plane.Direction.X, ny = plane.Direction.Y;
            if (!(0 < nx * (py - agent.Velocity.Y) - ny * (px - agent.Velocity.X))) continue;
            float determinant = py * nx - px * ny;
            float discriminant = radiusSquared - determinant * determinant;
            if (discriminant < 0) return;
            float root = MathF.Sqrt(discriminant), projection = py * ny + px * nx;
            float low = -projection - root, high = root - projection;
            for (int j = 0; j < i; ++j)
            {
                Plane previous = planes[j];
                float denominator = nx * previous.Direction.Y - ny * previous.Direction.X;
                float numerator = previous.Direction.X * (py - previous.Point.Y) - previous.Direction.Y * (px - previous.Point.X);
                if (0.001f < MathF.Abs(denominator))
                {
                    float t = numerator / denominator;
                    if (denominator < 0) { if (low - t < 0) low = t; }
                    else if (t - high < 0) high = t;
                    if (high < low) return;
                }
                else if (numerator < 0) return;
            }
            float desired = (agent.PreferredVelocity.X - px) * nx + (agent.PreferredVelocity.Y - py) * ny;
            if (desired - high < 0) high = desired;
            if (low - desired < 0) low = high;
            agent.Velocity = new(low * nx + px, low * ny + py);
        }
    }

    internal static Vector3 ClosestPoint(Vector3 point, T6ClipMap.Brush brush, ReadOnlySpan<T6Walkability.Plane> sides)
    {
        float x = point.X < brush.Maxs.X ? point.X : brush.Maxs.X;
        float y = point.Y < brush.Maxs.Y ? point.Y : brush.Maxs.Y;
        float z = point.Z < brush.Maxs.Z ? point.Z : brush.Maxs.Z;
        x = brush.Mins.X < x ? x : brush.Mins.X;
        y = y <= brush.Mins.Y ? brush.Mins.Y : y;
        z = brush.Mins.Z < z ? z : brush.Mins.Z;
        foreach (var side in sides)
        {
            float distance = ((side.Normal.Y * y + side.Normal.X * x) + side.Normal.Z * z) - side.Distance;
            if (!(0 < distance)) continue;
            distance = -distance;
            x = side.Normal.X * distance + x;
            y = y + side.Normal.Y * distance;
            z = z + side.Normal.Z * distance;
        }
        return new(x, y, z);
    }
    internal static Plane[] StaticPlanes(T6CollisionMap map, Agent agent, float inverseHorizon)
    {
        Vector3 center = new(agent.Position.X, agent.Position.Y, agent.Position.Z + 30f);
        var visitor = new T6StaticVisitor(map);
        visitor.IntersectBox(center - new Vector3(100), center + new Vector3(100), 0x211);
        var planes = new List<Plane>(32);
        foreach (int index in visitor.Brushes)
        {
            if (planes.Count >= 32) break;
            Vector3 closest = ClosestPoint(center, map.Clip.Brushes[index], map.BrushSides[index]);
            if (StaticPlane(agent, closest, inverseHorizon) is Plane plane) planes.Add(plane);
        }
        return planes.ToArray();
    }
    internal static Plane? StaticPlane(Agent agent, Vector3 closest, float inverseHorizon)
    {
        Vector3 center = new(agent.Position.X, agent.Position.Y, agent.Position.Z + 30f);
        Vector3 delta = closest - center;
        float length = MathF.Sqrt(delta.X * delta.X + delta.Y * delta.Y + delta.Z * delta.Z);
        float inverse = 1f / (length > 0 ? length : 1f);
        float nx = inverse * delta.X, ny = inverse * delta.Y;
        if (!(MathF.Abs(inverse * delta.Z) < 0.1f)) return null;
        length = MathF.Sqrt(nx * nx + ny * ny);
        inverse = 1f / (length > 0 ? length : 1f);
        nx *= inverse; ny *= inverse;
        float px = (closest.X - agent.Position.X) * inverseHorizon, py = (closest.Y - agent.Position.Y) * inverseHorizon;
        float radius = agent.Radius * inverseHorizon;
        return new Plane(new(radius * nx + px, radius * ny + py), new(-ny, nx));
    }
}
