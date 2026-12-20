using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using VB=Microsoft.VisualBasic.FileIO;
[assembly: AssemblyTitle("轻听")]
[assembly: AssemblyDescription("随身音乐管理")]
[assembly: AssemblyVersion("2.5.0.0")]
[assembly: AssemblyFileVersion("2.5.0.0")]
namespace QingTing {
public class Track : INotifyPropertyChanged {
    public Song Local; public DeviceSong Remote;
    public string Title {get;set;} public string Detail {get;set;} public string Hint {get;set;}
    public string Label {get;set;} public string Tail {get;set;}
    public string LabelFill {get;set;} public string LabelInk {get;set;}
    public string Tile {get;set;} public string TileInk {get;set;}
    BitmapSource artwork;
    public BitmapSource Cover {get{return artwork;}set{artwork=value;Notify("Cover");}}
    public string Path {get{return Local!=null ? Local.Output : Remote.Path;}}
    public string Name {get{return Local!=null ? Local.Name : Remote.Name;}}
    bool check, playing, liked;
    public bool CanLike {get{return Local!=null && !PickerRow;}}
    public bool PickerRow {get;set;}
    public bool Liked {get{return liked;}set{if(liked!=value){liked=value;Notify("Liked");}}}
    public event PropertyChangedEventHandler PropertyChanged;
    public Action Changed;
    void Notify(string key) {if(PropertyChanged!=null) PropertyChanged(this,new PropertyChangedEventArgs(key));}
    public bool Marked {get{return check;}set{if(value!=check){check=value;Notify("Marked");if(Changed!=null)Changed();}}}
    public string PlayGlyph {get{return playing ? "\uE71A":"\uE768";}}
    public bool Playing {get{return playing;}set{playing=value;Notify("PlayGlyph");Notify("Playing");}}
    public Track(Song s,DeviceSong d,int i) {
        Local=s;Remote=d;
        string stem=System.IO.Path.GetFileNameWithoutExtension(Name);
        int sep=stem.IndexOf(" - ",StringComparison.Ordinal);
        Title=sep<0 ? stem : stem.Substring(sep+3);
        string artist=sep<0 ? "" : stem.Substring(0,sep).Replace(",", "、")+"   ·   ";
        string fmt=System.IO.Path.GetExtension(Name).TrimStart('.').ToUpperInvariant();
        if(sep<0 && System.Text.RegularExpressions.Regex.IsMatch(stem,@"_\d{4}_\d{12}$"))
            Title=stem.Substring(0,stem.Length-18);
        Detail=artist+fmt+(s!=null && s.Rate>0?"  "+s.Rate+" kbps":"");
        Label=s==null?"":s.Gain<0?"待确认":(s.Gain==0?"0":"−"+s.Gain)+" dB";
        LabelFill=s==null?"Transparent":"#E7F6EF";LabelInk="#11715A";
        Tail=s==null?Engine.Size(d.Size):Engine.Time(s.Duration);
        Hint=Name+"\n"+Path+(s!=null?"\n"+Engine.Size(s.Bytes)+"   ·   "+Label:"");
        string[] tile={"#DDF4EA","#E8EFFD","#FAEEDB","#EDE7FB","#E3F1F3"};
        string[] ink={"#087F63","#415D9F","#9D6420","#7459A9","#357784"};
        Tile=tile[i%tile.Length];TileInk=ink[i%ink.Length];
    }
}
public partial class AppUI {
    public Window W;
    Engine eng;
    Device device;
    List<Track> local=new List<Track>(),remote=new List<Track>();
    List<Track> lv=new List<Track>(),rv=new List<Track>();
    MediaPlayer player=new MediaPlayer(); Track playing;
    CancellationTokenSource active;
    CancellationTokenSource localArt=new CancellationTokenSource(),remoteArt=new CancellationTokenSource();
    bool busy,group,modal,closed;
    string lastStatus="准备就绪";
    DispatcherTimer timer;
    public T C<T>(string name) where T:FrameworkElement {return (T)W.FindName(name);}
    public Button B(string n) {return C<Button>(n);}
    TextBlock T(string n){return C<TextBlock>(n);}
    TextBox Box(string n){return C<TextBox>(n);}
    CheckBox Check(string n){return C<CheckBox>(n);}
    void Show(string n,bool on){C<FrameworkElement>(n).Visibility=on?Visibility.Visible:Visibility.Collapsed;}
    void Click(string n,Action action) {B(n).Click+=delegate{if(!busy)action();};}
    static Brush BrushOf(string hex){return (Brush)new BrushConverter().ConvertFromString(hex);}
    public AppUI(Engine engine) {
        eng=engine;
        using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Main.xaml"))
            W=(Window)XamlReader.Load(stream);
        W.Width=Math.Min(W.Width,SystemParameters.WorkArea.Width-20);
        W.Height=Math.Min(W.Height,SystemParameters.WorkArea.Height-16);
        W.MinWidth=Math.Min(W.MinWidth,SystemParameters.WorkArea.Width-12);
        W.MinHeight=Math.Min(W.MinHeight,SystemParameters.WorkArea.Height-10);
        if(SystemParameters.WorkArea.Height<680 || SystemParameters.WorkArea.Width<940) W.WindowState=WindowState.Maximized;
        W.SizeChanged+=delegate{
            C<Viewbox>("CoverArt").Width=W.ActualWidth<1005?122:W.ActualWidth<1070?150:183;
            C<Viewbox>("Headphones").Height=W.ActualHeight<695?60:108;
            ArrangePlaylists();
        };
        W.Closing+=delegate(object sender,CancelEventArgs a){
            if(busy) {a.Cancel=true;SetStatus("任务正在进行，完成后可关闭。也可以先取消任务。");return;}
            closed=true;localArt.Cancel();remoteArt.Cancel();if(timer!=null)timer.Stop();Stop();eng.Save();
        };
        DescribeSettings();Click("SelectDrive",Configure);Click("Settings",Configure);
        Click("Originals",ShowOriginals);
        Click("AddFiles",Choose); Click("AddFolder",ChooseFolder);Click("Cloud",Cloud);
        Click("OpenLocal",delegate{Directory.CreateDirectory(eng.Converted);Process.Start(new ProcessStartInfo(eng.Converted){UseShellExecute=true});});
        Click("ReloadLocal",delegate{Work(ct=>{eng.SyncWarehouse(true);return "音乐仓库已刷新";},false,null);});
        Click("Help",Help);Click("Refresh",delegate{RefreshDevice(true);});
        Click("EjectDevice",EjectDevice);
        Click("Recode",Recode);Click("LocalDelete",Forget);
        Click("Import",delegate{Transfer("import");}); Click("Replace",delegate{Transfer("replace");});
        Click("Backup",delegate{Transfer("receive");}); Click("Delete",delegate{Transfer("delete");});
        SetupWait();
        B("StopPlay").Click+=delegate{Stop();};
        WirePlaylists();
        Click("Less",delegate{SetGain(eng.Lib.Gain-1);});
        Click("More",delegate{SetGain(eng.Lib.Gain+1);});
        Click("Reset",delegate{SetGain(24);SetRate(320);});
        Click("Rate",delegate{
            var menu=new ContextMenu{PlacementTarget=B("Rate"),Placement=PlacementMode.Bottom};
            foreach(int kbps in new[]{320,256,192,128}) {
                int k=kbps;var it=new MenuItem{Header=kbps+" kbps",IsChecked=eng.Lib.Rate==kbps};
                it.Click+=delegate{SetRate(k);};menu.Items.Add(it);
            }
            menu.IsOpen=true;
        });
        C<Slider>("Gain").ValueChanged+=delegate{SetGain((int)Math.Round(C<Slider>("Gain").Value));};
        Box("GainText").LostKeyboardFocus+=delegate{CommitGain();};
        Box("GainText").KeyDown+=delegate(object sender,KeyEventArgs e){if(e.Key==Key.Enter){CommitGain();Keyboard.ClearFocus();e.Handled=true;}};
        SetGain(eng.Lib.Gain);SetRate(eng.Lib.Rate);
        Box("LocalSearch").TextChanged+=delegate{Filter(true);};
        Box("DeviceSearch").TextChanged+=delegate{Filter(false);};
        Click("DeviceSearchButton",delegate{Show("DeviceSearchBox",true);Box("DeviceSearch").Focus();});
        Click("CloseSearch",delegate{Box("DeviceSearch").Clear();Show("DeviceSearchBox",false);});
        foreach(bool l in new[]{true,false}) {
            bool left=l;
            var all=Check(left?"LocalAll":"DeviceAll");
            all.Click+=delegate{group=true;foreach(var a in left?lv:rv) a.Marked=all.IsChecked==true;group=false;Update();};
            var list=C<ListBox>(left?"LocalList":"DeviceList");
            list.AddHandler(ButtonBase.ClickEvent,new RoutedEventHandler(delegate(object o,RoutedEventArgs e){
                var btn=e.OriginalSource as Button;
                if(btn==null || busy)return;
                var track=btn.DataContext as Track;
                if((string)btn.Tag=="Play") Play(track);
                if(left && (string)btn.Tag=="Like" && track!=null)ToggleFavorite(track);
            }));
            list.PreviewMouseLeftButtonDown+=delegate(object o,MouseButtonEventArgs e) {
                if(busy)return;
                var src=e.OriginalSource as DependencyObject;
                while(src!=null && src!=list){
                    if(src is ButtonBase) return;
                    if(src is ListBoxItem) {
                        var item=((ListBoxItem)src).DataContext as Track;
                        if(item!=null){
                            if(left)BeginRowGesture(item,e);else item.Marked=!item.Marked;
                            e.Handled=true;
                        }
                        return;
                    }
                    src=VisualTreeHelper.GetParent(src);
                }
            };
            list.PreviewKeyDown+=delegate(object o,KeyEventArgs e){
                if(e.Key==Key.Space && list.SelectedItem is Track){var a=(Track)list.SelectedItem;a.Marked=!a.Marked;e.Handled=true;}
                if(e.Key==Key.A && Keyboard.Modifiers==ModifierKeys.Control){group=true;foreach(var x in left?lv:rv)x.Marked=true;group=false;Update();e.Handled=true;}
            };
        }
        W.PreviewDragOver+=delegate(object o,DragEventArgs e) {
            bool accept=!busy && !modal && e.Data.GetDataPresent(DataFormats.FileDrop);
            e.Effects=accept?DragDropEffects.Copy:DragDropEffects.None;
            if(accept)T("DragText").Text="松开后降低 "+eng.Lib.Gain+" dB，转成 MP3 入库";
            Show("DragMask",accept);e.Handled=true;
        };
        W.PreviewDragLeave+=delegate{Show("DragMask",false);};
        W.PreviewDrop+=delegate(object o,DragEventArgs e) {
            Show("DragMask",false);e.Handled=true;
            if(!busy && e.Data.GetDataPresent(DataFormats.FileDrop)) Add((string[])e.Data.GetData(DataFormats.FileDrop));
        };
        W.PreviewKeyDown+=delegate(object o,KeyEventArgs e){
            if(e.Key==Key.Escape && pressedRow!=null){CancelRowGesture();e.Handled=true;return;}
            if(e.Key==Key.Escape) {Show("DragMask",false); Stop(); Box("DeviceSearch").Clear();Show("DeviceSearchBox",false);}
            if(e.Key==Key.F5 && !busy) {eng.SyncWarehouse();BuildLocal(null);RefreshDevice(true);}
        };
        player.MediaEnded+=delegate{PlayAt(queueIndex+1);};
        player.MediaFailed+=delegate{Stop();SetStatus("试听失败，请检查文件或设备连接。");};
        BuildLocal(null);
        SetStatus((String.IsNullOrEmpty(eng.Notice)?"仓库共 "+local.Count+" 首":eng.Notice)+"   ·   新添加的歌曲将降低 "+eng.Lib.Gain+" dB");
        if(local.Any(t=>t.Local.Gain<0))SetStatus("有 "+local.Count(t=>t.Local.Gain<0)+" 首歌缺少降幅记录，选中后点「调整降幅」确认");
        RefreshDevice(false);
        timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(3)};
        timer.Tick+=delegate{
            if(busy || modal || closed)return;
            if(playing==null && CheckOriginals())return;
            try{
                if(device!=null){device.Check();return;}
                eng.ResolveDevice();
                if(Directory.Exists(eng.Root))RefreshDevice(false);
            }catch(IOException){RefreshDevice(false);}catch(UnauthorizedAccessException){RefreshDevice(false);}
        };
        timer.Start();
    }
    void CommitGain(){int v; SetGain(int.TryParse(Box("GainText").Text,out v)?v:eng.Lib.Gain);}
    void SetGain(int value){
        value=Math.Max(0,Math.Min(48,value));eng.Lib.Gain=value;
        C<Slider>("Gain").Value=value;Box("GainText").Text=value.ToString();
        if(timer!=null && !busy) SetStatus("新添加的歌曲将降低 "+value+" dB   ·   已入库歌曲可勾选后调整降幅");
    }
    void SetRate(int value){eng.Lib.Rate=value;T("RateLabel").Text=value+" kbps";}
    void SetStatus(string value){lastStatus=value;T("Status").Text=value;T("Status").ToolTip=value;}
    void Stop(){
        player.Close();if(playing!=null)playing.Playing=false;playing=null;
        queue.Clear();queueIndex=-1;Show("Transport",false);T("Status").Text=lastStatus;
    }
    void Play(Track item){
        if(item==null)return;
        if(playing==item){Stop();return;}
        if(currentPlaylist!=null && lv.Contains(item))StartQueue(lv.SkipWhile(t=>t!=item));
        else StartQueue(new[]{item});
    }
    async void LoadCover(Track track,Song match,CancellationToken token){
        string source=match==null?track.Path:match.Output;
        string fallback=match==null?null:match.Source;
        var cover=await Artwork.Get(eng,source,fallback,token);
        if(!token.IsCancellationRequested && !closed)await W.Dispatcher.InvokeAsync(new Action(delegate{track.Cover=cover;}));
    }
    void BuildLocal(IEnumerable<string> selection) {
        if(playing!=null && playing.Local!=null)Stop();
        if(!eng.Lib.Playlists.Contains(currentPlaylist))currentPlaylist=null;
        var selected=new HashSet<string>(selection??local.Where(x=>x.Marked).Select(x=>x.Name),StringComparer.OrdinalIgnoreCase);
        local=eng.Lib.Songs.Where(s=>!String.IsNullOrEmpty(s.Output)).Select((s,i)=>new Track(s,null,i){Marked=selected.Contains(s.Name),Changed=Update}).ToList();
        localArt.Cancel();localArt=new CancellationTokenSource();
        foreach(var row in local) LoadCover(row,row.Local,localArt.Token);
        RefreshPlaylists();
        Filter(true);
    }
    public void RefreshDevice(bool explicitRefresh) {
        remoteArt.Cancel();remoteArt=new CancellationTokenSource();
        if(playing!=null && playing.Remote!=null)Stop();
        var marked=new HashSet<string>(remote.Where(r=>r.Marked).Select(x=>x.Name),StringComparer.OrdinalIgnoreCase);
        remote.Clear();device=null;
        bool unbound=eng.Options!=null && String.IsNullOrEmpty(eng.Options.TargetId);
        try {
            eng.ResolveDevice();
            if(!Directory.Exists(eng.Root))throw new IOException(unbound?"请先点击「选设备」":"已选设备未连接，请连接后刷新。");
            var d=new Device(eng);
            if(explicitRefresh)d.ResetVerification();
            var files=d.Scan();
            remote=files.Select((s,i)=>new Track(null,s,i){Marked=marked.Contains(s.Name),Changed=Update}).ToList();
            var drive=new DriveInfo(Path.GetPathRoot(eng.Root));
            T("Space").Text="可用 "+Engine.Size(drive.AvailableFreeSpace)+" / "+Engine.Size(drive.TotalSize);
            device=d;if(explicitRefresh)SetStatus("已读取 "+CurrentDrive+" 根目录，共 "+remote.Count+" 首");
            if(!d.CanWrite)SetStatus(d.WriteBlockMessage);
            else if(!String.IsNullOrEmpty(d.RecoveryNotice))SetStatus(d.RecoveryNotice);
            foreach(var row in remote) {
                string lastDigest=d.Known(row.Remote);
                var match=local.FirstOrDefault(t=>lastDigest!=null
                    ? (lastDigest==t.Local.OutputHash || lastDigest==t.Local.BeforeCoverHash)
                    : (String.Equals(t.Name,row.Name,StringComparison.OrdinalIgnoreCase) && (t.Local.Bytes==row.Remote.Size || !String.IsNullOrEmpty(t.Local.BeforeCoverHash))));
                if(match!=null && match.Cover!=null)row.Cover=match.Cover;
                else if(match!=null)LoadCover(row,match.Local,remoteArt.Token);
                else if(lastDigest==null)LoadCover(row,null,remoteArt.Token);
            }
        } catch(Exception ex) { T("Space").Text="容量未知"; if(explicitRefresh || Directory.Exists(eng.Root))SetStatus(ex.Message); }
        bool online=device!=null;
        bool blocked=online && !device.CanWrite;
        T("DriveStatus").Text=online?CurrentDrive+"  ·  "+(blocked?(device.FileSystemDirty==true?"待修复":"待检查"):remote.Count+" 首"):unbound?"未选择设备":"设备离线";
        T("DriveStatus").ToolTip=blocked?device.WriteBlockMessage:null;
        T("DriveStatus").Foreground=BrushOf(blocked?"#935D22":online?"#006B56":"#5F7479");
        C<Border>("DrivePill").Background=BrushOf(blocked?"#FFF1DB":online?"#E1F6EB":"#EDF2F3");
        C<System.Windows.Shapes.Ellipse>("Dot").Fill=BrushOf(blocked?"#B5722B":online?"#09A575":"#86989B");
        Filter(false);
    }
    void Filter(bool left){
        string key=Box(left?"LocalSearch":"DeviceSearch").Text.Trim();
        var rows=(left?scope:remote).Where(x=>x.Name.IndexOf(key,StringComparison.OrdinalIgnoreCase)>=0).ToList();
        if(left) {
            lv=rows; Show("LocalHint",key=="");Show("EmptyLocal",lv.Count==0);T("LocalCount").Text=scope.Count.ToString();
            Show("EmptyPick",currentPlaylist!=null && key=="" && local.Count>0);
            T("NoLocal").Text=key!=""?"没有匹配的歌曲":local.Count==0?"拖入歌曲，开始建立音乐仓库":
                currentPlaylist==Favorites?"在歌曲旁点爱心，收藏喜欢的音乐":"歌单里还没有歌曲";
            T("PlayAllText").Text=key==""?"播放全部":"播放结果";
        } else {
            rv=rows;Show("EmptyDevice",rv.Count==0);
            T("EmptyTitle").Text=device==null?(eng.Options!=null && String.IsNullOrEmpty(eng.Options.TargetId)?"选择音乐设备":"等待连接设备"):(remote.Count==0?"设备里还没有歌曲":"没有匹配的歌曲");
            T("EmptyHint").Text=device==null?(eng.Options!=null && String.IsNullOrEmpty(eng.Options.TargetId)?"点击右上方的「选设备」绑定耳机或播放器":"连接已选设备，或点击「选设备」更换"):(remote.Count==0?"在左侧仓库勾选歌曲，再点「导入所选」":"换个关键词试试");
        }
        C<ListBox>(left?"LocalList":"DeviceList").ItemsSource=rows;Update();
    }
    void Update(){
        if(group)return;
        int n=scope.Count(x=>x.Marked),m=remote.Count(x=>x.Marked);
        T("LocalSelected").Text="已选 "+n+" 首";T("DeviceSelected").Text="已选 "+m+" 首";
        foreach(bool l in new[]{true,false}){
            var rows=l?lv:rv;int count=rows.Count(x=>x.Marked);
            var box=Check(l?"LocalAll":"DeviceAll");box.IsEnabled=!busy && rows.Count>0;
            box.IsChecked=count==0?(bool?)false:(count==rows.Count?(bool?)true:null);
        }
        B("LocalDelete").IsEnabled=!busy && currentPlaylist==null && n>0;
        foreach(string b in new[]{"Recode","AddToPlaylist","RemoveFromPlaylist"})B(b).IsEnabled=!busy && n>0;
        B("PlayAll").IsEnabled=!busy && lv.Count>0;
        bool canWrite=device!=null && device.CanWrite;
        bool whole=CanImportPlaylist && n==0;
        B("Import").IsEnabled=!busy && canWrite && (n>0 || whole);
        B("Replace").IsEnabled=!busy && canWrite && n>0;
        B("Delete").IsEnabled=!busy && canWrite && m>0;
        B("Backup").IsEnabled=!busy && device!=null && m>0;
        B("EjectDevice").IsEnabled=!busy && device!=null;
        B("DeviceSearchButton").IsEnabled=!busy && device!=null;
        T("ImportText").Text=n>0?"导入所选 ("+n+")":whole?"导入歌单":"导入所选";
        B("Import").ToolTip=whole?"导入歌单中的 "+scope.Count+" 首，保留设备上其他歌曲":"将勾选的歌曲导入设备，保留其他歌曲";
    }
    void Working(bool on) {
        B("Originals").IsEnabled=!on;
        busy=on; if(on){CancelRowGesture();Stop();}
        foreach(string n in new[]{"AddFiles","AddFolder","Cloud","Gain","GainText","Less","More","Rate","Reset","Refresh","ReloadLocal","Settings","SelectDrive","LocalList","DeviceList","LocalSearch","DeviceSearch","Help"}) C<FrameworkElement>(n).IsEnabled=!on;
        foreach(string name in new[]{"PlaylistRail","PlaylistChooser","NewCompactButton","PlaylistMore","PickSongs","EmptyPick"})C<FrameworkElement>(name).IsEnabled=!on;
        Show("Progress",on);Show("Cancel",on);Show("BottomHint",!on);
        B("Cancel").IsEnabled=true;C<ProgressBar>("Progress").Value=0;
        Update();
    }
    async void Work(Func<CancellationToken,string> job,bool refresh,Func<IEnumerable<string>> after,Action<string> onSuccess=null,string caption=null) {
        if(busy)return;
        active=new CancellationTokenSource();Working(true);
        compactWait=false;BeginWait(caption??"");
        string status="",error=null;
        bool succeeded=false;
        try {
            status=await Task.Run(()=>job(active.Token));
            succeeded=true;
        }
        catch(OperationCanceledException){status="操作已取消，已完成的入库文件仍在音乐仓库。";}
        catch(Exception ex){status="本次操作未完成";error=ex.Message;}
        finally{
            EndWait();active.Dispose();active=null;
            eng.Lib.Songs.RemoveAll(s=>String.IsNullOrEmpty(s.Output));
            try{eng.Save();}catch(Exception e){error=e.Message;}
            var selection=after==null?null:after();
            if(selection!=null && selection.Any()){currentPlaylist=null;Box("LocalSearch").Clear();}
            BuildLocal(selection);
            if(refresh)RefreshDevice(false);Working(false);SetStatus(status);
        }
        if(error!=null)Prompt("未完成操作",error,"知道了",false,false);
        else if(succeeded && onSuccess!=null)onSuccess(status);
    }
    void Choose(){
        var dialog=new OpenFileDialog{Title="选择要转换的音频或视频",Multiselect=true,CheckFileExists=true,Filter="音频和视频|*.mp3;*.flac;*.m4a;*.wav;*.ogg;*.opus;*.aac;*.wma;*.ape;*.aif;*.aiff;*.m4b;*.ac3;*.amr;*.wv;*.mka;*.mp4;*.mkv;*.mov;*.avi;*.webm;*.ts;*.av3a;*.dff;*.dsf|所有文件|*.*"};
        if(Directory.Exists(CloudPath))dialog.InitialDirectory=CloudPath;
        if(dialog.ShowDialog(W)==true) Add(dialog.FileNames);
    }
    void ChooseFolder(){
        using(var dlg=new System.Windows.Forms.FolderBrowserDialog{Description="选择音频文件夹（包含子文件夹）",ShowNewFolderButton=false,SelectedPath=Directory.Exists(CloudPath)?CloudPath:Environment.GetFolderPath(Environment.SpecialFolder.MyMusic)}){
            if(dlg.ShowDialog()==System.Windows.Forms.DialogResult.OK) Add(new[]{dlg.SelectedPath});
        }
    }

    public static IEnumerable<string> Expand(string input) {
        if(File.Exists(input)) {yield return input;yield break;}
        if(!Directory.Exists(input)) yield break;
        var todo=new Stack<string>(); todo.Push(input);
        while(todo.Count>0){
            string dir=todo.Pop(); string[] files,sub;
            try{files=Directory.GetFiles(dir);sub=Directory.GetDirectories(dir);}
            catch(UnauthorizedAccessException){continue;}catch(IOException){continue;}
            foreach(string file in files) if(Engine.Supported(file) || IsNcm(file))yield return file;
            foreach(string s in sub){
                FileAttributes at=File.GetAttributes(s);
                if((at&(FileAttributes.ReparsePoint|FileAttributes.Hidden|FileAttributes.System))==0)todo.Push(s);
            }
        }
    }
    static bool IsNcm(string f) {return Path.GetExtension(f).Equals(".ncm",StringComparison.OrdinalIgnoreCase);}
    public void Add(string[] inputs) {
        if(busy || inputs==null || inputs.Length==0)return;
        CommitGain();
        var picked=new List<string>(); var issues=new List<string>();
        int gain=eng.Lib.Gain,rate=eng.Lib.Rate;
        SetStatus("正在读取音乐文件…");
        Work(ct=>{
            var files=inputs.SelectMany(p=>File.Exists(p)?new[]{p}:Expand(p).Where(f=>!Disk.Inside(f,eng.Originals)))
                .Where(f=>!f.EndsWith(".lrc",StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if(files.Count==0)throw new IOException("未找到可转换的音频。可直接拖入文件，或从原曲目录中选择。");
            int ok=0,reused=0,idx=0;
            int ncm=files.RemoveAll(IsNcm);
            if(files.Count==0 && ncm>0)throw new IOException("这 "+ncm+" 首是网易云会员专用 NCM 格式。请使用可在其他播放器播放的普通音频版本。歌词文件不包含音频。");
            foreach(string file in files) {
                ct.ThrowIfCancellationRequested();
                string name=Path.GetFileName(file);
                int position=idx++;
                string note="第 "+idx+" / "+files.Count+" 首    "+name;
                Progress((double)position/files.Count,note);
                Song s=null;
                try{
                    if(Disk.Inside(file,eng.Root)){
                        throw new IOException("请在右侧勾选设备歌曲，点「收回仓库」。");
                    }
                    s=eng.Register(file);
                    if(s.Output!=null && File.Exists(s.Output) && Engine.Hash(s.Output)==s.OutputHash) {reused++;}
                    else {
                        eng.ConvertSong(s,gain,rate,ct,x=>Progress((position+x)/files.Count,note));
                        eng.Lib.Songs.Remove(s);eng.Lib.Songs.Insert(0,s);eng.Save();ok++;
                    }
                    if(!picked.Contains(s.Name)) picked.Add(s.Name);
                }catch(OperationCanceledException){throw;}
                catch(Exception e){
                    if(s!=null && s.Output==null)eng.Lib.Songs.Remove(s);
                    issues.Add(name+"\n"+e.Message);
                }
            }
            string msg="已入库 "+ok+" 首"+(reused>0?"   ·   已有 "+reused+" 首，已跳过重复转换":"")+(ncm>0?"   ·   另有 "+ncm+" 首 NCM 需普通音频版":"");
            if(issues.Count>0)throw new IOException(msg+"   ·   "+issues.Count+" 首未成功\n\n"+String.Join("\n\n",issues.Take(12)));
            return msg+"   ·   可以勾选歌曲导入设备";
        },false,()=>picked,caption:"正在转换入库");
    }
    void Recode(){AdjustSelected(scope.Where(x=>x.Marked).Select(x=>x.Local).ToList());}
    void Forget(){
        if(currentPlaylist!=null)return;
        var chosen=local.Where(x=>x.Marked).Select(x=>x.Local).ToList();
        if(chosen.Count==0 || !Prompt("移出仓库 "+chosen.Count+" 首","这些 MP3 将移到 Windows 回收站，并从所有歌单里移除。设备上的歌曲和仓库外的原始文件将保留。\n\n"+Names(chosen.Select(s=>s.Name)),"移到回收站",true,true))return;
        Stop();
        foreach(var s in chosen){
            if(!String.Equals(Path.GetDirectoryName(Path.GetFullPath(s.Output)),eng.Converted,StringComparison.OrdinalIgnoreCase) || !s.Name.EndsWith(".mp3",StringComparison.OrdinalIgnoreCase))throw new IOException("仓库路径错误。");
            if(File.Exists(s.Output)) VB.FileSystem.DeleteFile(s.Output,VB.UIOption.OnlyErrorDialogs,VB.RecycleOption.SendToRecycleBin,VB.UICancelOption.ThrowException);
            eng.Lib.Songs.Remove(s);
        }
        eng.Save();BuildLocal(null);SetStatus("已从仓库移出 "+chosen.Count+" 首");
    }
    string Names(IEnumerable<string> names){return String.Join("\n",names.Select(s=>"·  "+s));}
    static string Amount(long bytes) {return bytes==0?"0 B":Engine.Size(bytes);}
    static string WriteAmount(List<Song> songs){
        return songs.Count==0?"无需写入":"写入 "+songs.Count+" 首  ·  "+Amount(songs.Sum(s=>s.Bytes));
    }
    RadioButton ModeCard(string name,string title,string hint,out TextBlock amount){
        var body=new StackPanel{Margin=new Thickness(6,0,0,0)};
        body.Children.Add(new TextBlock{Text=title,FontSize=14,FontWeight=FontWeights.DemiBold,Foreground=BrushOf("#173B37")});
        body.Children.Add(new TextBlock{Text=hint,FontSize=12,Foreground=BrushOf("#526D69"),Margin=new Thickness(0,3,0,6)});
        amount=new TextBlock{FontSize=12,FontWeight=FontWeights.DemiBold,Foreground=BrushOf("#006B57")};
        body.Children.Add(amount);
        var radio=new RadioButton{Name=name,Content=body,GroupName="OrderMode",Cursor=Cursors.Hand,VerticalContentAlignment=VerticalAlignment.Center};
        System.Windows.Automation.AutomationProperties.SetName(radio,title);
        return radio;
    }
    Border ModeFrame(RadioButton mode){
        var frame=new Border{CornerRadius=new CornerRadius(9),BorderThickness=new Thickness(1),Child=mode,Padding=new Thickness(13,10,8,10),Cursor=Cursors.Hand};
        Action paint=delegate{
            bool chosen=mode.IsChecked==true;
            frame.Background=BrushOf(chosen?"#EAF7F2":"#FFFFFF");
            frame.BorderBrush=BrushOf(chosen?"#008269":"#D5E4E0");
        };
        mode.Checked+=delegate{paint();};mode.Unchecked+=delegate{paint();};
        frame.MouseLeftButtonUp+=delegate{mode.IsChecked=true;};
        paint();return frame;
    }
    public bool ConfirmSync(SyncPlan plan,string kind){
        bool inbound=kind=="receive",delete=kind=="delete",replace=kind=="replace";
        string title=inbound?"收回到音乐仓库":delete?"从设备删除 "+plan.Remove.Count+" 首":replace?"替换设备中的音乐":kind=="playlist"?"导入歌单 · "+plan.Wanted.Count+" 首":"导入所选歌曲";
        string intro=inbound?"只收回仓库里缺少的歌曲，设备中的歌曲保留。":
            delete?"仓库已有的歌曲直接从设备删除。缺少的先收回，确认成功后再删除。":
            replace?"设备根目录将从 "+plan.Old.Count+" 首变为 "+plan.Wanted.Count+" 首。未选中的旧歌会移除，其他文件和子文件夹保留。":
            "本次导入 "+plan.Wanted.Count+" 首，保留设备中的其他歌曲。";
        intro="目标   "+CurrentDrive+"    "+intro;
        if(plan.Remove.Count+plan.Changed.Count+plan.Covers.Count>0)
            intro+=" 删除或覆盖前会核对内容，发现变动将停止。";
        var sections=new List<string>();
        if(plan.Receive.Count>0)sections.Add((inbound?"收回仓库":"先收回仓库")+"  ·  "+plan.Receive.Count+" 首\n"+Names(plan.Receive.Select(d=>d.Name)));
        if(plan.Remove.Count>0)sections.Add("从设备删除  ·  "+plan.Remove.Count+" 首\n"+Names(plan.Remove.Select(d=>d.Name)));
        if(plan.Changed.Count>0)sections.Add("更新同名曲目  ·  "+plan.Changed.Count+" 首\n"+Names(plan.Changed.Select(s=>s.Name)));
        var quickOnly=new List<string>();
        if(plan.New.Count>0)quickOnly.Add("新增  ·  "+plan.New.Count+" 首\n"+Names(plan.New.Select(s=>s.Name)));
        if(plan.Covers.Count>0)quickOnly.Add("仅封面不同  ·  "+plan.Covers.Count+" 首\n"+Names(plan.Covers.Select(s=>s.Name)));
        bool mightChoose=plan.OfferOrderChoice || (plan.Covers.Count>0 && plan.Wanted.Count>1);
        Grid grid;var w=Dialog(title,574,mightChoose?595:Math.Min(605,360+sections.Concat(quickOnly).Sum(s=>s.Split('\n').Length+1)*23),out grid);
        var panel=new DockPanel();Grid.SetRow(panel,1);grid.Children.Add(panel);
        var top=new StackPanel();DockPanel.SetDock(top,Dock.Top);panel.Children.Add(top);
        top.Children.Add(new TextBlock{Text=intro,TextWrapping=TextWrapping.Wrap,LineHeight=21,Foreground=BrushOf("#496461"),Margin=new Thickness(0,0,0,12)});
        TextBlock quickSize,strictSize;
        var quick=ModeCard("Quick","快捷导入","保留相同歌曲的位置，少复制",out quickSize);
        var strict=ModeCard("Strict","严格顺序","本次选曲全部按列表顺序重写",out strictSize);
        var modes=new UniformGrid{Columns=2,Rows=1,Margin=new Thickness(0,0,0,10)};
        var left=ModeFrame(quick);left.Margin=new Thickness(0,0,5,0);
        var right=ModeFrame(strict);right.Margin=new Thickness(5,0,0,0);
        modes.Children.Add(left);modes.Children.Add(right);top.Children.Add(modes);
        quick.IsChecked=true;
        strictSize.Text=WriteAmount(plan.Wanted);
        var summary=new TextBlock{FontWeight=FontWeights.DemiBold,Foreground=BrushOf("#056850"),FontSize=14,TextWrapping=TextWrapping.Wrap,LineHeight=23};
        top.Children.Add(new Border{Background=BrushOf("#EAF7F2"),CornerRadius=new CornerRadius(9),Padding=new Thickness(12,9,12,9),Child=summary});
        var covers=new CheckBox{Content="同时更新 "+plan.Covers.Count+" 首的封面（需重传 "+Amount(plan.Covers.Sum(s=>s.Bytes))+"）",Margin=new Thickness(0,14,0,1)};
        if(plan.Covers.Count>0)top.Children.Add(covers);
        var details=new TextBlock{LineHeight=23,TextWrapping=TextWrapping.Wrap,Foreground=BrushOf("#425C5D"),Margin=new Thickness(0,0,12,0)};
        var scroll=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Margin=new Thickness(0,15,0,0),Content=details};
        panel.Children.Add(scroll);
        var footer=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,15,0,0)};
        Grid.SetRow(footer,2);grid.Children.Add(footer);
        var cancel=DialogButton("取消",()=>w.DialogResult=false,false,false);cancel.IsCancel=true;footer.Children.Add(cancel);
        var confirm=DialogButton(inbound?"确认收回":delete?"确认删除":replace?"确认替换":"确认导入",()=>w.DialogResult=true,true,plan.Remove.Count>0);
        footer.Children.Add(confirm);
        Action update=delegate{
            plan.IncludeCovers=covers.IsChecked==true;
            bool choose=plan.OfferOrderChoice;
            modes.Visibility=choose?Visibility.Visible:Visibility.Collapsed;
            plan.StrictOrder=choose && strict.IsChecked==true;
            quickSize.Text=WriteAmount(plan.QuickWrites);
            covers.Visibility=plan.StrictOrder?Visibility.Collapsed:Visibility.Visible;
            var writes=plan.Writes;
            var back=plan.Receive.Count;
            var direct=plan.Remove.Count(d=>!plan.Receive.Contains(d));
            string returning="收回 "+back+" 首"+(back>0?"（"+Amount(plan.Receive.Sum(d=>d.Size))+"）":"");
            summary.Text=inbound?returning+"    ·    已有 "+(plan.Old.Count-back)+" 首，跳过":
                delete?"直接删除 "+direct+" 首    ·    "+(back>0?"先"+returning+"再删除":"无需复制"):
                "保留 "+plan.Kept+" 首    ·    写入 "+writes.Count+" 首（"+Amount(writes.Sum(s=>s.Bytes))+"）    ·    删除 "+plan.Remove.Count+" 首"+
                (back>0?"\n先"+returning:"");
            var preview=new List<string>(sections);
            if(!plan.StrictOrder)preview.AddRange(quickOnly);
            if(plan.StrictOrder){
                summary.Text+="\n"+(plan.Covers.Count>0?"同时更新封面。":"")+"适合先写入、先播放的耳机。"+(replace?"":"其他歌曲保留在原位。");
                preview.Add("写入顺序  ·  "+writes.Count+" 首\n"+String.Join("\n",writes.Select((s,i)=>(i+1)+".  "+s.Name)));
            }else if(choose){
                summary.Text+="\n"+(plan.NothingToDo?"歌曲已齐。需要重新排序时，请选「严格顺序」。":"已有歌曲保留原位置，播放顺序可能与列表不同。");
                if(preview.Count==0)preview.Add("按当前列表重新写入时的顺序\n"+String.Join("\n",plan.Wanted.Select((s,i)=>(i+1)+".  "+s.Name)));
            }
            details.Text=String.Join("\n\n",preview);scroll.ScrollToTop();
            confirm.Content=choose && plan.NothingToDo?"保留原顺序":inbound?"确认收回":delete?"确认删除":replace?"确认替换":"确认导入";
            confirm.IsEnabled=choose || !plan.NothingToDo;
        };
        quick.Checked+=delegate{update();};strict.Checked+=delegate{update();};
        covers.Click+=delegate{update();};update();modal=true;
        try{return w.ShowDialog()==true;}finally{modal=false;}
    }
    void Transfer(string kind){
        if(busy || device==null)return;
        var dev=device;
        bool inbound=kind=="receive", delete=kind=="delete", replace=kind=="replace";
        if(!inbound && !dev.CanWrite){SetStatus(dev.WriteBlockMessage);return;}
        var add=(inbound || delete)?new List<Song>():SongsToSend(kind=="import");
        if(kind=="import" && add.Count>0 && !scope.Any(t=>t.Marked))kind="playlist";
        var incoming=new HashSet<string>(add.Select(x=>x.Name),StringComparer.OrdinalIgnoreCase);
        if(replace){
            var fresh=dev.Scan();
            if(fresh.Count!=remote.Count || remote.Any(x=>!x.Remote.Unchanged())){
                RefreshDevice(false);SetStatus("设备曲目已发生变化，请核对后重新替换。");return;
            }
        }
        var existing=remote.Where(x=>replace || ((inbound || delete)?x.Marked:incoming.Contains(x.Name))).Select(x=>x.Remote).ToList();
        if((inbound || delete)?existing.Count==0:add.Count==0)return;
        remoteArt.Cancel();
        SetStatus("正在核对曲目，完成后将显示操作清单…");
        bool changedDeviceOrWarehouse=false;
        Work(ct=>{
            using(var plan=dev.Prepare(existing,add,inbound,ct,Progress)){
                if(plan.NothingToDo && plan.Covers.Count==0 && !plan.OfferOrderChoice)
                    return inbound?"所选 "+existing.Count+" 首已在仓库，无需收回":"所选 "+add.Count+" 首与设备一致，无需复制";
                ct.ThrowIfCancellationRequested();
                bool confirmed=false;
                W.Dispatcher.Invoke(new Action(delegate{
                    EndWait();
                    if(!ct.IsCancellationRequested)confirmed=ConfirmSync(plan,kind);
                    if(confirmed && !plan.NothingToDo){
                        BeginWait(inbound?"正在收回设备音乐":delete?"正在整理设备音乐":replace?"正在替换设备音乐":"正在导入设备");
                        SetStatus("正在准备传输，请保持设备连接…");
                    }
                }));
                if(!confirmed)return "已取消，设备和仓库中的歌曲均未改变。";
                if(plan.NothingToDo)return "保留设备原顺序，无需复制。";
                if(replace && dev.Scan().Count!=existing.Count)throw new IOException("设备曲目已发生变化，请刷新后重新替换。");
                int received=dev.Commit(plan,ct,Progress,filename=>{
                    int result=-2;
                    W.Dispatcher.Invoke(new Action(delegate{result=Identify(filename);}));
                    if(result==-2)throw new OperationCanceledException();
                    return result;
                },()=>W.Dispatcher.Invoke(new Action(delegate{
                    B("Cancel").IsEnabled=B("WaitCancel").IsEnabled=false;
                })));
                changedDeviceOrWarehouse=plan.Written>0 || plan.Remove.Count>0 || received>0;
                if(inbound) return "新收回 "+received+" 首   ·   仓库已有 "+(existing.Count-received)+" 首";
                if(delete) return "已从设备删除 "+existing.Count+" 首   ·   "+(received>0?"新收回 "+received+" 首":"无需复制");
                return (plan.StrictOrder?"按列表顺序写入 ":"保留 "+plan.Kept+" 首   ·   写入 ")+plan.Written+" 首（"+Amount(plan.WrittenBytes)+"）   ·   删除 "+plan.Remove.Count+" 首   ·   收回 "+received+" 首";
            }
        },true,null,status=>{
            if(changedDeviceOrWarehouse)OfferEject(dev,status);
        },"正在核对设备歌曲");
    }
    void OfferEject(Device finishedDevice,string summary){
        if(device==null)return;
        try{finishedDevice.Check();}
        catch(IOException){return;}
        catch(UnauthorizedAccessException){return;}
        string instructions="如果要拔掉 "+CurrentDrive+" 的设备，请先安全弹出，等到提示「可以拔线」。";
        if(Prompt("操作完成",summary+"\n\n"+instructions,"安全弹出",true,false,"继续使用")){
            EjectDevice();
        }
    }
    void EjectDevice(){
        if(busy || device==null)return;
        var current=device;
        remoteArt.Cancel();
        Stop();
        SetStatus("正在请求 Windows 安全弹出设备…");
        Work(ct=>{
            current.Eject(ct);
            return "设备已安全弹出，可以拔线。";
        },true,null);
    }
    Window Dialog(string title,double width,double height,out Grid layout) {
        var win=new Window{Owner=W,Title="轻听",Width=Math.Min(width,SystemParameters.WorkArea.Width-35),Height=Math.Min(height,SystemParameters.WorkArea.Height-45),WindowStartupLocation=WindowStartupLocation.CenterOwner,
            ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,FontFamily=W.FontFamily,FontSize=13,Foreground=BrushOf("#183B39"),Background=Brushes.White,Resources=W.Resources};
        layout=new Grid{Margin=new Thickness(23,16,23,19),Background=Brushes.White};
        layout.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        layout.RowDefinitions.Add(new RowDefinition());
        layout.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        layout.Children.Add(new TextBlock{Text=title,FontSize=19,FontWeight=FontWeights.Bold,Margin=new Thickness(0,0,0,14)});
        win.Content=layout;return win;
    }
    Button DialogButton(string title,Action click,bool primary,bool danger) {
        var b=new Button{Content=title,Margin=new Thickness(8,0,0,0),MinWidth=80,Height=35};
        if(primary)b.Style=(Style)W.FindResource("Primary");
        if(danger)b.Background=BrushOf("#BB4945");
        b.Click+=delegate{click();};return b;
    }
    public bool Prompt(string title,string body,string ok,bool cancel,bool danger,string cancelLabel="取消") {
        Grid grid;var w=Dialog(title,520,Math.Min(565,225+body.Split('\n').Length*24),out grid);
        var text=new TextBlock{Text=body,Foreground=BrushOf("#405C5E"),TextWrapping=TextWrapping.Wrap,LineHeight=23,Margin=new Thickness(0,0,12,0)};
        var scroll=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=text};
        Grid.SetRow(scroll,1);grid.Children.Add(scroll);
        var footer=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,18,0,0)};
        Grid.SetRow(footer,2);grid.Children.Add(footer);
        if(cancel){var close=DialogButton(cancelLabel,()=>w.DialogResult=false,false,false);close.IsCancel=true;footer.Children.Add(close);}
        var confirm=DialogButton(ok,()=>w.DialogResult=true,true,danger);
        footer.Children.Add(confirm);modal=true;
        try{return w.ShowDialog()==true;}finally{modal=false;}
    }
    int Identify(string name) {
        Grid grid;var w=Dialog("这首歌已降低过音量吗？",565,318,out grid);
        int result=-2;
        var text=new TextBlock{Text=name+"\n\n这首歌没有处理记录。若已降低 "+eng.Lib.Gain+" dB，选择「已处理」可避免重复降低。若为原始音量，选择「按原曲处理」会降低 "+eng.Lib.Gain+" dB。",TextWrapping=TextWrapping.Wrap,LineHeight=24};
        Grid.SetRow(text,1);grid.Children.Add(text);
        var footer=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
        Grid.SetRow(footer,2);grid.Children.Add(footer);
        footer.Children.Add(DialogButton("取消",()=>w.Close(),false,false));
        footer.Children.Add(DialogButton("按原曲处理",()=>{result=-1;w.Close();},false,false));
        footer.Children.Add(DialogButton("已处理，直接收回",()=>{result=eng.Lib.Gain;w.Close();},true,false));
        bool running=jobTime.IsRunning;
        if(running){jobTime.Stop();CollapseWait();}
        try{w.ShowDialog();return result;}
        finally{if(running)jobTime.Start();}
    }
    void Help(){
        Prompt("使用轻听 2.5.0","1   选择原曲\n拖入音频、视频或文件夹，也可以从原曲目录选歌。默认降低 24 dB，转成 320 kbps MP3。数值越大声音越轻。勾选后点「调整降幅」可统一设置总降幅，也可在当前基础上再降低音量。\n\n"+
            "2   整理歌单\n点左侧「我的歌单」旁的 ＋，或勾选几首歌后点「加入歌单」。窗口较窄时用「歌单」菜单切换。点爱心收藏到「我喜欢的音乐」。\n\n"+
            "拖动歌名可以添加到左侧歌单。歌单里清空搜索后，拖动或右键歌曲可排序。点「播放全部」连续播放，点封面可从该曲开始。点「…」可以重命名或删除自建歌单。移出歌单和删除歌单都会保留 MP3。\n\n"+
            "3   从仓库导入\n连接设备，点「选设备」核对盘符和容量。在歌单中清空搜索并取消勾选，点「导入歌单」可导入整张歌单。仅传几首时点「导入所选」。搜索时全选只勾选当前结果，清空搜索后保留已选项。切换歌单会清空勾选。\n\n"+
            "4   选择导入方式\n有顺序差异或旧歌顺序未知时，确认页会显示两种方式。「快捷导入」保留相同歌曲，只写入新增和变更的歌。「严格顺序」按列表顺序重新写入本次选曲，适合先写入、先播放的耳机。两种方式效果一致时会自动省去选择。\n\n5   管理设备\n「全部替换」会按勾选内容更新设备根目录的音乐。导入会保留其他歌曲，全部替换会移除未选中的歌曲。删除或覆盖前会先收回仓库缺少的歌曲。传输时保持设备连接，完成后选择「安全弹出」。歌单仅在本机保存，设备的播放顺序由设备决定。\n\n"+
            "6   查看进度\n转换和传输时，等待页会根据实际速度估算剩余时间和完成时刻。点「收起」可在底栏查看进度，点击倒计时可重新展开。\n\n7   保护原曲\n「移出仓库」会将所选 MP3 放进回收站并从所有歌单中移除。独立的原曲备份会保留。点顶部「原曲备份库」可拖入原曲，按文件内容自动匹配。未匹配的歌曲可手动关联。\n\n仓库位置\n"+eng.Converted,"知道了",false,false);
    }
    public void Cloud(){
        if(!Directory.Exists(CloudPath)){Choose();return;}
        var files=Expand(CloudPath).Where(p=>!Disk.Inside(p,eng.Converted) && !Disk.Inside(p,eng.Originals)).Where(p=>!Disk.Inside(p,eng.Root)).OrderBy(p=>Path.GetFileName(p),StringComparer.CurrentCultureIgnoreCase).ToList();
        var present=new HashSet<string>(eng.Lib.Songs.Select(s=>s.Source),StringComparer.OrdinalIgnoreCase);
        var marked=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pickerArt=new CancellationTokenSource();
        Grid grid; var w=Dialog("从原曲目录选歌",680,650,out grid);
        var box=new Grid();Grid.SetRow(box,1);grid.Children.Add(box);
        box.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});box.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});box.RowDefinitions.Add(new RowDefinition());
        var input=new TextBox{Height=35,VerticalContentAlignment=VerticalAlignment.Center,Padding=new Thickness(10,0,10,0),BorderBrush=BrushOf("#B9D1CB"),ToolTip="搜索歌名、歌手或格式"};
        var bar=new DockPanel{Margin=new Thickness(0,0,0,10)};
        var label=new TextBlock{Text="搜索",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,10,0)};
        bar.Children.Add(label);bar.Children.Add(input);box.Children.Add(bar);
        var line=new DockPanel{Margin=new Thickness(0,1,0,9)};
        var all=new CheckBox{Content="全选当前结果",VerticalAlignment=VerticalAlignment.Center};
        var count=new TextBlock{HorizontalAlignment=HorizontalAlignment.Right,Foreground=BrushOf("#53736F"),VerticalAlignment=VerticalAlignment.Center};
        line.Children.Add(all);line.Children.Add(count);Grid.SetRow(line,1);box.Children.Add(line);
        var list=new ListBox{BorderThickness=new Thickness(1),BorderBrush=BrushOf("#E5ECEB")};
        Grid.SetRow(list,2);box.Children.Add(list);
        var footer=new DockPanel{Margin=new Thickness(0,15,0,0)};Grid.SetRow(footer,2);grid.Children.Add(footer);
        var go=DialogButton("转换入库",()=>w.DialogResult=true,true,false);var cancel=DialogButton("取消",()=>w.DialogResult=false,false,false);cancel.IsCancel=true;
        DockPanel.SetDock(go,Dock.Right);DockPanel.SetDock(cancel,Dock.Right);
        footer.Children.Add(go);footer.Children.Add(cancel);footer.Children.Add(new TextBlock{Text=CloudPath+"    ·    降低 "+eng.Lib.Gain+" dB",ToolTip=CloudPath,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center,Foreground=BrushOf("#486762")});
        List<string> filtered=null;
        Action update=delegate{
            int sel=filtered.Count(p=>marked.Contains(p));
            int restricted=filtered.Count(IsNcm);
            all.IsChecked=sel==0?(bool?)false:sel==filtered.Count-restricted?(bool?)true:null;
            all.IsEnabled=filtered.Count>restricted;
            count.Text="可选 "+(filtered.Count-restricted)+" 首    ·    NCM "+restricted+" 首    ·    已选 "+marked.Count+" 首";go.IsEnabled=marked.Count>0;
        };
        Action render=delegate{
            pickerArt.Cancel();pickerArt=new CancellationTokenSource();
            CancellationToken artToken=pickerArt.Token;
            filtered=files.Where(f=>Path.GetFileName(f).IndexOf(input.Text.Trim(),StringComparison.CurrentCultureIgnoreCase)>=0).OrderBy(p=>IsNcm(p)).ToList();
            list.Items.Clear();
            foreach(var file in filtered){
                string p=file;
                var row=new DockPanel{Margin=new Thickness(12,0,12,0),Height=40,Background=Brushes.Transparent};
                var mark=new CheckBox{IsChecked=marked.Contains(p),VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,5,0)};
                var hint=new TextBlock{Text=present.Contains(p)?"已在仓库":Path.GetExtension(p).TrimStart('.').ToUpperInvariant(),Foreground=BrushOf(present.Contains(p)?"#087F63":"#788C90"),FontSize=11,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(10,0,0,0)};
                if(IsNcm(p)){mark.IsEnabled=false;hint.Text="NCM · 需普通音频版"; hint.Foreground=BrushOf("#A06626");row.ToolTip="网易云会员专用格式，不能直接导入设备。请使用可在其他播放器播放的音频版本。";}
                DockPanel.SetDock(hint,Dock.Right);row.Children.Add(hint);row.Children.Add(mark);
                var tile=new Border{Width=30,Height=30,CornerRadius=new CornerRadius(4),Margin=new Thickness(0,0,10,0),Background=BrushOf("#E8F4EF")};
                tile.Child=new TextBlock{Text="\uE8D6",FontFamily=new FontFamily("Segoe MDL2 Assets"),Foreground=BrushOf("#37826F"),VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center};
                row.Children.Add(tile);
                if(!IsNcm(p))tile.Loaded+=async delegate {
                    if(tile.Child==null || artToken.IsCancellationRequested)return;
                    var cover=await Artwork.Get(eng,p,null,artToken);
                    if(cover!=null && !artToken.IsCancellationRequested){
                        tile.Child=null;tile.Background=new ImageBrush(cover){Stretch=Stretch.UniformToFill};
                    }
                };
                row.Children.Add(new TextBlock{Text=Path.GetFileNameWithoutExtension(p),TextTrimming=TextTrimming.CharacterEllipsis,ToolTip=p,VerticalAlignment=VerticalAlignment.Center});
                mark.Checked+=delegate{marked.Add(p);update();};mark.Unchecked+=delegate{marked.Remove(p);update();};
                row.MouseLeftButtonUp+=delegate(object sender,MouseButtonEventArgs a){if(!a.Handled && !mark.IsMouseOver && mark.IsEnabled){mark.IsChecked=mark.IsChecked!=true;a.Handled=true;}};
                list.Items.Add(row);
            }update();
        };
        input.TextChanged+=delegate{render();};
        all.Click+=delegate{foreach(var p in filtered.Where(f=>!IsNcm(f))){if(all.IsChecked==true)marked.Add(p);else marked.Remove(p);}render();};
        render();w.Loaded+=delegate{input.Focus();};
        modal=true;bool yes;
        try{yes=w.ShowDialog()==true;}finally{modal=false;pickerArt.Cancel();}
        if(yes && marked.Count>0) Add(files.Where(f=>marked.Contains(f)).ToArray());
    }
}
public static class Start {
    [STAThread] public static void Main(string[] args){
        bool own;using(var mutex=new Mutex(true,"Local\\QingTingMusicDesktopV1",out own)){
            if(!own) {
                var self=Process.GetCurrentProcess();
                foreach(var p in Process.GetProcessesByName(self.ProcessName))if(p.Id!=self.Id && p.MainWindowHandle!=IntPtr.Zero){ShowWindow(p.MainWindowHandle,9);SetForegroundWindow(p.MainWindowHandle);return;}
                return;
            }
            try{
                var app=new Application();
                app.DispatcherUnhandledException+=delegate(object sender,DispatcherUnhandledExceptionEventArgs e){MessageBox.Show(e.Exception.Message,"轻听",MessageBoxButton.OK,MessageBoxImage.Warning);e.Handled=true;};
                var options=Preferences.Read(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"QingTingMusic"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),"轻听"));
                string tools=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"tools");
                if(!File.Exists(Path.Combine(tools,"ffmpeg.exe")))throw new IOException("找不到 tools\\ffmpeg.exe，请完整解压轻听文件夹后再运行。");
                Engine eng;
                try{eng=options.Open(tools);}
                catch(IOException ex){
                    if(options.DataPath()==options.Home)throw;
                    if(MessageBox.Show(ex.Message+"\n是否切回当前用户的默认仓库？原仓库保留。","轻听",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
                    options.MusicHome=options.DefaultMusic;eng=options.Open(tools);
                }
                eng.Save();options.Save();
                var ui=new AppUI(eng);
                ui.MonitorOriginals();
                if(args.Length>0)ui.W.Loaded+=delegate{ui.Add(args);};
                app.Run(ui.W);
            }catch(Exception e){MessageBox.Show(e.Message+"\n"+(e.InnerException==null?"":e.InnerException.Message),"轻听 · 启动失败",MessageBoxButton.OK,MessageBoxImage.Error);}
        }
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h,int n);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
}
}
