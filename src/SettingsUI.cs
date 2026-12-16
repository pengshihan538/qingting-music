using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Forms=System.Windows.Forms;

namespace QingTing {
public partial class AppUI {
    string CloudPath {get{return eng.Options==null?Environment.GetFolderPath(Environment.SpecialFolder.MyMusic):eng.Options.SourceFolder;}}
    string CurrentDrive {get{return String.IsNullOrEmpty(eng.Root)?"设备":Path.GetPathRoot(eng.Root).Substring(0,2);}}
    void DescribeSettings(){
        B("Cloud").ToolTip=CloudPath;
        B("OpenLocal").ToolTip=eng.Converted;
        B("Settings").ToolTip="选择设备、原曲目录和仓库位置";
        if(eng.Options!=null)B("SelectDrive").ToolTip=String.IsNullOrEmpty(eng.Options.TargetId)?"绑定一个音乐设备":eng.Options.TargetLabel+"  ·  点击更换";
    }
    static TextBlock Line(string value,bool title) {
        return new TextBlock{Text=value,TextWrapping=TextWrapping.Wrap,FontSize=title?15:12.5,
            FontWeight=title?FontWeights.DemiBold:FontWeights.Normal,
            Foreground=BrushOf(title?"#163833":"#54716C"),LineHeight=title?25:20,Margin=new Thickness(0,title?0:6,0,title?6:0)};
    }
    void FolderRow(StackPanel stack,string title,Func<string> path,Action<string> change,string help) {
        stack.Children.Add(Line(title,true));
        var row=new DockPanel();
        var label=new TextBox{Text=path(),IsReadOnly=true,VerticalContentAlignment=VerticalAlignment.Center,Height=35,
            BorderBrush=BrushOf("#C8DEDA"),Padding=new Thickness(9,0,9,0),Margin=new Thickness(0,0,9,0),ToolTip=path()};
        var browse=DialogButton("浏览…",delegate{
            using(var dlg=new Forms.FolderBrowserDialog{Description=title,SelectedPath=Directory.Exists(path())?path():Environment.GetFolderPath(Environment.SpecialFolder.MyMusic)}){
                if(dlg.ShowDialog()!=Forms.DialogResult.OK)return;
                change(dlg.SelectedPath);label.Text=path();label.ToolTip=path();
            }
        },false,false);
        browse.Margin=new Thickness(0);DockPanel.SetDock(browse,Dock.Right);row.Children.Add(browse);row.Children.Add(label);
        stack.Children.Add(row);stack.Children.Add(Line(help,false));
    }
    public void Configure(){
        if(eng.Options==null)return;
        var edit=eng.Options.Copy();
        Grid grid;var w=Dialog("设备与音乐目录",620,608,out grid);
        var stack=new StackPanel{Margin=new Thickness(0,0,8,0)};
        var scroll=new ScrollViewer{Content=stack,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        Grid.SetRow(scroll,1);grid.Children.Add(scroll);
        stack.Children.Add(Line("音乐设备",true));
        var row=new DockPanel();
        var choices=new ComboBox{Height=36,Padding=new Thickness(9,6,9,6),VerticalContentAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,9,0)};
        var fixedBox=new CheckBox{Content="同时列出固定磁盘",Margin=new Thickness(0,9,0,0)};
        var tip=Line("",false);
        Action list=delegate{
            var prior=choices.SelectedItem as Target;
            choices.Items.Clear();
            var targets=edit.Targets().Where(t=>!t.Fixed || fixedBox.IsChecked==true || t.Id==edit.TargetId).ToList();
            var current=targets.FirstOrDefault(t=>t.Id==edit.TargetId);
            if(current==null && !String.IsNullOrEmpty(edit.TargetId)){
                current=new Target{Id=edit.TargetId,Caption="已记住的设备（未连接）   "+edit.TargetLabel};
                choices.Items.Add(current);
            }
            var empty=new Target{Id="",Caption="暂不连接设备"};
            choices.Items.Add(empty);
            foreach(var t in targets)choices.Items.Add(t);
            choices.SelectedItem=prior==null?current??empty:choices.Items.Cast<Target>().FirstOrDefault(t=>t.Id==prior.Id)??empty;
            tip.Text=targets.Count==0?"连接设备后点刷新，必要时勾选固定磁盘。系统盘、软件和音乐目录所在盘不列出。":"只管理所选磁盘根目录的音频。系统盘、软件和音乐目录所在盘已排除。";
        };
        fixedBox.Click+=delegate{list();};
        var reload=DialogButton("刷新",list,false,false);reload.Margin=new Thickness(0);
        DockPanel.SetDock(reload,Dock.Right);row.Children.Add(reload);row.Children.Add(choices);
        stack.Children.Add(row);stack.Children.Add(fixedBox);stack.Children.Add(tip);list();
        stack.Children.Add(new Border{Height=1,Background=BrushOf("#E3EBEA"),Margin=new Thickness(0,17,0,14)});
        FolderRow(stack,"原曲目录",()=>edit.SourceFolder,p=>{edit.SourceFolder=p;list();},
            "「从原曲选歌」会搜索这个目录和子文件夹。拖入文件也可以直接转换。");
        stack.Children.Add(new Border{Height=16});
        FolderRow(stack,"音乐仓库",()=>Path.Combine(edit.MusicHome,"音乐仓库"),p=>{
            edit.MusicHome=Path.GetFileName(p)=="音乐仓库"?Path.GetDirectoryName(p):p;
            list();
        },"选择上级目录，软件会使用其中的「音乐仓库」。切换后原仓库保留，歌曲不会自动搬移。");
        var warning=Line("",false);warning.Foreground=BrushOf("#AD423D");stack.Children.Add(warning);
        var footer=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,13,0,0)};
        Grid.SetRow(footer,2);grid.Children.Add(footer);
        var cancel=DialogButton("取消",()=>w.DialogResult=false,false,false);cancel.IsCancel=true;footer.Children.Add(cancel);
        Engine next=null;
        footer.Children.Add(DialogButton("保存设置",delegate{
            try{
                var t=(Target)choices.SelectedItem;
                if(t==null)return;
                string folder=Path.Combine(edit.MusicHome,"音乐仓库");
                if(Disk.Inside(edit.SourceFolder,folder))throw new IOException("请选择仓库之外的原曲目录。");
                if(!String.IsNullOrEmpty(t.Id) && !String.IsNullOrEmpty(t.Root)){
                    var found=edit.Targets().Where(x=>x.Id==t.Id).ToArray();
                    if(found.Length!=1 || found[0].Root!=t.Root)throw new IOException("设备已变化或无法唯一识别，请刷新后重新选择。");
                    if(t.Id!=eng.Options.TargetId && MessageBox.Show(w,
                        "确认将下面的磁盘用作音乐设备？\n\n"+t.Caption+"\n\n轻听会管理该盘根目录的音频。以后会按卷信息重新识别设备，替换或删除前仍会显示清单。"+
                        (t.Fixed?"\n\n这是固定磁盘，请确认它是你的播放器。":""),
                        "确认音乐设备",MessageBoxButton.OKCancel,t.Fixed?MessageBoxImage.Warning:MessageBoxImage.Question,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return;
                }
                if(t.Id=="" || !String.IsNullOrEmpty(t.Root))edit.TargetLabel=t.Id==""?"":t.Caption;
                edit.TargetId=t.Id;
                bool switchLibrary=!String.Equals(eng.Music,edit.MusicHome,StringComparison.OrdinalIgnoreCase);
                eng.Save();
                next=switchLibrary?edit.Open(eng.Tools):eng;
                if(switchLibrary)next.Save();
                edit.Save();next.Bind(edit);w.DialogResult=true;
            }catch(Exception ex){warning.Text=ex.Message;scroll.ScrollToEnd();}
        },true,false));
        bool saved=false;modal=true;
        try{saved=w.ShowDialog()==true;}finally{modal=false;}
        if(!saved)return;
        Stop();remoteArt.Cancel();localArt.Cancel();
        bool same=next==eng;
        eng=next;device=null;remote.Clear();Box("DeviceSearch").Clear();Show("DeviceSearchBox",false);
        if(!same){local.Clear();Box("LocalSearch").Clear();SetGain(eng.Lib.Gain);SetRate(eng.Lib.Rate);}
        DescribeSettings();BuildLocal(null);SetStatus("设置已保存   ·   当前仓库 "+local.Count+" 首");
        RefreshDevice(false);
    }
    bool ResolveUnknown(Song s){
        if(s.Gain>=0)return false;
        int result=-2;
        W.Dispatcher.Invoke(new Action(delegate{result=Identify(s.Name);}));
        if(result==-2)throw new OperationCanceledException();
        if(!File.Exists(s.Output) || Engine.Hash(s.Output)!=s.OutputHash)
            throw new IOException("仓库文件已改变，请重新核对。");
        if(result>=0){
            string log=Engine.Run(Path.Combine(eng.Tools,"ffmpeg.exe"),"-nostdin -hide_banner -xerror -i \""+s.Output+"\" -map 0:a:0 -f null -",active.Token);
            if(!System.Text.RegularExpressions.Regex.IsMatch(log,@"Audio: mp3"))throw new IOException("没有有效的 MP3 音轨。");
            s.Gain=s.BaseGain=result;eng.Lib.Known[s.OutputHash]=result;
            return true;
        }
        s.BaseGain=0;
        return false;
    }
}
}
