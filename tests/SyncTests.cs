using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace QingTing {
public static class SyncTests {
    static readonly CancellationToken none=CancellationToken.None;
    static readonly Action<double,string> step=delegate{};
    static int Identify(string n){throw new Exception("Unexpected format question: "+n);}
    static void Check(bool ok,string reason){if(!ok)throw new Exception(reason);}
    static readonly string here=AppDomain.CurrentDomain.BaseDirectory;
    static string path=Path.Combine(here,"sync-test-"+Guid.NewGuid().ToString("N").Substring(0,9));
    static Engine Setup(){
        string root=Path.Combine(path,"device");
        Directory.CreateDirectory(root);
        return new Engine(Path.Combine(path,"data"),Path.Combine(path,"music"),Verify.Tools,root);
    }
    static Song Make(Engine e,string name,string text) {
        string p=Path.Combine(e.Converted,name+".mp3");
        File.WriteAllText(p,text);
        var s=new Song{Source=p,Output=p,Name=Path.GetFileName(p),Bytes=new FileInfo(p).Length,OutputHash=Engine.Hash(p),Rate=320,Gain=24,Duration=123};
        e.Lib.Songs.Add(s);
        return s;
    }
    static void ConfirmView(Engine e,SyncPlan plan,string kind,string file){
        var ui=new AppUI(e);var w=ui.W;
        w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=-23000;w.Top=-23000;w.ShowActivated=false;w.Show();
        w.Dispatcher.BeginInvoke(new Action(delegate{
            var win=Application.Current.Windows.Cast<Window>().First(d=>d.Owner==w);
            var child=(Grid)win.Content;win.UpdateLayout();
            var panel=(DockPanel)child.Children[1];
            var top=(StackPanel)panel.Children[0];
            if(plan.Covers.Count>0) {
                var control=top.Children.OfType<CheckBox>().Single();
                control.IsChecked=true;
                control.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Check(plan.IncludeCovers && plan.Writes.Count==plan.New.Count+plan.Changed.Count+plan.Covers.Count,"cover option did not update");
                control.IsChecked=false;
                control.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            }
            win.UpdateLayout();
            Verify.Draw(child,file,(int)child.ActualWidth+46,(int)child.ActualHeight+35);
            win.Close();
        }),DispatcherPriority.ApplicationIdle);
        Check(!ui.ConfirmSync(plan,kind),"preview should cancel");w.Close();
    }
    static void TestTransferReminder(Engine e,Song song,bool confirm,bool expectPreview,bool expectReminder,Playlist playlist=null,bool chooseStrict=false){
        var ui=new AppUI(e);
        var window=ui.W;
        window.ShowInTaskbar=false;window.WindowStartupLocation=WindowStartupLocation.Manual;
        window.Left=-23000;window.Top=-23000;window.ShowActivated=false;window.Show();
        if(playlist==null)ui.C<ListBox>("LocalList").Items.Cast<Track>().Single(track=>track.Local==song).Marked=true;
        else {
            ui.SwitchPlaylist(playlist);
            Check(ui.B("Import").IsEnabled && ui.C<TextBlock>("ImportText").Text=="导入歌单","playlist import disabled");
            Check(!ui.B("Replace").IsEnabled && ui.SongsToSend(false).Count==0,"replace must require explicit selection");
            Check(ui.SongsToSend(true).Select(t=>t.Name).SequenceEqual(playlist.Members),"import order");
            var search=ui.C<TextBox>("LocalSearch");
            search.Text=song.Name;
            Check(!ui.B("Import").IsEnabled && ui.SongsToSend(true).Count==0,"search should not import hidden tracks");
            var row=ui.C<ListBox>("LocalList").Items.Cast<Track>().Single();
            row.Marked=true;
            Check(ui.SongsToSend(true).Single()==song,"selected import included hidden songs");
            row.Marked=false;search.Clear();
        }
        var frame=new DispatcherFrame();
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(30)};
        var deadline=DateTime.UtcNow.AddSeconds(12);
        bool sawPreview=false,sawReminder=false;
        string failure=null;
        timer.Tick+=delegate{
            var dialog=Application.Current.Windows.Cast<Window>().FirstOrDefault(w=>w.Owner==window && w.IsVisible);
            if(dialog!=null){
                var grid=(Grid)dialog.Content;
                var title=((TextBlock)grid.Children[0]).Text;
                var buttons=grid.Children.OfType<StackPanel>().Single().Children.OfType<Button>().ToList();
                string choice;
                if(title==(playlist==null?"导入所选歌曲":"导入歌单 · "+playlist.Members.Count+" 首")){
                    sawPreview=true;
                    if(chooseStrict){
                        var top=(StackPanel)((DockPanel)grid.Children[1]).Children[0];
                        var modes=top.Children.OfType<System.Windows.Controls.Primitives.UniformGrid>().Single();
                        var radio=modes.Children.OfType<Border>().Select(b=>(RadioButton)b.Child).ToArray();
                        if(!modes.IsVisible || radio[0].IsChecked!=true || radio[1].IsChecked==true)failure="mode choice missing or wrong default";
                        radio[1].IsChecked=true;
                        dialog.UpdateLayout();
                        Verify.Draw(grid,"strict-sync.png",(int)grid.ActualWidth+46,(int)grid.ActualHeight+35);
                    }
                    choice=confirm?"确认导入":"取消";
                }else if(title=="操作完成"){
                    sawReminder=true;
                    if(!buttons.Any(btn=>Equals(btn.Content,"安全弹出")))failure="safe eject option missing";
                    choice="继续使用";
                }else{
                    var detail=grid.Children.OfType<ScrollViewer>().Select(x=>x.Content as TextBlock).FirstOrDefault();
                    failure="unexpected dialog "+title+" "+(detail==null?"":detail.Text);
                    dialog.Close();
                    frame.Continue=false;
                    return;
                }
                var button=buttons.FirstOrDefault(btn=>Equals(btn.Content,choice));
                if(button==null || DateTime.UtcNow>deadline){
                    failure="could not dismiss "+title;
                    dialog.Close();
                    frame.Continue=false;
                }else button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            }else if(ui.B("Import").IsEnabled){
                frame.Continue=false;
            }else if(DateTime.UtcNow>deadline){
                failure="transfer took too long";
                frame.Continue=false;
            }
        };
        timer.Start();
        try{
            window.Dispatcher.BeginInvoke(new Action(()=>{
                ui.B("Import").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            }),DispatcherPriority.Normal);
            Dispatcher.PushFrame(frame);
        }finally{
            timer.Stop();
            window.Close();
        }
        Check(failure==null,failure);
        Check(sawPreview==expectPreview && sawReminder==expectReminder,"unexpected transfer reminder behavior");
    }
    public static void Test(){
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        var e=Setup();
        var a=Make(e,"A-相同","keep");var b=Make(e,"B-封面","with-cover");
        var c=Make(e,"C-待移除","remove");var d=Make(e,"D-新歌","new");
        var oldB=Path.Combine(e.Root,b.Name);File.WriteAllText(oldB,"old-art");b.BeforeCoverHash=Engine.Hash(oldB);
        File.Copy(a.Output,Path.Combine(e.Root,a.Name));File.Copy(c.Output,Path.Combine(e.Root,c.Name));
        File.WriteAllText(Path.Combine(e.Root,"keep.txt"),"unrelated");
        var dev=new Device(e);var target=new List<Song>{a,b,d};
        var first=dev.Scan();
        using(var p=dev.Prepare(first,target,false,none,step)){
            Check(p.Same.Count==1 && p.Covers.Count==1 && p.New.Count==1 && p.Remove.Count==1 && p.Receive.Count==0,"plan classification");
            Check(p.Checked==3 && p.ReadBytes==first.Sum(x=>x.Size) && !Directory.Exists(p.Scratch),"first verification should not make copies");
            ConfirmView(e,p,"replace","sync-preview.png");
            Check(dev.Scan().Count==3 && File.Exists(Path.Combine(e.Root,c.Name)),"preview mutated device");
        }
        dev=new Device(e);
        var before=dev.Scan();
        using(var locked=new FileStream(Path.Combine(e.Root,a.Name),FileMode.Open,FileAccess.Read,FileShare.None))
        using(var p=dev.Prepare(before,target,false,none,step)){
            RequireNoRead(p);Check(p.New.Single()==d,"wrong new file");
            dev.Commit(p,none,step,Identify);
            Check(p.Written==1 && p.WrittenBytes==d.Bytes && p.Received==0 && p.Kept==2,"extra transfer");
            Check(!File.Exists(Path.Combine(e.Root,c.Name)) && Engine.Hash(oldB)==b.BeforeCoverHash,"cover-only item was changed");
        }
        dev=new Device(e);
        using(var p=dev.Prepare(dev.Scan(),target,false,none,step)){
            RequireNoRead(p);Check(p.NothingToDo,"repeat sync not empty");
            dev.Commit(p,none,step,Identify);
            Check(p.WrittenBytes==0 && p.Received==0,"repeat sync performed transfers");
            Console.WriteLine("Repeat sync across restart: 0 audio bytes read, 0 written; first sync changed 1 file only.");
        }
        using(var p=dev.Prepare(dev.Scan(),target,false,none,step)){
            p.IncludeCovers=true;
            dev.Commit(p,none,step,Identify);
            Check(p.Written==1 && p.WrittenBytes==b.Bytes && Engine.Hash(oldB)==b.OutputHash,"opt-in cover update");
        }
        var uploaded=new Device(e);
        var delete=uploaded.Scan().Where(x=>x.Name==a.Name).ToList();
        using(var locked=new FileStream(delete[0].Path,FileMode.Open,FileAccess.Read,FileShare.Delete))
        using(var p=uploaded.Prepare(delete,new List<Song>(),false,none,step)){
            RequireNoRead(p);Check(p.Receive.Count==0 && p.Remove.Count==1,"should only delete");
            bool blocked=false;
            try{uploaded.Commit(p,none,step,Identify);}catch(IOException){blocked=true;}
            Check(blocked && File.Exists(delete[0].Path),"unreadable old file should block deletion");
        }
        using(var p=uploaded.Prepare(delete,new List<Song>(),false,none,step)){
            uploaded.Commit(p,none,step,Identify);
            Check(p.ReadBytes==delete[0].Size && p.WrittenBytes==0 && p.Received==0 && !Directory.Exists(p.Scratch),"delete performed copies");
        }
        Check(!File.Exists(delete[0].Path) && File.Exists(a.Output),"wrong file removed");
        Console.WriteLine("Unreadable file protected; verified direct deletion without extra copies.");
        var onDevice=Path.Combine(e.Root,b.Name);File.WriteAllText(onDevice,"other-song");File.SetLastWriteTimeUtc(onDevice,DateTime.UtcNow.AddMinutes(-2));
        dev=new Device(e);
        using(var p=dev.Prepare(dev.Scan(),new List<Song>{b,d},false,none,step)){
            Check(p.Changed.Single()==b && p.Checked==1 && p.Receive.Count==1 && p.Pending.Count==1,"same-name same-size change was missed");
            Check(p.ReadBytes==b.Bytes,"change scan reread");
        }
        Check(File.ReadAllText(onDevice)=="other-song","preflight changed foreign file");
        var real=Path.Combine(path,"Generated test tone.mp3");
        Engine.Run(Path.Combine(Verify.Tools,"ffmpeg.exe"),
            "-nostdin -f lavfi -i sine=frequency=660:duration=1 -b:a 320k \""+real+"\"",none);
        string foreign=Path.Combine(e.Root,"未在仓库.mp3");File.Copy(real,foreign);
        e.Lib.Known[Engine.Hash(real)]=24;
        var one=dev.Scan().Where(x=>x.Name==Path.GetFileName(foreign)).ToList();
        using(var p=dev.Prepare(one,new List<Song>(),false,none,step)){
            Check(p.Pending.Count==1,"unknown should be buffered");
            dev.Commit(p,none,step,Identify);
            Check(p.ReadBytes==2*new FileInfo(real).Length && p.Received==1 && !File.Exists(foreign) && Engine.Hash(real)==Engine.Hash(Path.Combine(e.Converted,"未在仓库.mp3")),"missing song not recovered exactly once");
        }
        var del=dev.Scan().Where(x=>x.Name==d.Name).ToList();
        using(var p=dev.Prepare(del,new List<Song>(),false,none,step)){
            File.Delete(d.Output);
            bool refused=false;try{dev.Commit(p,none,step,Identify);}catch(IOException){refused=true;}
            Check(refused && File.Exists(del[0].Path),"missing local file should block deletion");
        }
        Check(File.ReadAllText(Path.Combine(e.Root,"keep.txt"))=="unrelated","nonmusic changed");
        Check(!Directory.EnumerateDirectories(e.Data,"transfer-*").Any(),"temporary files not cleaned");
        bool? dirty=false;
        var guarded=new Device(e,_=>dirty);
        var current=guarded.Scan().Where(item=>item.Name==b.Name).ToList();
        Check(current.Count==1,"missing fixture for volume protection");
        using(var planned=guarded.Prepare(current,new List<Song>(),false,none,step)){
            string original=Engine.Hash(current[0].Path);
            dirty=true;
            bool blocked=false;
            try{guarded.Commit(planned,none,step,Identify);}catch(IOException){blocked=true;}
            Check(blocked && !guarded.CanWrite && guarded.FileSystemDirty==true && Engine.Hash(current[0].Path)==original,
                "volume became dirty after confirmation");
            using(var read=guarded.Prepare(current,new List<Song>(),true,none,step)){
                Check(read.ReceiveOnly,"dirty volume must allow read-only recovery");
            }
            dirty=null;
            bool unknownBlocked=false;
            try{using(var unsafePlan=guarded.Prepare(current,new List<Song>(),false,none,step)){}}
            catch(IOException){unknownBlocked=true;}
            Check(unknownBlocked && !guarded.CanWrite && guarded.FileSystemDirty==null,"unknown volume status must block writes");
        }
        Console.WriteLine("Dirty or unverified volumes block changes; read-only recovery remains available.");
        var reminderSong=Make(e,"E-安全弹出提醒","new audio for completion");
        TestTransferReminder(e,reminderSong,false,true,false);
        Check(!File.Exists(Path.Combine(e.Root,reminderSong.Name)),"cancelled import wrote a file");
        TestTransferReminder(e,reminderSong,true,true,true);
        Check(Engine.Hash(Path.Combine(e.Root,reminderSong.Name))==reminderSong.OutputHash,"reminder interrupted import");
        TestTransferReminder(e,reminderSong,true,false,false);
        var playlist=e.Lib.CreatePlaylist("夜跑");
        e.Lib.AddToPlaylist(playlist,new[]{reminderSong.Name,a.Name});
        var untouched=Directory.GetFiles(e.Root).ToDictionary(x=>x,Engine.Hash);
        TestTransferReminder(e,a,false,true,false,playlist);
        Check(!File.Exists(Path.Combine(e.Root,a.Name)),"cancelling playlist import wrote a file");
        TestTransferReminder(e,a,true,true,true,playlist);
        Check(Engine.Hash(Path.Combine(e.Root,a.Name))==a.OutputHash,"whole playlist did not import new song");
        TestTransferReminder(e,a,true,false,false,playlist);
        Check(untouched.All(pair=>Engine.Hash(pair.Key)==pair.Value),"playlist import changed unrelated files");
        e.Lib.MoveInPlaylist(playlist,a.Name,-1);
        TestTransferReminder(e,a,false,true,false,playlist,true);
        TestTransferReminder(e,a,true,true,true,playlist,true);
        TestTransferReminder(e,a,true,false,false,playlist);
        Check(untouched.All(pair=>Engine.Hash(pair.Key)==pair.Value),"reorder changed unrelated files");
        TestOrderModes();
        Console.WriteLine("Confirmed playlist import, cancellation, selected subset, repeat sync and unrelated tracks OK.");
        Console.WriteLine("Safe eject reminder appears after transfer, with no prompt after cancellation or a no-op.");
        Console.WriteLine("Opt-in artwork, changed metadata, recovery of missing songs, cancel, local deletion race and unrelated file checks OK.");
    }
    static void TestOrderModes(){
        var folder=Path.Combine(path,"sequence");
        var root=Directory.CreateDirectory(Path.Combine(folder,"device")).FullName;
        var e=new Engine(Path.Combine(folder,"state"),Path.Combine(folder,"music"),Verify.Tools,root);
        var dev=new Device(e);
        Song a=Make(e,"Z-第一首","first"), b=Make(e,"A-第二首","second"), c=Make(e,"B-第三首","third");
        var original=new List<Song>{b,c};
        var playlist=new List<Song>{a,b,c};
        var extra=Path.Combine(root,"未选中.mp3");
        File.WriteAllText(extra,"do not touch");
        using(var plan=dev.Prepare(new List<DeviceSong>(),original,false,none,step)){
            Check(!plan.OfferOrderChoice && plan.Writes.SequenceEqual(original),"new songs must follow list");
            dev.Commit(plan,none,step,Identify);
        }
        Func<List<DeviceSong>> selected=()=>dev.Scan().Where(t=>t.Path!=extra).ToList();
        using(var plan=dev.Prepare(selected(),new List<Song>{b,c,a},false,none,step)){
            Check(!plan.OfferOrderChoice && plan.Writes.Single()==a,"known prefix should just append");
        }
        using(var plan=dev.Prepare(selected(),playlist,false,none,step)){
            Check(plan.OfferOrderChoice && plan.Writes.Single()==a && plan.Kept==2,"mixed quick writes wrong");
            plan.StrictOrder=true;
            Check(plan.Writes.SequenceEqual(playlist) && plan.Kept==0 && plan.Receive.Count==0,"mixed strict writes wrong");
            var cancel=new CancellationTokenSource();
            try{
                dev.Commit(plan,cancel.Token,(value,message)=>{if(message.Contains("校验写入"))cancel.Cancel();},Identify);
                throw new Exception("order cancellation ignored");
            }catch(OperationCanceledException){}
            Check(selected().Count==2 && !File.Exists(Path.Combine(root,a.Name)) && Directory.GetFiles(root).Length==3,"cancelled strict sync changed device");
        }
        using(var plan=dev.Prepare(selected(),playlist,false,none,step)){
            plan.StrictOrder=true;
            var order=new List<string>();
            dev.Commit(plan,none,(value,message)=>{
                if(!message.StartsWith("校验写入"))return;
                string part=Directory.GetFiles(root,".qt-*-"+(order.Count+1)+".part").Single();
                order.Add(playlist.Single(t=>t.OutputHash==Engine.Hash(part)).Name);
            },Identify);
            Check(order.SequenceEqual(playlist.Select(t=>t.Name)) && plan.Written==3,"copy sequence");
        }
        dev=new Device(e);
        using(var plan=dev.Prepare(selected(),playlist,false,none,step)){
            Check(!plan.OfferOrderChoice && plan.NothingToDo,"order did not persist");
            RequireNoRead(plan);
        }
        dev.ResetVerification();
        using(var plan=dev.Prepare(selected(),playlist,false,none,step)){
            Check(plan.OfferOrderChoice && plan.NothingToDo,"unrecorded order should offer strict without forcing writes");
        }
        using(var plan=dev.Prepare(selected(),new List<Song>{c,a},false,none,step)){
            Check(plan.OfferOrderChoice && plan.Remove.Single().Name==b.Name,"replace mode changed deletion scope");
            plan.StrictOrder=true;
            dev.Commit(plan,none,step,Identify);
            Check(plan.Written==2 && !File.Exists(Path.Combine(root,b.Name)) && File.Exists(b.Output),"strict replacement");
            Check(File.ReadAllText(extra)=="do not touch" && Directory.GetFiles(root).Length==3,"unrelated track or temp files");
        }
        Console.WriteLine("Ordered writes, recorded prefix, cancellation, unknown order, strict replacement and incremental repeat OK.");
    }
    static void RequireNoRead(SyncPlan p){Check(p.Checked==0 && p.ReadBytes==0,"unexpected device read");}
}
}
