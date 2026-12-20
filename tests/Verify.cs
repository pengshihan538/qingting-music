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
        ui.TestWaiting();
        ui.TestOriginals();
        PlaylistUITests.Test(ui,eng);
        var savedLists=eng.Lib.Playlists.Select(p=>String.Join("|",p.Members)).ToList();
        w.Dispatcher.Invoke(DispatcherPriority.Normal,new Action(ui.TestGainWindow));
        Require(savedLists.SequenceEqual(eng.Lib.Playlists.Select(p=>String.Join("|",p.Members))),"playlist changed on volume edit");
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
            var s=eng.Register(p);
            var samplesOfProgress=new List<double>();
            eng.ConvertSong(s,24,320,none,f=>samplesOfProgress.Add(f));
            Require(samplesOfProgress.Any(f=>f>0 && f<1) && samplesOfProgress.Last()==1,"missing encoding progress "+ext);
            Require(Math.Abs(Db(s.Output)-Db(p)+24)<.3,ext+" wrong volume");
            Require(Engine.ReadGain(s.Output)==24,"MP3 gain tag "+Engine.ReadGain(s.Output));
            Require(eng.Register(s.Output)==s,"duplicate");
            Require(eng.HasOriginal(s) && Engine.Hash(eng.OriginalPath(s))==Engine.Hash(p),"missing independent backup");
            samples.Add(s);
        }
        Console.WriteLine("Volume, tags, deduplication, FLAC/MP3/M4A/OGG/WAV/MP4 OK");
        var sample=samples[0];eng.ConvertSong(sample,12,192,none);
        Require(Math.Abs(Db(sample.Output)-Db(sample.Source)+12)<.4,"recode error");
        var edit=samples.Last();
        var original=edit.Source;
        var oldHash=edit.OutputHash;
        Require(!eng.AdjustVolume(edit,24,0,-1,none) && edit.OutputHash==oldHash,"unchanged track rewritten");
        edit.Source=original+".missing";
        Require(eng.AdjustVolume(edit,27,0,-1,none) && edit.Rate==320 && edit.Includes(oldHash),"missing original edit");
        Require(Engine.ReadGain(edit.Output)==27 && Math.Abs(Db(edit.Output)-Db(original)+27)<.55,"stacked attenuation");
        Require(eng.AdjustVolume(edit,12,0,-1,none) && Math.Abs(Db(edit.Output)-Db(original)+12)<.45,"failed to use backup");
        string unchanged=edit.OutputHash;
        string backup=eng.OriginalPath(edit);
        File.Move(backup,backup+".moved");
        try{eng.AdjustVolume(edit,6,0,-1,none);throw new Exception("made louder without original");}catch(IOException){}
        Require(Engine.Hash(edit.Output)==unchanged && edit.Source==original+".missing","failed edit modified track");
        File.Move(backup+".moved",backup);
        edit.Source=original;
        Require(eng.AdjustVolume(edit,15,192,-1,none) && Math.Abs(Db(edit.Output)-Db(original)+15)<.45,"restored original");
        var raw=Path.Combine(eng.Converted,"unknown.mp3");
        File.Copy(samples[1].Source,raw);
        eng.SyncWarehouse();
        var unknown=eng.Lib.Songs.Single(t=>t.Output==raw);
        Require(unknown.Gain<0,"unknown initial state");
        try{eng.AdjustVolume(unknown,24,0,-1,none);throw new Exception("unknown gain accepted");}catch(IOException){}
        Require(eng.AdjustVolume(unknown,0,0,0,none) && Engine.Hash(raw)==Engine.Hash(samples[1].Source),"metadata-only confirmation");
        Require(eng.AdjustVolume(unknown,24,320,-1,none) && eng.AdjustVolume(unknown,27,0,-1,none),"warehouse copy edit");
        Require(Math.Abs(Db(raw)-Db(samples[1].Source)+27)<.7 && unknown.BaseGain==27 && unknown.SourceHash==unknown.OutputHash,"warehouse volume");
        Require(eng.CanAdjust(unknown,0) && eng.AdjustVolume(unknown,6,0,-1,none) &&
            Math.Abs(Db(raw)-Db(samples[1].Source)+6)<.6,"no return to unattenuated input");
        string oldOriginal=eng.OriginalPath(unknown);
        string renamed=Path.Combine(eng.Originals,"renamed.mp3");
        File.Move(oldOriginal,renamed);
        unknown.Original=null;
        var saved=unknown.OutputHash;
        eng.ScanOriginals(false,none,delegate{});
        Require(eng.HasOriginal(unknown) && eng.OriginalPath(unknown)==renamed && Engine.Hash(raw)==saved,"match history after rename");
        File.WriteAllText(renamed,"changed");
        try{eng.AdjustVolume(unknown,4,0,-1,none);throw new Exception("corrupt original accepted");}catch(IOException){}
        Require(!eng.HasOriginal(unknown) && Engine.Hash(raw)==saved,"corrupt backup modified MP3");
        File.Copy(samples[1].Source,renamed,true);
        eng.ScanOriginals(false,none,delegate{});
        Require(eng.HasOriginal(unknown),"backup restoration");
        var extra=Path.Combine(temp,"second");Directory.CreateDirectory(extra);
        string sameName=Path.Combine(extra,"renamed.mp3");
        Engine.Run(ff,"-nostdin -f lavfi -i sine=frequency=660:duration=1 "+Quote(sameName),none);
        eng.LinkOriginal(unknown,sameName,none);
        Require(eng.OriginalPath(unknown)!=renamed && Engine.Hash(renamed)==Engine.Hash(samples[1].Source)
            && Engine.Hash(eng.OriginalPath(unknown))==Engine.Hash(sameName),"manual association or same-name overwrite");
        eng.Save();
        var reloaded=new Engine(eng.Data,eng.Music,tools,deviceDir);
        Require(reloaded.HasOriginal(reloaded.Lib.Songs.Single(t=>t.Name==unknown.Name)),"restart backup link");
        Require(!Directory.GetFiles(eng.Originals,"*.part",SearchOption.AllDirectories).Any(),"backup temp file");
        Console.WriteLine("Originals preserved, history matching, same-name collision, missing and damaged copies, restart OK");
        Console.WriteLine("Warehouse 24 to 27 dB, missing/restored original, unknown baseline, no-op and level checks OK");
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
            if(args.Length>0 && args[0]=="test"){PlaylistTests.Test();Test();return 0;}
            if(args.Length>0 && args[0]=="sync"){SyncTests.Test();return 0;}
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};Preview();return 0;
        }catch(Exception ex){Console.WriteLine(ex);return 1;}
    }
}
}
