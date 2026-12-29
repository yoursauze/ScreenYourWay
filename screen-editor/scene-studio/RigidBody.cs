using System.Windows.Media.Media3D;
using static System.Windows.Media.Media3D.Vector3D;

namespace JungleScreen.Scenes;

// Solver state is transient. Document transforms are drives, not a replacement for the
// attitude accumulated from impacts. Axes and angular velocity are in world coordinates.
internal sealed class BodyState(Part part)
{
    internal Vector3D Position, Velocity, Origin, AngularVelocity;
    internal double Angle, Radius, Weight;
    internal bool Started;
    internal Matrix3D Matrix;
    internal readonly Part Part = part;
    internal readonly HashSet<string> Driven = new();
    internal double Glow, ClipTime;
    internal Vector3D Half, Extent;
    internal Matrix3D Rotation;
    internal Matrix3D WorldRotation;
    internal Basis Axes;
    internal bool Round;
    internal readonly Dictionary<string,double> Current = new();
    internal double this[string key] => Current[key];
    internal readonly Dictionary<string,string> Ports = Catalog.Properties.Keys.ToDictionary(k => k, k => part.Id + "." + k);

    private Quaternion pose = Quaternion.Identity, command = Quaternion.Identity;
    private Vector3D drive, spin, inverse;
    internal (int Level, int Count, double Load) Support;
    internal Vector3D Shift, Twist; // split positional impulses, never fed into velocity
    internal Vector3D Motion => Velocity + drive;
    internal Vector3D Spin => AngularVelocity + spin;
    internal double SweepSpeed => Round ? 0 : Radius * Spin.Length;
    internal double MinHalf => Math.Min(Half.X, Math.Min(Half.Y, Half.Z));
    internal double HalfAt(int i) => i == 0 ? Half.X : i == 1 ? Half.Y : Half.Z;

    internal void Configure(double dt, bool simulate, bool playing)
    {
        Weight = Part.Body == "fixed" ? 0 : 1 / this["mass"];
        Half = new Vector3D(this["width"], this["height"], this["depth"]) * (.5 * this["size"]);
        Round = Part.Shape == "sphere" && Half.X == Half.Y && Half.X == Half.Z;
        Radius = Round ? Half.X : Half.Length;
        double xx = Half.X * Half.X, yy = Half.Y * Half.Y, zz = Half.Z * Half.Z;
        double k = (Round ? 5 : 3) * Weight;
        inverse = new(k / (yy + zz), k / (xx + zz), k / (xx + yy));

        // A live sensor refresh has no sweep time. Keep the last simulated command
        // so the next tick sends the full displacement through contact detection.
        if (Started && simulate && Part.Parent == null && playing && dt == 0)
        {
            drive = spin = default;
            Prepare();
            return;
        }

        Angle = (Angle + this["spin"] * dt) % 360;
        var q = new Quaternion(new(0, 1, 0), Angle) * new Quaternion(new(0, 0, 1), this["roll"])
            * new Quaternion(new(0, 1, 0), this["turn"]) * new Quaternion(new(1, 0, 0), this["tilt"]);
        var origin = new Vector3D(this["x"], this["y"], this["z"]);
        var previous = command;
        previous.Conjugate();
        var change = q * previous;
        if (!Started || !simulate || Part.Parent != null || dt == 0)
        {
            Position = !Started || Weight == 0 ? origin : Position + (origin - Origin);
            pose = !Started || Weight == 0 ? q : change * pose;
            drive = spin = default;
        }
        else
        {
            drive = (origin - Origin) / dt;
            // Shortest rotation across the +/-180 degree seam.
            var axis = new Vector3D(change.X, change.Y, change.Z);
            double s = axis.Length;
            spin = s < 1e-12 ? default :
                axis * (2 * Math.Atan2(s, Math.Abs(change.W)) * Math.CopySign(1, change.W) / (s * dt));
        }
        Origin = origin;
        command = q;
        Prepare();
    }

    // Sample both drives before changing either. Only relative approach can be
    // blocked, and a moving support must not consume the impulse it gives a rider.
    internal static void AbsorbDrive(BodyState a, BodyState? b, Vector3D axis, double impulse)
    {
        if (impulse <= 0) return;
        double fromA = -DotProduct(a.drive, axis);
        double fromB = b == null ? 0 : DotProduct(b.drive, axis);
        double closing = fromA + fromB;
        if (closing <= 0) return;
        a.StopDrive(axis, Math.Min(fromA, closing), impulse);
        b?.StopDrive(-axis, Math.Min(fromB, closing), impulse);
    }

    // Preserve this tick's solved motion when separating drive from free velocity.
    private void StopDrive(Vector3D axis, double approach, double impulse)
    {
        double blocked = Math.Min(approach, impulse * Weight);
        if (blocked <= 0) return;
        var stopped = axis * blocked;
        drive += stopped;
        Velocity -= stopped;
    }

    internal readonly struct Basis(Matrix3D m)
    {
        private readonly Vector3D x = new(m.M11, m.M12, m.M13);
        private readonly Vector3D y = new(m.M21, m.M22, m.M23);
        private readonly Vector3D z = new(m.M31, m.M32, m.M33);
        internal Vector3D this[int i] => i == 0 ? x : i == 1 ? y : z;
    }

    // Probe a sweep without changing the pose used by the rest of the scene.
    internal Basis AxesAt(double dt)
    {
        if (dt == 0 || Round || Spin.LengthSquared < 1e-24) return Axes;
        var m = Rotation;
        m.Rotate(new Quaternion(Spin, Spin.Length * dt * (180 / Math.PI)));
        return new(m);
    }

    internal void Prepare()
    {
        pose.Normalize();
        Rotation = Matrix3D.Identity;
        Rotation.Rotate(pose);
        Axes = new(Rotation);
        Extent = new(Project(new(1,0,0), Axes), Project(new(0,1,0), Axes), Project(new(0,0,1), Axes));
    }

    internal double Project(Vector3D n, in Basis axes) => Round ? Radius :
        Math.Abs(DotProduct(n, axes[0])) * Half.X + Math.Abs(DotProduct(n, axes[1])) * Half.Y +
        Math.Abs(DotProduct(n, axes[2])) * Half.Z;

    internal Vector3D InverseInertia(Vector3D torque) => Weight == 0 ? default : Round ? torque * inverse.X :
        Axes[0] * (DotProduct(torque, Axes[0]) * inverse.X) +
        Axes[1] * (DotProduct(torque, Axes[1]) * inverse.Y) +
        Axes[2] * (DotProduct(torque, Axes[2]) * inverse.Z);

    internal Vector3D PointVelocity(Vector3D arm) => Motion + CrossProduct(Spin, arm);

    internal void Impulse(Vector3D arm, Vector3D impulse)
    {
        Velocity += impulse * Weight;
        AngularVelocity += InverseInertia(CrossProduct(arm, impulse));
    }

    internal void Rotate(Vector3D radians)
    {
        double angle = radians.Length;
        if (angle < 1e-13) return;
        pose = new Quaternion(radians / angle, angle * (180 / Math.PI)) * pose;
        Prepare();
    }

    internal void Advance(double dt, bool last)
    {
        if (Weight == 0 && last)
        {
            Position = Origin;
            pose = command;
            if (spin.LengthSquared > 0) Prepare();
            return;
        }
        Position += Motion * dt;
        if (Spin.LengthSquared < 1e-24) return;
        if (Weight == 0 || Round || Half.X == Half.Y && Half.Y == Half.Z)
        {
            Rotate(Spin * dt);
            return;
        }

        // Midpoint integration for an asymmetric body. Hold world angular momentum
        // fixed while its principal axes move, including during free tumbling.
        var momentum = Axes[0] * (DotProduct(AngularVelocity, Axes[0]) / inverse.X) +
                       Axes[1] * (DotProduct(AngularVelocity, Axes[1]) / inverse.Y) +
                       Axes[2] * (DotProduct(AngularVelocity, Axes[2]) / inverse.Z);
        var start = pose;
        Rotate(Spin * (.5 * dt));
        var mid = InverseInertia(momentum) + spin;
        pose = start;
        Rotate(mid * dt);
        AngularVelocity = InverseInertia(momentum);
    }
}
