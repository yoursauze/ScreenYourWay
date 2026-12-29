using System.Runtime.InteropServices;
using System.Windows.Media.Media3D;
using static System.Windows.Media.Media3D.Vector3D;

namespace JungleScreen.Scenes;

internal sealed class PhysicsSolver
{
    private readonly List<Contact> contacts = new(64);
    private const double Density = 13; // mass units per cubic scene unit
    private const int MaxSegments = 32;

    internal void Step(BodyState[] bodies, World world, double time, double h)
    {
        double g = world["gravity"], wind = world["wind"], damping = Math.Exp(-.24 * h);
        foreach (var b in bodies)
        {
            if (b.Weight == 0) continue;
            b.Velocity.X += (wind - b.Velocity.X) * (1 - Math.Exp(-b["drag"] * b.Weight * h));
            b.Velocity.Y -= g * h;
            if (world.Ocean && b.Part.Body == "float") Water(b, world, time, h);
            b.Velocity *= damping;
            b.AngularVelocity *= damping;
        }

        // Resolve existing support before drift, then split the drift at possible impacts.
        // In pathological collision chains stop at the last safe position.
        Resolve(bodies, g * h * damping);
        double remaining = h;
        for (int i = 0; i < MaxSegments && remaining > 1e-12; i++)
        {
            double dt = Contacts.SafeInterval(bodies, remaining, h / (MaxSegments - 8));
            remaining -= dt;
            foreach (var b in bodies)
                if (b.Part.Parent == null) b.Advance(dt, remaining <= 1e-12);
            Resolve(bodies);
        }
    }

    internal void Add(BodyState a, BodyState? b, Vector3D normal, Vector3D point, double depth) =>
        contacts.Add(new Contact(a, b, normal, point, depth));

    private void Resolve(BodyState[] bodies, double fallSpeed = 0)
    {
        contacts.Clear();
        Contacts.Collect(bodies, this);
        var patch = CollectionsMarshal.AsSpan(contacts);
        if (!patch.IsEmpty)
        {
            if (fallSpeed > 0) Contact.SeedStacks(patch, fallSpeed);
            for (int pass = 0; pass < 48; pass++)
            {
                double change = 0;
                foreach (ref var c in patch) change = Math.Max(change, c.Solve());
                if (change < 1e-10) break;
            }
            foreach (ref var c in patch) c.AbsorbDrive();
            contacts.Clear();
        }
        foreach (var b in bodies)
        {
            if (b.Weight == 0) continue;
            b.Support = default;
            b.Position += b.Shift;
            b.Rotate(b.Twist / Math.Max(1, b.Twist.Length / .2));
            b.Shift = b.Twist = default;
            // Last-resort containment also handles a resize beyond the stage width.
            double x = Math.Max(0, 5 - b.Extent.X), z = Math.Max(0, 4 - b.Extent.Z);
            b.Position.X = Math.Clamp(b.Position.X, -x, x);
            b.Position.Y = Math.Clamp(b.Position.Y, Math.Min(3, b.Extent.Y - 2.5), 3);
            b.Position.Z = Math.Clamp(b.Position.Z, -z, z);
        }
    }

    // Sequential impulses. Restitution uses the incoming speed only once. The normal
    // impulse stays unilateral and the two friction components share one Coulomb bound.
    private struct Contact
    {
        private readonly BodyState a;
        private readonly BodyState? b;
        private readonly Vector3D ra, rb, n, u, v;
        private readonly double target, correction, mass, friction, uu, uv, vv;
        private double normal, tx, ty, push;

        internal Contact(BodyState a, BodyState? b, Vector3D n, Vector3D point, double depth)
        {
            this.a = a;
            this.b = b;
            this.n = n;
            ra = point - a.Position;
            rb = b == null ? default : point - b.Position;
            correction = Math.Max(0, depth - 5e-7) * .9;
            friction = b == null ? a["friction"] : Math.Sqrt(a["friction"] * b["friction"]);
            u = CrossProduct(n, Math.Abs(n.X) < .8 ? new(1,0,0) : new(0,1,0));
            u = u / u.Length;
            v = CrossProduct(n, u);
            double closing = -DotProduct(Relative(), n);
            target = closing > .3 ? closing * (b == null ? a["bounce"] : Math.Min(a["bounce"], b["bounce"])) : 0;
            mass = 1 / DotProduct(n, Response(n));
            var du = Response(u);
            double x = DotProduct(u, du), y = DotProduct(v, Response(v)), xy = DotProduct(v, du);
            double det = x * y - xy * xy;
            uu = y / det;
            uv = -xy / det;
            vv = x / det;
        }

        private readonly Vector3D Relative() => a.PointVelocity(ra) - (b?.PointVelocity(rb) ?? default);

        private readonly Vector3D Response(Vector3D j)
        {
            var r = j * (a.Weight + (b?.Weight ?? 0)) + CrossProduct(a.InverseInertia(CrossProduct(ra, j)), ra);
            if (b != null) r += CrossProduct(b.InverseInertia(CrossProduct(rb, j)), rb);
            return r;
        }

        private readonly void Apply(Vector3D impulse)
        {
            if (a.Weight != 0) a.Impulse(ra, impulse);
            if (b != null && b.Weight != 0) b.Impulse(rb, -impulse);
        }

        // Level zero is airborne, one is the floor or a fixed support.
        private readonly BodyState? Upper => n.Y == 1 ? a : n.Y == -1 ? b : null;
        private readonly BodyState? Lower => n.Y > 0 ? b : a;
        private readonly int BaseLevel => Lower is { Weight: > 0 } below ? below.Support.Level : 1;

        internal static void SeedStacks(Span<Contact> patch, double fallSpeed)
        {
            // Grow grounded layers independently of the order of bodies in the scene.
            int level = 1;
            for (;; level++)
            {
                bool found = false;
                foreach (ref var c in patch)
                {
                    if (c.Upper is not { Weight: > 0 } top || c.BaseLevel != level ||
                        top.Support.Level != 0 && top.Support.Level != level + 1) continue;
                    top.Support.Level = level + 1;
                    top.Support.Count++;
                    found = true;
                }
                if (!found) break;
            }
            // Pass each body's own and inherited impulse down once. Solve may
            // still redistribute or remove the seed at any unilateral contact.
            for (; level > 1; level--)
            foreach (ref var c in patch)
            {
                if (c.Upper is not { } top || top.Support.Level != level || c.BaseLevel != level - 1) continue;
                c.normal = (fallSpeed / top.Weight + top.Support.Load) / top.Support.Count;
                if (c.Lower is { Weight: > 0 } below) below.Support.Load += c.normal;
                c.Apply(c.n * c.normal);
            }
        }

        internal readonly void AbsorbDrive()
        {
            BodyState.AbsorbDrive(a, b, n, normal);
            double tangent = Math.Sqrt(tx * tx + ty * ty);
            if (tangent <= 1e-12) return;
            BodyState.AbsorbDrive(a, b, (tx * u + ty * v) / tangent, tangent);
        }

        internal double Solve()
        {
            double next = Math.Max(0, normal + (target - DotProduct(Relative(), n)) * mass);
            double change = Math.Abs(next - normal);
            if (next != normal) Apply(n * (next - normal));
            normal = next;
            if (friction > 0 && (normal > 0 || tx != 0 || ty != 0))
            {
                var velocity = Relative();
                double x = DotProduct(velocity, u), y = DotProduct(velocity, v);
                double fx = tx - uu * x - uv * y, fy = ty - uv * x - vv * y;
                double length = Math.Sqrt(fx * fx + fy * fy);
                if (length > friction * normal)
                {
                    double scale = friction * normal / length;
                    fx *= scale;
                    fy *= scale;
                }
                Apply(u * (fx - tx) + v * (fy - ty));
                change += Math.Abs(fx - tx) + Math.Abs(fy - ty);
                tx = fx;
                ty = fy;
            }

            // Solve penetration separately. Feeding this displacement back into velocity
            // would make a stack bounce even with zero restitution.
            var shift = a.Shift + CrossProduct(a.Twist, ra);
            if (b != null) shift -= b.Shift + CrossProduct(b.Twist, rb);
            double delta = Math.Max(-push, (correction - DotProduct(shift, n)) * mass);
            if (delta != 0)
            {
                push += delta;
                var j = n * delta;
                a.Shift += j * a.Weight;
                a.Twist += a.InverseInertia(CrossProduct(ra, j));
                if (b != null)
                {
                    b.Shift -= j * b.Weight;
                    b.Twist -= b.InverseInertia(CrossProduct(rb, j));
                }
            }
            return change + Math.Abs(delta);
        }
    }

    // Quadrature columns share the actual volume of the collision shape. Each has
    // its own waterline, vertical impulse and moment about the centre of mass.
    private struct Column(Vector3D arm, double half, double area, double level)
    {
        internal Vector3D Arm = arm;
        internal readonly double Half = half, Area = area;
        internal double Lift, Drag, Impulse, Mass;
        internal readonly double Wet(double y) => Math.Clamp(level - y + Half, 0, 2 * Half);
    }

    private static int Columns(BodyState b, World world, double time, Span<Column> columns, out Vector3D slope)
    {
        int i = 0;
        for (int j = 1; j < 3; j++)
            if (Math.Abs(b.Axes[j].Y) > Math.Abs(b.Axes[i].Y)) i = j;
        int u = (i + 1) % 3, v = (i + 2) % 3;
        var x = b.Round ? new Vector3D(b.Radius, 0, 0) : b.Axes[u] * b.HalfAt(u);
        var z = b.Round ? new Vector3D(0, 0, b.Radius) : b.Axes[v] * b.HalfAt(v);
        double height = b.HalfAt(i) * Math.Abs(b.Axes[i].Y);
        slope = b.Round ? new(0, 1, 0) : b.Axes[i] / b.Axes[i].Y;
        // On [-1,1] the four equal-weight box samples must integrate x² exactly
        // for the first moment of a sloping waterline: mean(1,9) / 15 = 1/3.
        double spacing = b.Round ? .25 : 1 / Math.Sqrt(15);
        double volume = b.Round ? 4 * Math.PI / 3 * Math.Pow(b.Radius, 3) : 8 * b.Half.X * b.Half.Y * b.Half.Z;
        // The circular grid has four central and eight outer chords.
        double area = volume / (b.Round ? 2 * b.Radius * (4 * Math.Sqrt(.875) + 8 * Math.Sqrt(.375)) : 32 * height);
        int count = 0;
        for (int a = -3; a <= 3; a += 2)
        for (int c = -3; c <= 3; c += 2)
        {
            double radius2 = (a * a + c * c) / 16d;
            if (b.Round && radius2 > 1) continue;
            var arm = (a * x + c * z) * spacing;
            double half = b.Round ? b.Radius * Math.Sqrt(1 - radius2) : height;
            double water = world.Surface(b.Position.X + arm.X, b.Position.Z + arm.Z, time);
            columns[count++] = new(arm, half, area, water - arm.Y);
        }
        return count;
    }

    internal static void PlaceInWater(BodyState b, World world, double time)
    {
        Span<Column> columns = stackalloc Column[16];
        columns = columns[..Columns(b, world, time, columns, out _)];
        double surface = world.Surface(b.Position.X, b.Position.Z, time);
        double low = surface - b.Extent.Y - 1.2, high = surface + b.Extent.Y + 1.2;
        double capacity = 0;
        foreach (var c in columns) capacity += 2 * c.Half * c.Area * Density;
        if (capacity * b.Weight <= 1)
        {
            b.Position.Y = surface;
            return;
        }
        for (int step = 0; step < 32; step++)
        {
            double mid = .5 * (low + high), displaced = 0;
            foreach (var c in columns) displaced += c.Wet(mid) * c.Area * Density;
            if (displaced * b.Weight > 1) low = mid;
            else high = mid;
        }
        b.Position.Y = .5 * (low + high);
    }

    private static void Water(BodyState b, World world, double time, double h)
    {
        Span<Column> columns = stackalloc Column[16];
        columns = columns[..Columns(b, world, time, columns, out var slope)];
        double immersed = 0, gravity = world["gravity"];
        foreach (ref var c in columns)
        {
            double wet = c.Wet(b.Position.Y);
            if (wet <= 0) continue;
            // The centre of the submerged segment moves along the tilted column.
            c.Arm += slope * (.5 * wet - c.Half);
            double k = Density * c.Area * gravity;
            immersed += wet / (2 * c.Half * columns.Length);
            c.Lift = h * k * wet;
            c.Drag = h * (1.6 * Math.Sqrt(k / (b.Weight * columns.Length)) + h * k) * Math.Min(1, wet * 4 / c.Half);
            var lever = new Vector3D(-c.Arm.Z, 0, c.Arm.X);
            c.Mass = 1 / (1 + c.Drag * (b.Weight + DotProduct(lever, b.InverseInertia(lever))));
        }
        if (immersed == 0) return;
        // Implicit damping at the moving points keeps small, light floats stable.
        for (int pass = 0; pass < 6; pass++)
        foreach (ref var c in columns)
        {
            if (c.Mass == 0) continue;
            double delta = (c.Lift - c.Impulse - c.Drag * b.PointVelocity(c.Arm).Y) * c.Mass;
            b.Impulse(c.Arm, new(0, delta, 0));
            c.Impulse += delta;
        }
        double drag = Math.Exp(-h * immersed);
        b.Velocity.X *= drag;
        b.Velocity.Z *= drag;
        b.AngularVelocity *= drag;
    }
}
