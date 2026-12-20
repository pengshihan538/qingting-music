using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace QingTing {
public partial class AppUI {
    internal void TestDrop(Track song,FrameworkElement target,double y){
        moving=new List<Track>{song};
        Show("RowGuide",true);
        W.UpdateLayout();
        var commit=RowTarget(target.TranslatePoint(new Point(20,y),W));
        moving=null;Show("RowGuide",false);
        if(commit==null)throw new Exception("Missing playlist drop target");
        commit();W.UpdateLayout();
    }
    internal void MuteTestPlayback(){player.IsMuted=true;}
}
internal static class PlaylistUITests {
    static void Check(bool condition,string message){
        if(!condition)throw new Exception("Playlist UI: "+message);
    }
    static IEnumerable<T> Children<T>(DependencyObject root) where T:DependencyObject {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){
            var child=VisualTreeHelper.GetChild(root,i);
            if(child is T)yield return (T)child;
            foreach(var descendant in Children<T>(child))yield return descendant;
        }
    }
    static void Press(Button button){
        Check(button.IsEnabled,"disabled button "+button.Name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    // ShowDialog runs a nested dispatcher. Close unexpected dialogs even if an assertion fails.
    static void Click(Button button,Action<Grid> fill=null){
        var owner=Window.GetWindow(button);
        bool handled=false;
        Exception failure=null;
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(30)};
        timer.Tick+=delegate{
            var dialog=owner.OwnedWindows.Cast<Window>().FirstOrDefault(w=>w.IsVisible);
            if(dialog==null)return;
            try{
                Check(fill!=null && !handled,"unexpected dialog from "+button.Name);
                handled=true;
                dialog.UpdateLayout();
                var grid=(Grid)dialog.Content;
                fill(grid);
                dialog.UpdateLayout();
                Press(Children<Button>(grid).Single(b=>b.IsDefault));
                Check(!dialog.IsVisible,"dialog did not accept input for "+button.Name);
            }catch(Exception ex){failure=ex;}
            finally{if(dialog.IsVisible)dialog.Close();}
        };
        timer.Start();
        try{Press(button);}
        finally{timer.Stop();}
        if(failure!=null)throw new Exception("Failed dialog for "+button.Name,failure);
        Check(handled==(fill!=null),"missing dialog for "+button.Name);
        owner.UpdateLayout();
    }
    public static void Test(AppUI ui,Engine eng){
        const string name="夜跑 · 轻听";
        var list=ui.C<ListBox>("LocalList");
        var first=list.Items.Cast<Track>().Single(t=>t.Cover!=null);
        var other=list.Items.Cast<Track>().Single(t=>t.Cover==null);
        first.Marked=true;
        Click(ui.B("NewPlaylist"),grid=>Children<TextBox>(grid).First().Text=name);
        var favorites=eng.Lib.Playlists[0];
        var playlist=eng.Lib.Playlists[1];
        Check(playlist.Name==name && ui.C<TextBlock>("PlaylistTitle").Text==name,"wrong active playlist");
        Check(playlist.Members.SequenceEqual(new[]{first.Name}),"selected track not added on creation");
        var row=list.Items.Cast<Track>().Single();
        Check(row.Name==first.Name && !row.Marked,"selection leaked on playlist switch");
        var item=list.ItemContainerGenerator.ContainerFromIndex(0);
        Click(Children<Button>(item).Single(b=>Equals(b.Tag,"Like")));
        Check(favorites.Members.SequenceEqual(new[]{first.Name}),"favorite not saved");

        Click(ui.B("PickSongs"),grid=>{
            var candidate=Children<ListBox>(grid).First().Items.Cast<Track>().Single();
            Check(candidate.Name==other.Name,"picker must skip existing members");
            candidate.Marked=true;
        });
        Check(playlist.Members.SequenceEqual(new[]{first.Name,other.Name}),"wrong playlist order");
        Check(list.Items.Cast<Track>().Select(t=>t.Name).SequenceEqual(playlist.Members),"list failed to refresh");
        Check(!ui.B("Import").IsEnabled,"import enabled without a device");
        var view=(FrameworkElement)ui.W.Content;
        Verify.Draw(view,"playlist.png",(int)view.ActualWidth,(int)view.ActualHeight);
        ui.TestDrop(other,(FrameworkElement)list.ItemContainerGenerator.ContainerFromIndex(0),6);
        Check(list.Items[0]==other && playlist.Members[0]==other.Name,"drag did not reorder tracks");
        ui.TestDrop(other,(FrameworkElement)list.ItemContainerGenerator.ContainerFromIndex(1),48);
        Check(list.Items[0]==first,"failed to drop below second row");
        ui.MuteTestPlayback();
        Press(ui.B("PlayAll"));
        Check(first.Playing && !other.Playing && ui.B("NextTrack").IsEnabled,"queue start");
        Press(ui.B("PausePlay"));Press(ui.B("PausePlay"));
        Press(ui.B("NextTrack"));
        Check(!first.Playing && other.Playing && !ui.B("NextTrack").IsEnabled,"queue next");
        Press(ui.B("PrevTrack"));
        Check(first.Playing && !other.Playing,"queue previous");
        Press(ui.B("StopPlay"));Check(!first.Playing && !other.Playing,"queue stop");

        var search=ui.C<TextBox>("LocalSearch");
        search.Text=Path.GetFileNameWithoutExtension(first.Name);
        var match=list.Items.Cast<Track>().Single();
        Check(match.Name==first.Name,"wrong search result");
        match.Marked=true;
        Click(ui.B("RemoveFromPlaylist"));
        search.Clear();
        Check(list.Items.Cast<Track>().Single().Name==other.Name,"wrong track removed");
        Check(playlist.Members.SequenceEqual(new[]{other.Name}) && favorites.Contains(first.Name),
            "removal changed another playlist");
        Check(Directory.GetFiles(eng.Converted).Length==2 && eng.Lib.Songs.Count==2 &&
            eng.Lib.Songs.All(s=>Engine.Hash(s.Output)==s.OutputHash),"playlist edits changed warehouse files");
        ui.SwitchPlaylist(null);
        Check(list.Items.Count==2 && !list.Items.Cast<Track>().Any(t=>t.Marked),"all songs not restored");
        ui.W.UpdateLayout();
        ui.TestDrop(first,(Button)ui.C<StackPanel>("PlaylistItems").Children[0],20);
        Check(playlist.Members.SequenceEqual(new[]{other.Name,first.Name}),"drag to playlist failed");
        ui.TestDrop(first,(Button)ui.C<StackPanel>("PlaylistItems").Children[0],20);
        Check(playlist.Members.Count==2,"drag duplicated song");
        Console.WriteLine("Playlist drag targets, reorder and muted playback controls OK");
        Console.WriteLine("Playlist creation, favorites, picker, search, removal and warehouse preservation OK");
    }
}
}
