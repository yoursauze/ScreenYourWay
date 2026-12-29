using System.IO;
using System.Windows.Media.Media3D;

namespace JungleScreen.Scenes;

internal static partial class Checks
{
    private static void KineticTests()
    {
        var signals=new Dictionary<string,double?> { ["cpu.load"]=50, ["ram.load"]=50 };
        var rig=new Scene(1,[
            new("base","box","Base","#FFFFFF"){Values=new(){["roll"]=90,["size"]=2}},
            new("arm","sphere","Arm","#FFFFFF"){Parent="base",FollowRotation=true,Values=new(){["x"]=1}},
            new("lamp","sphere","Lamp","#FFFFFF"){Parent="arm",FollowRotation=true,Values=new(){["x"]=1}},
            new("old","sphere","Old","#FFFFFF"){Parent="base",Values=new(){["x"]=1}},
            new("free","sphere","Free","#FFFFFF"){Body="free",Values=new(){["x"]=4}}
        ]);
        var motion=new Dynamics();
        motion.Reset(rig);
        motion.Step(rig.World,signals,0);
        var first=motion["lamp"].Matrix;
        // The extra body enables fixed ticks. Several consecutive draws reuse each pose.
        for(int i=0;i<12;i++)
        {
            motion.Step(rig.World,signals,1d/480);
            Check(motion["lamp"].Matrix==first,"stable nested rotation on substep "+i);
        }
        Check((motion["lamp"].Position-new Vector3D(0,2,0)).Length<1e-6 &&
            (motion["old"].Position-new Vector3D(1,0,0)).Length<1e-6,
            "nested attachments inherit rotation once, legacy links keep translation only");

        foreach(string name in new[]{"Cadence","Balance","Regatta"})
        {
            var scene=Scene.Read(Path.Combine(AppContext.BaseDirectory,name+".screenscene"));
            var moving=scene.Objects.Where(p=>p.Body!="fixed").ToArray();
            Check(moving.Length>=2 && scene.Nodes.Length>0 && !scene.ShowWidgets,name+" physics and graph");
            foreach(int load in new[]{0,50,100})
            {
                motion.Reset(scene);
                signals["cpu.load"]=signals["ram.load"]=load;
                double minY=10,maxY=-10,maxX=0;
                var travel=new double[moving.Length];
                bool inside=true;
                for(int i=0;i<=1800;i++)
                {
                    if(load==50 && i>=900) signals["cpu.load"]=50+45*Math.Sin(i/50d);
                    motion.Step(scene.World,signals,i==0?0:1d/30);
                    for(int j=0;j<moving.Length;j++)
                    {
                        var b=motion[moving[j].Id];
                        var pos=b.Position;
                        double y=(pos.Y-.32*pos.Z)/Math.Sqrt(1+.32*.32);
                        minY=Math.Min(minY,y); maxY=Math.Max(maxY,y); maxX=Math.Max(maxX,Math.Abs(pos.X));
                        inside &= Math.Abs(pos.X)+b.Extent.X<=5.2 && Math.Abs(y)+b.Half.Y<=2.6;
                        if(i>1500) travel[j]+=Math.Abs(name=="Balance"?b.Velocity.X:b.Velocity.Y)/30;
                    }
                }
                Console.WriteLine($"KINETIC {name} {load} x={maxX:F2} y={minY:F2}..{maxY:F2} travel={travel.Min():F2}");
                Check(inside && travel.Min()>.2,name+" in frame, moving in last 10 seconds at "+load);
            }
        }
    }
}
