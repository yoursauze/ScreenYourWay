using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace JungleScreen.Scenes;

internal partial class StudioWindow
{
    private void OpenNodes(object sender, RoutedEventArgs e)
    {
        var dialog = new NodeWindow(scene) { Owner=this };
        if (active!=null && scene.Nodes.FirstOrDefault(n=>n.Target.StartsWith(active.Id+".",StringComparison.Ordinal)) is { } current)
            dialog.Select(current);
        if (dialog.ShowDialog()==true) ApplyNodes(dialog.Nodes);
    }

    internal void ApplyNodes(PatchNode[] nodes)
    {
        if (scene.Nodes.SequenceEqual(nodes)) return;
        BeforeEdit();
        scene.Nodes=nodes.ToArray();
        Changed(true);
    }

    private void SyncAppearance()
    {
        var part=active!;
        var asset=part.Geometry?.Asset;
        Clips.ItemsSource=asset?.Clips.Select((c,i)=>$"{i+1} · {c.Name ?? "Клип"} · {c.Duration:0.##} с").ToList();
        Clips.Visibility=Clips.Items.Count>0 ? Visibility.Visible : Visibility.Collapsed;
        Clips.SelectedIndex=part.Clip;
        TextureInfo.Text=part.Texture!=null ? "Своя текстура · PNG / JPEG" :
            asset==null ? "Однотонный материал" : $"Материалы GLB · {asset.Surfaces.Count} частей";

    }

    private void ClipChanged(object sender,SelectionChangedEventArgs e)
    {
        if (syncing || active==null || Clips.SelectedIndex<0) return;
        Replace(active with { Clip=Clips.SelectedIndex });
    }

    private void LoadTexture(object sender,RoutedEventArgs e)
    {
        var dialog=new OpenFileDialog { Filter="Текстура PNG или JPEG|*.png;*.jpg;*.jpeg" };
        if (active==null || dialog.ShowDialog(this)!=true) return;
        try
        {
            using var stream=File.OpenRead(dialog.FileName);
            if (stream.Length>8388608) throw new InvalidDataException("Текстура больше 8 МиБ.");
            var bytes=new byte[stream.Length];
            stream.ReadExactly(bytes);
            var candidate=active with { Texture=bytes };
            ValidateReplacement(candidate);
            Replace(candidate);
            Inspect();
        }
        catch(Exception ex) { MessageBox.Show(this,ex.Message,"Текстура"); }
    }

    private void ResetTexture(object sender,RoutedEventArgs e)
    {
        if (active==null) return;
        var values=new Dictionary<string,double>(active.Values);
        foreach (var key in new[]{"red","green","blue","metal","rough","tiling","u","v","mix"}) values.Remove(key);
        Replace(active with { Texture=null, Values=values });
        Inspect();
    }
}
