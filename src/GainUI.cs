using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace QingTing {
public partial class AppUI {
    void AdjustSelected(List<Song> songs){
        if(busy || modal || songs.Count==0)return;
        int unknown=songs.Count(s=>s.Gain<0);
        Grid grid;var w=Dialog("调整降幅   ·   "+songs.Count+" 首",548,unknown>0?463:396,out grid);
        var body=new StackPanel();
        var scroll=new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        Grid.SetRow(scroll,1);grid.Children.Add(scroll);
        var caption=Line(songs.Count==1?songs[0].Name:"只更新仓库副本，歌单和设备中的文件保持不变。",false);
        caption.TextWrapping=TextWrapping.NoWrap;caption.TextTrimming=TextTrimming.CharacterEllipsis;
        caption.ToolTip=Names(songs.Select(s=>s.Name));caption.Margin=new Thickness(0,0,0,10);
        body.Children.Add(caption);
        var prior=new ComboBox{Height=32,MinWidth=210,VerticalContentAlignment=VerticalAlignment.Center};
        if(unknown>0){
            var row=new StackPanel{Orientation=Orientation.Horizontal};
            row.Children.Add(new TextBlock{Text=unknown+" 首无记录，之前已降低    ",VerticalAlignment=VerticalAlignment.Center});
            prior.Items.Add("请选择原有降幅");
            for(int i=0;i<=48;i++)prior.Items.Add(i==0?"0 dB  ·  原始音量":i+" dB");
            prior.SelectedIndex=0;row.Children.Add(prior);body.Children.Add(row);
            body.Children.Add(Line("仅对无记录的歌曲使用此值。原有降幅不同的歌曲请分批处理。",false));
        }
        var options=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,15,0,8)};
        var total=new RadioButton{Content="设置总降幅",IsChecked=true,VerticalContentAlignment=VerticalAlignment.Center};
        var extra=new RadioButton{Content="在当前基础上再降低",Margin=new Thickness(26,0,0,0),VerticalContentAlignment=VerticalAlignment.Center};
        options.Children.Add(total);options.Children.Add(extra);body.Children.Add(options);
        var rowGain=new DockPanel();
        var amount=new TextBlock{FontSize=21,FontWeight=FontWeights.Bold,Foreground=BrushOf("#007C65"),Width=87,TextAlignment=TextAlignment.Right};
        DockPanel.SetDock(amount,Dock.Right);rowGain.Children.Add(amount);
        int initial=songs.All(s=>s.Gain==songs[0].Gain) && songs[0].Gain>=0?songs[0].Gain:eng.Lib.Gain;
        var slider=new Slider{Minimum=0,Maximum=48,Value=initial,TickFrequency=1,LargeChange=1,IsMoveToPointEnabled=true,IsSnapToTickEnabled=true,VerticalAlignment=VerticalAlignment.Center};
        rowGain.Children.Add(slider);body.Children.Add(rowGain);
        var preview=Line("",true);preview.Margin=new Thickness(0,12,0,12);
        var panel=new Border{Background=BrushOf("#E9F7F2"),CornerRadius=new CornerRadius(9),Padding=new Thickness(13,0,13,0),Child=preview,Margin=new Thickness(0,9,0,12)};
        body.Children.Add(panel);
        var rateRow=new StackPanel{Orientation=Orientation.Horizontal};
        rateRow.Children.Add(new TextBlock{Text="MP3 码率    ",VerticalAlignment=VerticalAlignment.Center});
        var rate=new ComboBox{Width=186,Height=31,VerticalContentAlignment=VerticalAlignment.Center};
        int[] rates={0,320,256,192,128};
        foreach(int r in rates)rate.Items.Add(r==0?"保留原码率":r+" kbps");
        rate.SelectedIndex=0;rateRow.Children.Add(rate);body.Children.Add(rateRow);
        var hint=Line("",false);body.Children.Add(hint);
        var footer=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,8,0,0)};
        Grid.SetRow(footer,2);grid.Children.Add(footer);
        var cancel=DialogButton("取消",()=>w.DialogResult=false,false,false);cancel.IsCancel=true;
        var ok=DialogButton("应用到仓库",()=>w.DialogResult=true,true,false);
        footer.Children.Add(cancel);footer.Children.Add(ok);
        int old=-1,bitrate=0;
        var targets=new List<int>();
        Action update=delegate{
            old=prior.SelectedIndex-1;
            bitrate=rates[rate.SelectedIndex];
            int value=(int)Math.Round(slider.Value);
            amount.Text=value+" dB";
            ok.IsEnabled=false;
            hint.Text="优先从备份原曲生成。缺少原曲时会先留存当前版本，无法调回比它更大的音量。";
            if(unknown>0 && old<0){preview.Text="请先确认 "+unknown+" 首歌的原有降幅";return;}
            var previous=songs.Select(s=>s.Gain<0?old:s.Gain).ToList();
            targets=previous.Select(n=>extra.IsChecked==true?n+value:value).ToList();
            if(targets.Max()>48){preview.Text="总降幅超过 48 dB，请减小数值";return;}
            int blocked=0,changed=0;
            for(int i=0;i<songs.Count;i++){
                var s=songs[i];
                if(previous[i]!=targets[i] || s.Gain<0 || (bitrate!=0 && bitrate!=s.Rate))changed++;
                if(targets[i]<previous[i] && !eng.CanAdjust(s,targets[i]))blocked++;
            }
            preview.Text="原有 "+GainRange(previous)+"    →    调整后 "+GainRange(targets);
            if(blocked>0){hint.Text=blocked+" 首缺少可用原曲，无法调回更大的音量。请提高降幅或分批选择。";return;}
            if(changed==0){hint.Text="降幅和码率都相同，无需转换。数值越大，声音越轻。";return;}
            if(bitrate==0 && songs.Any(s=>!rates.Skip(1).Contains(s.Rate)))
                hint.Text="不支持的码率将使用 "+eng.Lib.Rate+" kbps。只更新仓库，缺少原曲时将重新编码仓库 MP3。";
            ok.IsEnabled=true;
        };
        extra.Checked+=delegate{slider.Minimum=1;slider.Value=3;update();};
        total.Checked+=delegate{slider.Minimum=0;slider.Value=initial;update();};
        slider.ValueChanged+=delegate{update();};prior.SelectionChanged+=delegate{update();};
        rate.SelectionChanged+=delegate{update();};update();
        modal=true;
        try{if(w.ShowDialog()!=true)return;}finally{modal=false;}
        Work(ct=>{
            int changed=0;var errors=new List<string>();
            for(int i=0;i<songs.Count;i++){
                ct.ThrowIfCancellationRequested();
                var s=songs[i];
                string note="第 "+(i+1)+" / "+songs.Count+" 首    "+s.Name;
                Progress((double)i/songs.Count,note);
                try{
                    if(eng.AdjustVolume(s,targets[i],bitrate,old,ct,x=>Progress((i+x)/songs.Count,note))){
                        changed++;eng.Save();
                    }
                }catch(OperationCanceledException){throw;}
                catch(Exception e){errors.Add(s.Name+"\n"+e.Message);}
            }
            if(errors.Count>0)throw new IOException(errors.Count+" 首未完成，已更新 "+changed+" 首。\n\n"+String.Join("\n\n",errors.Take(12)));
            return "仓库已更新 "+changed+" 首   ·   总降幅 "+GainRange(targets)+"   ·   设备中的歌曲保持原样";
        },false,null,caption:"正在调整仓库降幅");
    }
    static string GainRange(List<int> values){
        int min=values.Min(),max=values.Max();
        return (min==max?min.ToString():min+"–"+max)+" dB";
    }
}
}
