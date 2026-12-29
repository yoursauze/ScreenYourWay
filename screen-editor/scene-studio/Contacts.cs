using System.Windows.Media.Media3D;

namespace JungleScreen.Scenes;

internal static class Contacts
{
    internal static void Prepare(BodyState b)
    {
        var rotation=Matrix3D.Identity;
        rotation.Rotate(new(new Vector3D(1,0,0),b["tilt"]));
        rotation.Rotate(new(new Vector3D(0,1,0),b["turn"]));
        rotation.Rotate(new(new Vector3D(0,0,1),b["roll"]));
        rotation.Rotate(new(new Vector3D(0,1,0),b.Angle));
        b.Rotation=rotation;
        b.Axes[0]=new(rotation.M11,rotation.M12,rotation.M13);
        b.Axes[1]=new(rotation.M21,rotation.M22,rotation.M23);
        b.Axes[2]=new(rotation.M31,rotation.M32,rotation.M33);
        b.Round=b.Part.Shape=="sphere" && b.Half.X==b.Half.Y && b.Half.X==b.Half.Z;
        b.Extent=new(Project(b,new(1,0,0)),Project(b,new(0,1,0)),Project(b,new(0,0,1)));
    }

    private static double Dot(Vector3D a,Vector3D b) => Vector3D.DotProduct(a,b);
    private static double Project(BodyState b,Vector3D n) => b.Round ? b.Radius :
        Math.Abs(Dot(n,b.Axes[0]))*b.Half.X + Math.Abs(Dot(n,b.Axes[1]))*b.Half.Y + Math.Abs(Dot(n,b.Axes[2]))*b.Half.Z;

    internal static void Solve(BodyState a, BodyState b)
    {
        double sum=a.Weight+b.Weight;
        if (sum==0 || a.Part.Parent!=null || b.Part.Parent!=null) return;
        var delta=a.Position-b.Position;
        var bounds=a.Extent+b.Extent;
        if (Math.Abs(delta.X)>=bounds.X || Math.Abs(delta.Y)>=bounds.Y || Math.Abs(delta.Z)>=bounds.Z) return;
        var n=new Vector3D();
        double depth=double.PositiveInfinity;
        if (a.Round && b.Round)
        {
            double length=delta.Length;
            depth=a.Radius+b.Radius-length;
            if (depth<=0) return;
            n=length>1e-8 ? delta/length : new(1,0,0);
        }
        else
        {
            // Separating axes of two oriented boxes or the closest feature of a box to a sphere.
            bool Axis(Vector3D axis)
            {
                if (axis.LengthSquared<1e-12) return true;
                axis.Normalize();
                double d=Dot(delta,axis);
                double overlap=Project(a,axis)+Project(b,axis)-Math.Abs(d);
                if (overlap<=0) return false;
                if (overlap<depth) { depth=overlap; n=d<0?-axis:axis; }
                return true;
            }
            if (a.Round || b.Round)
            {
                var box=a.Round?b:a;
                var closest=delta;
                for(int i=0;i<3;i++)
                {
                    var axis=box.Axes[i];
                    if (!Axis(axis)) return;
                    double h=i==0?box.Half.X:i==1?box.Half.Y:box.Half.Z;
                    closest-=axis*Math.Clamp(Dot(delta,axis),-h,h);
                }
                if (!Axis(closest)) return;
            }
            else
            {
                for (int i=0;i<3;i++)
                {
                    if (!Axis(a.Axes[i]) || !Axis(b.Axes[i])) return;
                    for (int j=0;j<3;j++)
                        if (!Axis(Vector3D.CrossProduct(a.Axes[i],b.Axes[j]))) return;
                }
            }
        }
        a.Position+=n*(depth*a.Weight/sum);
        b.Position-=n*(depth*b.Weight/sum);
        var relative=a.Velocity-b.Velocity;
        double normal=Dot(relative,n);
        if (normal>=0) return;
        double restitution=normal<-.2 ? Math.Min(a["bounce"],b["bounce"]) : 0;
        double magnitude=-normal*(1+restitution)/sum;
        var impulse=n*magnitude;
        var tangent=relative-n*normal;
        if (tangent.LengthSquared>1e-10)
            impulse-=tangent*Math.Min(1/sum,Math.Sqrt(a["friction"]*b["friction"])*magnitude/tangent.Length);
        a.Velocity+=impulse*a.Weight;
        b.Velocity-=impulse*b.Weight;
    }

    internal static void Walls(BodyState b)
    {
        var pos=b.Position;
        var v=b.Velocity;
        var radius=b.Extent;
        double bounce=b["bounce"];
        double x=Math.Clamp(pos.X,-Math.Max(0,5-radius.X),Math.Max(0,5-radius.X));
        double y=Math.Clamp(pos.Y,Math.Min(3,-2.5+radius.Y),3);
        double z=Math.Clamp(pos.Z,-Math.Max(0,4-radius.Z),Math.Max(0,4-radius.Z));
        b.Position=new(x,y,z);
        if (y>pos.Y && v.Y<0)
        {
            double speed=Math.Sqrt(v.X*v.X+v.Z*v.Z);
            double f=Math.Max(0,1+b["friction"]*v.Y/Math.Max(speed,1e-9));
            v.X*=f; v.Z*=f;
        }
        b.Velocity=new(x==pos.X?v.X:-v.X*bounce,y==pos.Y?v.Y:Math.Abs(v.Y)<.2?0:-v.Y*bounce,z==pos.Z?v.Z:-v.Z*bounce);
    }
}
