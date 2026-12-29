using System.Windows.Media.Media3D;

namespace JungleScreen.Scenes;

internal static partial class Checks
{
    private static void PhysicsTests()
    {
        var sample = new Dictionary<string, double?> { ["cpu.load"] = 50 };
        var space = new World { Values = new() { ["gravity"] = 0 } };

        static Part Body(string id, string shape = "box", string mode = "free",
            double x = 0, double y = 0, double size = 1, double mass = 1, double friction = 0, double bounce = 0) =>
            new(id, shape, id, "#FFFFFF") { Body = mode, Values = new()
            {
                ["x"] = x, ["y"] = y, ["size"] = size, ["mass"] = mass,
                ["friction"] = friction, ["bounce"] = bounce, ["drag"] = 0
            } };

        Dynamics Start(Scene scene)
        {
            scene.Validate();
            var d = new Dynamics();
            d.Reset(scene);
            d.Step(scene.World, sample, 0);
            return d;
        }

        void Run(Dynamics d, World world, int frames, int rate = 60)
        {
            for (int i = 0; i < frames; i++) d.Step(world, sample, 1d / rate);
        }

        Dynamics Impact(double offset, double height = 1)
        {
            var target = Body("target", mass: 2, bounce: .85);
            target.Values["height"] = height;
            var ball = Body("ball", "sphere", x: -.8, y: offset, size: .3, bounce: .85);
            var d = Start(new(1, [ball, target]) { World = space });
            d["ball"].Velocity = new(4, 0, 0);
            Run(d, space, 6);
            return d;
        }

        BodyState Drop(string shape)
        {
            var shelf = Body("shelf", mode: "fixed", size: .1);
            shelf.Values["height"] = .05;
            shelf.Values["width"] = shelf.Values["depth"] = 3;
            var d = Start(new(1, [shelf, Body("fast", shape, y: .3, size: .1)]) { World = space });
            d["fast"].Velocity = new(0, -100, 0);
            Run(d, space, 2);
            return d["fast"];
        }

        BodyState Slide(double friction, string shape = "box")
        {
            var slider = Body("s", shape, y: -2, friction: friction);
            var d = Start(new(1, [slider]));
            d["s"].Velocity = new(2, 0, 0);
            Run(d, d.Environment, 60);
            return d["s"];
        }

        (BodyState Body, double Tilt) Float(double mass, double waves, int rate)
        {
            var raft = Body("raft", mode: "float", mass: mass);
            raft.Values["height"] = .35;
            raft.Values["width"] = 1.4;
            raft.Values["drag"] = .5;
            var sea = new World { Ocean = true, Values = new() { ["waves"] = waves } };
            var d = Start(new(1, [raft]) { World = sea, Nodes = [
                new("w", "wave", "time", Low: 2),
                new("wind", "scale", "w", Low: -.5 * waves, High: waves, Target: "world.wind")] });
            var b = d["raft"];
            double tilt = 0;
            for (int i = 0; i < rate * 4; i++)
            {
                d.Step(sea, sample, 1d / rate);
                tilt = Math.Max(tilt, Math.Abs(b.Axes[1].X) + Math.Abs(b.Axes[1].Z));
            }
            return (b, tilt);
        }

        var center = Impact(0);
        var edge = Impact(.32);
        var high = Impact(.32, 2);
        var sphere = Drop("sphere");
        var box = Drop("box");
        var smooth = Slide(0);
        var rough = Slide(.7);
        var roller = Slide(.7, "sphere");
        var light = Float(1, 0, 60);
        var heavy = Float(3, 0, 60);
        var dense = Float(10, 0, 60);
        var a = Float(2, .5, 30);
        var b = Float(2, .5, 60);
        double error = (a.Body.Position - b.Body.Position).Length + (a.Body.Axes[1] - b.Body.Axes[1]).Length;
        Console.WriteLine(FormattableString.Invariant(
            $"Physics: center/offset/tall axis Y {center["target"].Axes[0].Y:G5}/{edge["target"].Axes[0].Y:G5}/{high["target"].Axes[0].Y:G5}, fast sphere/box Y {sphere.Position.Y:G5}/{box.Position.Y:G5}, slide X {smooth.Position.X:G5}/{rough.Position.X:G5}, max tilt {b.Tilt:G5}, 30/60 delta {error:G5}"));

        Check(center["ball"].Velocity.X < 0 && center["target"].Velocity.X > 0 &&
            Math.Abs(center["target"].Axes[0].Y) < 1e-8, "central rebound without rotation");
        Check(edge["ball"].Velocity.X < 0 && edge["target"].Axes[0].Y < -.05 &&
            high["target"].Axes[0].Y > edge["target"].Axes[0].Y && high["target"].Axes[0].Y < 0,
            "off-center rebound and shape inertia");
        Check(Math.Abs(2 * edge["target"].Velocity.X + edge["ball"].Velocity.X -
            (2 * center["target"].Velocity.X + center["ball"].Velocity.X)) < 1e-7, "equal and opposite impulse");
        Check(Math.Abs(edge["target"].AngularVelocity.Z + 6 * .32 * edge["target"].Velocity.X) < 1e-7 &&
            center["target"].AngularVelocity.Length < 1e-9, "angular impulse equals lever cross impulse");
        var cue = Body("cue", "sphere", x: -.7, bounce: 1);
        cue.Values["width"] = cue.Values["height"] = cue.Values["depth"] = .5;
        var shot = new Scene(1, [Body("hit", "sphere", size: .5), cue]) { Nodes = [
            new("p", "map", "cpu.load", High: 100),
            new("mass", "scale", "p", High: 6, Target: "hit.mass"),
            new("bounce", "scale", "p", High: 2, Target: "hit.bounce"),
            new("zero", "scale", "one", High: 0, Target: "world.gravity")] };
        var pair = Start(shot);
        pair["cue"].Velocity = new(3, 0, 0);
        Run(pair, shot.World, 2);
        Check(pair["hit"].Velocity.Length == 0 && pair["cue"].Extent.X == .25, "uniform sphere scale sets radius");
        Run(pair, shot.World, 4);
        Check(pair["cue"].Velocity.X < -1.4 && pair["hit"].Velocity.X > 1.4 &&
            (pair["cue"].Velocity + pair["hit"].Velocity).Length < 1e-8, "graph controls gravity, mass and restitution");
        Check(Math.Abs(sphere.Position.Y - .0525) < .001 && Math.Abs(box.Position.Y - .0525) < .001,
            "fast sphere and box stay on 0.005 shelf");
        Check(smooth.Position.X > 1.5 && rough.Position.X < .5 && rough.Velocity.Length < .002,
            "sliding stops with friction");
        Check(roller.Position.X > rough.Position.X && roller.Position.X < smooth.Position.X &&
            Math.Abs(roller.Axes[0].X - 1) > .1, "contact friction spins a rolling ball");
        Check(light.Body.Position.Y > heavy.Body.Position.Y && heavy.Body.Position.Y > -1.175 &&
            light.Tilt < .001 && heavy.Tilt < .001 && Math.Abs(heavy.Body.Velocity.Y) < .005,
            "flat water displacement depends on mass");
        Check(Math.Abs((light.Body.Position.Y - heavy.Body.Position.Y) * 1.4 * 13 - 2) < .001,
            "displaced mass balances the load");
        Check(Math.Abs(dense.Body.Position.Y + 2.325) < .002, "overweight raft sinks");
        Check(b.Tilt > .05 && b.Body.Position.Y is > -1.6 and < -.35, "waves tilt a floating body");
        Check(error < 1e-9 && (a.Body.Velocity - b.Body.Velocity).Length < 1e-9,
            "30 and 60 Hz agree with waves and graph wind");

        var floor = Body("floor", mode: "fixed", friction: .8, bounce: .4);
        floor.Values["height"] = .2;
        floor.Values["width"] = floor.Values["depth"] = 3;
        var stack = Start(new(1, [floor, Body("base", y: 1, friction: .8, bounce: .4),
            Body("top", y: 2.5, friction: .8, bounce: .4)]));
        Run(stack, stack.Environment, 240);
        var rest = stack["top"].Position;
        Run(stack, stack.Environment, 360);
        Console.WriteLine(FormattableString.Invariant(
            $"Stack: drift {(stack["top"].Position - rest).Length:G5}, speed {stack["top"].Velocity.Length:G5}"));
        Check((rest - new Vector3D(0, 1.6, 0)).Length < .005 &&
            (stack["top"].Position - rest).Length < .001 && stack["top"].Velocity.Length < .002,
            "two boxes settle and stay on support");

        foreach (int rate in new[] { 30, 60 })
        {
            var loaded = Start(new(1, [Body("base", y: -2, mass: .1), Body("top", y: -1, mass: 10)]));
            Run(loaded, loaded.Environment, 4 * rate, rate);
            Check((loaded["base"].Position - new Vector3D(0, -2, 0)).Length < .001 &&
                (loaded["top"].Position - new Vector3D(0, -1, 0)).Length < .001,
                $"StableStackMassRatio100 {rate} Hz");

            Part[] balls = [Body("bottom", "sphere", y: -2, mass: .1),
                Body("middle", "sphere", y: -1, mass: .1), Body("load", "sphere", mass: 10)];
            var tower = Start(new(1, [.. balls]));
            Run(tower, tower.Environment, 4 * rate, rate);
            double sag = balls.Max(p => Math.Abs(tower[p.Id].Position.Y - p.Values["y"]));
            double speed = balls.Max(p => tower[p.Id].Velocity.Length);
            Check(sag < 1e-6 && speed < 1e-6, $"SupportChain {rate} Hz, sag={sag:G5}, speed={speed:G5}");

            var calm = new World { Ocean = true, Values = new() { ["waves"] = 0 } };
            foreach (int roll in new[] { -45, 45 })
            {
                var cube = Body("cube", mode: "float", mass: 6.5);
                cube.Values["roll"] = roll;
                var sea = Start(new(1, [cube]) { World = calm });
                var hull = sea["cube"];
                var axis = hull.Axes[0];
                sea.Step(calm, sample, 1d / 120);
                double omega = hull.AngularVelocity.Length;
                sea.Step(calm, sample, 1d / rate - 1d / 120);
                Run(sea, calm, 4 * rate - 1, rate);
                Check(omega < 1e-8 && hull.AngularVelocity.Length < 1e-8 &&
                    (hull.Axes[0] - axis).Length < 1e-7 && Math.Abs(hull.Position.Y - calm["water"]) < 1e-7,
                    $"SymmetricBuoyancy {roll} deg {rate} Hz, first omega={omega:G5}");
            }

            var shelf = Body("shelf", mode: "fixed");
            shelf.Values["height"] = .1;
            var drive = Start(new(1, [shelf, Body("ball", "sphere", y: .25, size: .2)]) { World = space, Nodes = [
                new("p", "map", "cpu.load", Low: 50, High: 100),
                new("y", "scale", "p", Low: .25, High: -.25, Target: "ball.y")] });
            var down = new Dictionary<string, double?> { ["cpu.load"] = 100 };
            drive.Step(space, sample, 1d / rate, playing: true);
            drive.Step(space, down, 0, playing: true);
            var ball = drive["ball"];
            bool held = ball["y"] == -.25 && ball.Position.Y >= .15;
            drive.Step(space, down, 1d / 120, playing: true);
            double contact = ball.Position.Y;
            drive.Step(space, down, 1d / rate - 1d / 120, playing: true);
            Check(held && contact >= .15 && contact < .151 && ball.Position.Y >= .15,
                $"GraphDriveZeroDtNoTunneling {rate} Hz");
            Check(Math.Abs(ball.Velocity.Y)<1e-6 && Math.Abs(ball.Position.Y-.15)<.001,
                $"ZeroBounceDriveSettles {rate} Hz, y={ball.Position.Y:F5}, vy={ball.Velocity.Y:F5}");
            shelf.Values["bounce"]=.25;
            var rebound=Start(new(1,[shelf,Body("ball","sphere",y:.25,size:.2,bounce:.25)]) {World=space,Nodes=[
                new("p","map","cpu.load",Low:50,High:100),
                new("y","scale","p",Low:.25,High:-.25,Target:"ball.y")]});
            rebound.Step(space,down,1d/rate,playing:true);
            Check(rebound["ball"].Velocity.Y is >14.8 and <=15.001,
                $"QuarterBounceDrive {rate} Hz, vy={rebound["ball"].Velocity.Y:F5}");

            void SharedDrive(string label, Vector3D shift, double bounce = 0, double vy = 0, double friction = 0)
            {
                (BodyState Left, BodyState Right) Hit(Vector3D move)
                {
                    Part Ball(string id, double x)
                    {
                        var p = Body(id, "sphere", x: x, size: .5, friction: friction, bounce: bounce);
                        p.Links["x"] = new("cpu.load", 50, 100, x, x + move.X);
                        p.Links["y"] = new("cpu.load", 50, 100, 0, move.Y);
                        return p;
                    }
                    var d = Start(new(1, [Ball("left", -.25), Ball("right", .25)]) { World = space });
                    d["left"].Velocity = new(2, vy, 0);
                    d["right"].Velocity = new(-2, -vy, 0);
                    d.Step(space, down, 1d / rate, playing: true);
                    return (d["left"], d["right"]);
                }

                var plain = Hit(default);
                var (left, right) = Hit(shift);
                bool Same(BodyState moved, BodyState reference) =>
                    (moved.Position - reference.Position - shift).Length < 1e-8 &&
                    (moved.Velocity - reference.Velocity).Length < 1e-8;
                // At friction .5 the contact stops slipping, leaving 5/7 of the initial Vy.
                double transverse = friction == 0 ? vy : 5 * vy / 7;
                var outgoing = new Vector3D(-2 * bounce, transverse, 0) * Math.Exp(-.24 / rate);
                Check(Same(left, plain.Left) && Same(right, plain.Right) &&
                    (left.Velocity + right.Velocity).Length < 1e-8 &&
                    (left.Velocity - outgoing).Length < 1e-8,
                    $"{label} {rate} Hz, left={left.Velocity}, right={right.Velocity}");
            }
            SharedDrive("SharedDriveInelastic", new(.25, 0, 0));
            SharedDrive("SharedDriveOblique", new(.25, 0, 0), bounce: 1, vy: 1);
            SharedDrive("SharedDriveFriction", new(0, .25, 0), bounce: 1, vy: 1, friction: .5);

            var platform = Body("platform", mode: "fixed", friction: 1);
            platform.Links["x"] = new("cpu.load", 50, 100, 0, 7d / 120);
            platform.Links["y"] = new("cpu.load", 50, 100, 0, 3d / 120);
            var lift = Start(new(1, [platform, Body("rider", "sphere", y: .75, size: .5, friction: 1)]) { World = space });
            lift.Step(space, down, 1d / rate, playing: true);
            // Sticking contact gives the sphere 2/7 of the platform's tangential speed.
            var expected = new Vector3D(2, 3, 0) * Math.Exp(-.24 * (1d / rate - 1d / 120));
            Check((lift["rider"].Velocity - expected).Length < 1e-8,
                $"MovingPlatformDrive {rate} Hz, v={lift["rider"].Velocity}");
        }

        var falling = Start(new(1, [Body("f", mode: "float", y: 2)]));
        Run(falling, falling.Environment, 120);
        Check(Math.Abs(falling["f"].Position.Y + 2) < .001, "gravity without an ocean");

        var tilted = Body("rotated", y: 1, friction: .6, bounce: .45);
        tilted.Values["width"] = 1.6;
        tilted.Values["height"] = .2;
        tilted.Values["tilt"] = 15;
        tilted.Values["roll"] = 30;
        var tumbling = Start(new(1, [tilted]));
        var plate = tumbling["rotated"];
        Run(tumbling, tumbling.Environment, 360);
        Check(Math.Abs(plate.Position.Y - plate.Extent.Y + 2.5) < .001 &&
            plate.Velocity.Length + plate.AngularVelocity.Length < .002 &&
            Math.Abs(plate.Axes[1].Y) > .999, "rotating plate lands flat");

        double Slope(double friction)
        {
            double angle = 12 * Math.PI / 180;
            var ramp = floor with { Values = new(floor.Values) { ["roll"] = 12 } };
            var crate = Body("crate", x: -.35 * Math.Sin(angle), y: .35 * Math.Cos(angle),
                size: .5, friction: friction);
            crate.Values["roll"] = 12;
            var d = Start(new(1, [crate, ramp]));
            var start = d["crate"].Position;
            Run(d, d.Environment, 60);
            return (d["crate"].Position - start).Length;
        }
        Check(Slope(.8) < .001 && Slope(0) > .5, "static friction on a tilted support");

        var parent = Body("parent", x: 1);
        var child = Body("child", mode: "fixed", y: .5) with { Parent = parent.Id };
        child.Values["spin"] = 30;
        var family = Start(new(1, [child, parent]) { World = space });
        Run(family, space, 60);
        family.Step(space, sample, .001);
        Check(family["child"].Position == new Vector3D(1, .5, 0) &&
            Math.Abs(family["child"].Rotation.M11 - Math.Cos(Math.PI / 6)) < 1e-10,
            "child keeps its own spin and local offset on partial ticks");

        var sail = Body("sail");
        var rig = new Scene(1, [sail]) { World = space, Nodes = [
            new("p", "map", "cpu.load", High: 100),
            new("v", "scale", "p", High: 4, Target: "world.wind"),
            new("drag", "scale", "p", High: 2, Target: "sail.drag"),
            new("load", "scale", "p", High: 4, Target: "sail.mass")] };
        var wind = Start(rig);
        Run(wind, space, 30);
        Check(wind["sail"].Velocity.X is > .3 and < .6 && wind["sail"].Weight == .5, "graph wind, mass and drag");
        wind.Step(space, new Dictionary<string, double?>(), 0);
        Check(wind["sail"]["drag"] == 0 && wind["sail"].Weight == 1 && wind.Environment["wind"] == 0,
            "paused graph fallback");
        wind.Reset(rig);
        wind.Step(space, sample, 1d / 240);
        Check(wind["sail"].Position == new Vector3D(), "fractional step waits");
        wind.Step(space, sample, 1d / 240);
        Check(wind["sail"].Position.X > 0, "fixed step keeps the remainder");

        var arm = Body("arm", mode: "fixed", x: -2);
        arm.Values["width"] = 3;
        arm.Values["height"] = .05;
        arm.Values["depth"] = .1;
        var miss = Body("miss", "sphere", x: -.6, y: .09, size: .1);
        miss.Values["z"] = .101;
        var sweep = new Scene(1, [arm, Body("other", x: 2), miss,
            Body("hit", "sphere", x: -.6, y: .09, size: .1)]) { World = space, Nodes = [
            new("angle", "map", "cpu.load", Low: 50, High: 100),
            new("turn", "scale", "angle", High: 180, Target: "arm.roll")] };
        // The centreline crosses the ball at 3.678 degrees. First touch occurs
        // earlier, when the normal distance equals half-thickness plus radius.
        var probe = Start(sweep);
        var bar = probe["arm"];
        bar.Current["roll"] = 180;
        bar.Configure(1d / 120, true, true);
        foreach (double radius in new[] { 1.4, .2 })
        {
            probe["hit"].Position.X = bar.Position.X + radius;
            double t = Contacts.SafeInterval([bar, probe["hit"]], 1d / 120, 1d / (120 * 24));
            double angle = Math.PI * 120 * t;
            Check(Math.Abs(.09 * Math.Cos(angle) - radius * Math.Sin(angle) - .075) < 1e-7,
                $"AngularContactTime, offset={radius}, angle={angle * 180 / Math.PI:G7} deg");
        }

        Dynamics Swing(int frames, int rate)
        {
            var d = Start(sweep);
            var turn = new Dictionary<string, double?> { ["cpu.load"] = 100 };
            d["other"].Velocity = new(1, 0, 0);
            for (int i = 0; i < frames; i++) d.Step(space, turn, 1d / rate);
            return d;
        }
        var driven = Swing(1, 120);
        Check(driven["arm"].Axes[0].X < -.999 && driven["other"].Position.X > 2.008,
            "a fast graph rotation cannot stall an unrelated body");
        Check(driven["hit"].Position.Y > 2.9 && driven["miss"].Position == new Vector3D(-.6, .09, .101) &&
            Math.Abs(driven["other"].Position.X - 2 - Math.Exp(-.24 / 120) / 120) < 1e-10,
            $"AngularSweep, hit Y={driven["hit"].Position.Y:G6}, other X={driven["other"].Position.X:G9}");
        var frame30 = Swing(1, 30);
        var frame60 = Swing(2, 60);
        Check(Math.Abs(frame30.Time - 1d / 30) < 1e-12 && Math.Abs(frame60.Time - frame30.Time) < 1e-12 &&
            frame30["hit"].Position.Y > 2.9 && (frame30["hit"].Position - frame60["hit"].Position).Length < 1e-9 &&
            (frame30["hit"].Velocity - frame60["hit"].Velocity).Length < 1e-9 &&
            (frame30["other"].Position - frame60["other"].Position).Length < 1e-9,
            $"AngularSweep 30/60 Hz, hit X={frame30["hit"].Position.X:G9}, other X={frame30["other"].Position.X:G9}");

        var needle = Body("needle", y: 2, size: .1, mass: .1, friction: .5);
        needle.Values["width"] = .1;
        needle.Values["height"] = .05;
        needle.Values["depth"] = 3;
        needle.Values["roll"] = 25;
        needle.Values["tilt"] = 13;
        var tiny = Start(new(1, [needle]));
        var body = tiny["needle"];
        body.AngularVelocity = new(1, 2, 3);
        Run(tiny, tiny.Environment, 180);
        Check(double.IsFinite(body.AngularVelocity.Length) && body.Position.Y is >= -2.5 and < -2.3 &&
            Math.Abs(body.Axes[1].Length - 1) < 1e-9, "thin spinning body stays finite and lands");
    }
}
