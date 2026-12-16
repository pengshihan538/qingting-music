using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Threading;
using System.Text.RegularExpressions;
using System.Globalization;
namespace QingTing {
public static class Verify {
    static string basePath=AppDomain.CurrentDomain.BaseDirectory;
    internal static readonly string Tools=Path.GetFullPath(Path.Combine(basePath,@"..\app\tools"));
    static string tools=Tools;
    static string ff=Path.Combine(tools,"ffmpeg.exe");
    static CancellationToken none=CancellationToken.None;
    static void Require(bool ok,string msg){if(!ok)throw new Exception(msg);}
    public static void Draw(FrameworkElement e,string file,int w,int h){
        e.Measure(new Size(w,h));e.Arrange(new Rect(0,0,w,h));e.UpdateLayout();
        var rt=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
        rt.Render(e);
        var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(rt));
        using(var f=File.Create(Path.Combine(basePath,file)))enc.Save(f);
    }
    static void Preview(){
        string sandbox=Path.Combine(basePath,"preview-"+Guid.NewGuid().ToString("N").Substring(0,6));
        var options=Preferences.Read(Path.Combine(sandbox,"data"),Path.Combine(sandbox,"music"));
        var eng=options.Open(tools);
        options.SourceFolder=sandbox;
        var ui=new AppUI(eng);var w=ui.W;
        w.ShowInTaskbar=false; w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=-24000;w.Top=-24000;w.ShowActivated=false;w.WindowState=WindowState.Normal;
        w.Width=1160;w.Height=815;
        w.Show();w.UpdateLayout();
        w.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(delegate{}));
        Require(!ui.B("Import").IsEnabled && ui.C<TextBlock>("DriveStatus").Text=="未选择设备","unbound controls");
        Draw((FrameworkElement)w.Content,"first.png",(int)((FrameworkElement)w.Content).ActualWidth,(int)((FrameworkElement)w.Content).ActualHeight);
        w.Dispatcher.BeginInvoke(new Action(delegate{
            var dialog=Application.Current.Windows.Cast<Window>().First(d=>d.Owner==w);
            dialog.UpdateLayout();
            var grid=(Grid)dialog.Content;
            Draw(grid,"settings.png",(int)grid.ActualWidth+46,(int)grid.ActualHeight+35);
            var save=(Button)((StackPanel)grid.Children[2]).Children[1];
            save.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            if(dialog.IsVisible)dialog.Close();
        }),DispatcherPriority.ApplicationIdle);
        ui.Configure();
        Require(File.Exists(Path.Combine(options.Home,"settings.json")),"settings not saved");
        var sources=Directory.CreateDirectory(Path.Combine(sandbox,"sources")).FullName;
        var cover=Path.Combine(sources,"sample-cover.jpg");
        var withCover=Path.Combine(sources,"Track with cover.mp3");
        var withoutCover=Path.Combine(sources,"Track without cover.mp3");
        Engine.Run(ff,"-nostdin -f lavfi -i color=c=seagreen:s=96x96 -frames:v 1 -threads 1 -update 1 "+Quote(cover),none);
        Engine.Run(ff,"-nostdin -f lavfi -i sine=frequency=440:duration=1 -i "+Quote(cover)+
            " -map 0:a:0 -map 1:v:0 -c:v copy -disposition:v:0 attached_pic "+Quote(withCover),none);
        Engine.Run(ff,"-nostdin -f lavfi -i sine=frequency=550:duration=1 "+Quote(withoutCover),none);
        var tracks=new List<Song>();
        foreach(string file in new[]{withCover,withoutCover}){
            var song=eng.Register(file);
            eng.ConvertSong(song,24,320,none);
            tracks.Add(song);
        }
        eng.Options.SourceFolder=sources;
        w.Close();
        ui=new AppUI(eng);w=ui.W;
        w.ShowInTaskbar=false; w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=-24000;w.Top=-24000;w.ShowActivated=false;w.WindowState=WindowState.Normal;
        w.Width=1160;w.Height=815;w.Show();w.UpdateLayout();
        var list=ui.C<ListBox>("LocalList");
        var end=DateTime.Now.AddSeconds(25);
        while(DateTime.Now<end && list.Items.Cast<Track>().Count(t=>t.Cover!=null)<tracks.Count-1){
            w.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(delegate{}));Thread.Sleep(35);
        }
        Require(list.Items.Cast<Track>().Count(t=>t.Cover!=null)==tracks.Count-1,"Expected real covers");
        Require(list.Items.Cast<Track>().Single(t=>t.Cover==null).Name==Path.GetFileName(withoutCover),"Unexpected missing artwork");
        w.UpdateLayout();
        Console.WriteLine("First-run UI, save settings, real covers and one fallback confirmed");
        var v=(FrameworkElement)w.Content;
        Draw(v,"home.png",(int)v.ActualWidth,(int)v.ActualHeight);
        ui.C<CheckBox>("LocalAll").IsChecked=true;
        ui.C<CheckBox>("LocalAll").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Require(ui.C<TextBlock>("LocalSelected").Text.Contains(tracks.Count.ToString()),"Select-all");
        w.Width=926;w.Height=635;w.UpdateLayout();w.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(delegate{}));
        Draw(v,"small.png",(int)v.ActualWidth,(int)v.ActualHeight);
        w.Dispatcher.BeginInvoke(new Action(delegate{
            foreach(Window d in Application.Current.Windows) if(d!=w){
                var child=(FrameworkElement)d.Content;
                d.UpdateLayout();
                Draw(child,"picker.png",(int)child.ActualWidth+46,(int)child.ActualHeight+35);
                d.Close();break;
            }
        }),DispatcherPriority.ApplicationIdle);
        ui.Cloud();
        Console.WriteLine("Preview + select-all + picker OK");
    }
    static string Quote(string value){return "\""+value+"\"";}
    static double Db(string p){
        var log=Engine.Run(ff,"-nostdin -hide_banner -i \""+p+"\" -map 0:a:0 -af volumedetect -f null -",none);
        return double.Parse(Regex.Match(log,@"mean_volume: (-?[\d.]+) dB").Groups[1].Value,CultureInfo.InvariantCulture);
    }
    static void Test() {
        string temp=Path.Combine(basePath,"test-"+Guid.NewGuid().ToString("N").Substring(0,7)); Directory.CreateDirectory(temp);
        string deviceDir=Path.Combine(temp,"device");Directory.CreateDirectory(deviceDir);
        var eng=new Engine(Path.Combine(temp,"state"),Path.Combine(temp,"music"),tools,deviceDir);
        var dev=new Device(eng);
        var samples=new List<Song>();
        foreach(var ext in new[]{"flac","mp3","m4a","ogg","wav","mp4"}) {
            string p=Path.Combine(temp,"猫的歌 "+ext+" (1)."+ext);
            Engine.Run(ff,"-hide_banner -nostdin -f lavfi -i sine=frequency=330:duration=1.5 \""+p+"\"",none);
            var s=eng.Register(p);eng.ConvertSong(s,24,320,none);
            Require(Math.Abs(Db(s.Output)-Db(p)+24)<.3,ext+" wrong volume");
            Require(Engine.ReadGain(s.Output)==24,"MP3 gain tag "+Engine.ReadGain(s.Output));
            Require(eng.Register(s.Output)==s,"duplicate");
            samples.Add(s);
        }
        Console.WriteLine("Volume, tags, deduplication, FLAC/MP3/M4A/OGG/WAV/MP4 OK");
        var sample=samples[0];eng.ConvertSong(sample,12,192,none);
        Require(Math.Abs(Db(sample.Output)-Db(sample.Source)+12)<.4,"recode error");
        eng.Save();
        File.WriteAllText(Path.Combine(deviceDir,"keep.txt"),"unchanged");
        Directory.CreateDirectory(Path.Combine(deviceDir,"other"));
        DeviceSong[] noneOld=new DeviceSong[0];
        Action<double,string> step=delegate{};
        Func<string,int> prompt=f=>{throw new Exception("unknown file "+f);};
        dev.Apply(noneOld.ToList(),samples.Take(3).ToList(),false,none,step,prompt);
        Require(dev.Scan().Count==3,"import");
        var missing=samples[0];
        eng.Lib.Songs.Remove(missing);File.Delete(missing.Output);
        int newCount=dev.Apply(dev.Scan(),new List<Song>(),true,none,step,prompt);
        Require(newCount==1 && dev.Scan().Count==3 && File.Exists(missing.Output),"receive");
        var cancel=new CancellationTokenSource();cancel.Cancel();
        try {dev.Apply(dev.Scan(),new List<Song>(),false,cancel.Token,step,prompt);throw new Exception("cancel ignored");}
        catch(OperationCanceledException) {}
        Require(dev.Scan().Count==3,"cancellation mutated device");
        dev.Apply(dev.Scan(),samples.Skip(2).Take(2).ToList(),false,none,step,prompt);
        Require(dev.Scan().Count==2 && dev.Scan().Any(f=>f.Name==samples[3].Name),"replace");
        dev.Apply(dev.Scan().Take(1).ToList(),new List<Song>(),false,none,step,prompt);
        Require(dev.Scan().Count==1 && File.ReadAllText(Path.Combine(deviceDir,"keep.txt"))=="unchanged" && Directory.Exists(Path.Combine(deviceDir,"other")),"delete nonmusic");
        Require(Directory.GetFiles(eng.Converted).All(p=>p.EndsWith(".mp3")) && Directory.GetFiles(deviceDir,"*.part").Length==0,"temp files");
        Console.WriteLine("Import, receive, cancellation, replace, delete, preservation OK");
    }
    [STAThread] public static int Main(string[] args) {
        try{
            if(args.Length>0 && args[0]=="test"){Test();return 0;}
            if(args.Length>0 && args[0]=="sync"){SyncTests.Test();return 0;}
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};Preview();return 0;
        }catch(Exception ex){Console.WriteLine(ex);return 1;}
    }
}
}
