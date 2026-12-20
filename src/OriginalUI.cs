using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace QingTing {
public partial class AppUI {
    bool monitorOriginals;
    string observedFolder;
    DateTime observedWrite,pendingWrite;
    public void MonitorOriginals(){monitorOriginals=true;}
    bool CheckOriginals(){
        if(!monitorOriginals)return false;
        var stamp=Directory.GetLastWriteTimeUtc(eng.Originals);
        bool first=observedFolder!=eng.Originals;
        if(!first && stamp==observedWrite)return false;
        if(!first && stamp!=pendingWrite){pendingWrite=stamp;return false;}
        observedFolder=eng.Originals;observedWrite=stamp;
        if(eng.Lib.Songs.Count==0 || !Directory.Exists(eng.Originals))return false;
        if(first && eng.Lib.Songs.All(s=>eng.HasOriginal(s)))return false;
        RunOriginalScan(false,false);
        return true;
    }
    void RunOriginalScan(bool fill,bool reopen){
        observedFolder=eng.Originals;observedWrite=Directory.GetLastWriteTimeUtc(eng.Originals);
        Work(ct=>eng.ScanOriginals(fill,ct,Progress,!reopen),false,null,
             message=>{if(reopen)ShowOriginals();},fill?"正在补齐原曲备份":"正在匹配原曲");
    }
    void ShowOriginals(){
        Directory.CreateDirectory(eng.Originals);
        Grid layout;var w=Dialog("原曲备份库",684,559,out layout);
        var dock=new DockPanel();
        Grid.SetRow(dock,1);layout.Children.Add(dock);
        var top=new StackPanel();DockPanel.SetDock(top,Dock.Top);dock.Children.Add(top);
        var songs=eng.Lib.Songs.OrderBy(eng.HasOriginal).ThenBy(s=>s.Name,StringComparer.CurrentCultureIgnoreCase).ToList();
        int saved=songs.Count(eng.HasOriginal);
        var summary=Line("已备份 "+saved+" 首      待补原曲 "+(songs.Count-saved)+" 首",true);
        summary.Foreground=BrushOf("#007660");summary.Margin=new Thickness(13,9,13,9);
        top.Children.Add(new Border{Background=BrushOf("#E5F6EF"),CornerRadius=new CornerRadius(9),Child=summary});
        top.Children.Add(Line("将原曲拖到这里，或放入备份库根目录。轻听会按内容匹配，未匹配的歌曲可手动关联。移出仓库会保留备份。",false));
        var folder=new DockPanel{Margin=new Thickness(0,9,0,12)};
        var open=DialogButton("打开文件夹",()=>Process.Start(new ProcessStartInfo(eng.Originals){UseShellExecute=true}),false,false);
        DockPanel.SetDock(open,Dock.Right);folder.Children.Add(open);
        folder.Children.Add(new TextBlock{Text=eng.Originals,ToolTip=eng.Originals,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center,Foreground=BrushOf("#456462")});
        top.Children.Add(folder);
        var list=new ListBox{ItemContainerStyle=null,BorderBrush=BrushOf("#DCE9E5"),BorderThickness=new Thickness(1),Padding=new Thickness(4)};
        list.Resources[SystemColors.HighlightBrushKey]=BrushOf("#D7F2E8");
        list.Resources[SystemColors.HighlightTextBrushKey]=BrushOf("#103F36");
        list.Resources[SystemColors.InactiveSelectionHighlightBrushKey]=BrushOf("#E5F6EF");
        ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
        dock.Children.Add(list);
        foreach(var s in songs){
            var row=new DockPanel{Margin=new Thickness(5,5,5,5)};
            bool ok=eng.HasOriginal(s);
            var path=eng.OriginalPath(s);
            var state=new TextBlock{Text=ok?"已备份":s.Original!=null && s.Original.Gain>0 && File.Exists(path)?"仅有降幅副本":"待补原曲",
                Width=103,Foreground=BrushOf(ok?"#007660":"#A2601D"),FontWeight=FontWeights.DemiBold};
            DockPanel.SetDock(state,Dock.Left);row.Children.Add(state);
            row.Children.Add(new TextBlock{Text=s.Name,TextTrimming=TextTrimming.CharacterEllipsis});
            list.Items.Add(new ListBoxItem{Content=row,Tag=s,ToolTip=s.Name+"\n"+(File.Exists(path)?path:"请补充未降幅版本"),HorizontalContentAlignment=HorizontalAlignment.Stretch});
        }
        if(songs.Count==0)list.Items.Add(new TextBlock{Text="添加音乐后，轻听会自动备份原曲。",Margin=new Thickness(12)});
        int action=0;
        string[] files=null;
        Action<string[]> accept=paths=>{
            if(paths==null || paths.Length==0)return;
            files=paths;action=4;w.DialogResult=true;
        };
        w.AllowDrop=true;
        w.PreviewDragOver+=(sender,e)=>{
            e.Effects=e.Data.GetDataPresent(DataFormats.FileDrop)?DragDropEffects.Copy:DragDropEffects.None;e.Handled=true;
        };
        w.PreviewDrop+=(sender,e)=>{e.Handled=true;accept(e.Data.GetData(DataFormats.FileDrop) as string[]);};
        var footer=new DockPanel{Margin=new Thickness(0,15,0,0)};Grid.SetRow(footer,2);layout.Children.Add(footer);
        var done=DialogButton("完成",()=>w.DialogResult=false,true,false);done.IsCancel=true;
        DockPanel.SetDock(done,Dock.Right);footer.Children.Add(done);
        var ops=new StackPanel{Orientation=Orientation.Horizontal};footer.Children.Add(ops);
        var scan=DialogButton("重新匹配",()=>{action=1;w.DialogResult=true;},false,false);scan.Margin=new Thickness(0);
        var fill=DialogButton("补齐备份",()=>{action=2;w.DialogResult=true;},false,false);
        fill.ToolTip="从仍可用的原曲路径补齐缺失备份";
        var link=DialogButton("关联原曲…",()=>{action=3;w.DialogResult=true;},false,false);
        link.IsEnabled=false;list.SelectionChanged+=delegate{link.IsEnabled=list.SelectedItem is ListBoxItem;};
        var add=DialogButton("添加原曲",()=>{
            var pickerInput=new OpenFileDialog{Title="添加未降幅的原曲",Multiselect=true,CheckFileExists=true};
            if(pickerInput.ShowDialog(w)==true)accept(pickerInput.FileNames);
        },false,false);
        ops.Children.Add(scan);ops.Children.Add(fill);ops.Children.Add(add);ops.Children.Add(link);
        if(songs.Count>0)list.SelectedIndex=0;
        modal=true;
        try{if(w.ShowDialog()!=true)return;}finally{modal=false;}
        if(action==4){
            Work(ct=>{
                var inputs=files.SelectMany(Expand).Where(Engine.Supported).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if(inputs.Count==0)throw new IOException("没有可备份的普通音频或视频。");
                var errors=new System.Collections.Generic.List<string>();
                for(int i=0;i<inputs.Count;i++){
                    ct.ThrowIfCancellationRequested();
                    Progress(.8*i/inputs.Count,"备份 "+(i+1)+" / "+inputs.Count+"   "+Path.GetFileName(inputs[i]));
                    try{eng.LinkOriginal(null,inputs[i],ct);}
                    catch(OperationCanceledException){throw;}
                    catch(Exception ex){errors.Add(Path.GetFileName(inputs[i])+"   "+ex.Message);}
                }
                string result=eng.ScanOriginals(false,ct,(x,note)=>Progress(.8+.2*x,note),true);
                if(errors.Count>0)throw new IOException(result+"\n\n"+String.Join("\n",errors.Take(10)));
                return result;
            },false,null,message=>ShowOriginals(),"正在添加原曲");
            return;
        }
        if(action!=3){RunOriginalScan(action==2,true);return;}
        var song=(Song)((ListBoxItem)list.SelectedItem).Tag;
        var picker=new OpenFileDialog{InitialDirectory=eng.Originals,Title="选择「"+song.Name+"」的未降幅原曲",CheckFileExists=true};
        modal=true;
        try{if(picker.ShowDialog(W)!=true)return;}finally{modal=false;}
        var file=picker.FileName;
        if(!Prompt("确认关联原曲","仓库歌曲\n"+song.Name+"\n\n选择的原曲\n"+file+"\n\n请确认两者是同一首歌，且所选文件未经降幅。以后调整音量会以它为准。当前成品和原有备份均保留。","确认关联",true,false))return;
        Work(ct=>{
            eng.LinkOriginal(song,file,ct);
            return "原曲已关联   ·   "+song.Name;
        },false,null,message=>ShowOriginals(),"正在备份原曲");
    }
}
}
