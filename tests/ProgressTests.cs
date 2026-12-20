using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Controls;
using System.Windows.Threading;

namespace QingTing {
public partial class AppUI {
    static void Expect(bool ok,string reason){if(!ok)throw new Exception(reason);}
    static void Press(Button button){button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
    internal void TestOriginals(){
        var song=eng.Lib.Songs.First();var original=song.Original;song.Original=null;
        W.Dispatcher.BeginInvoke(new Action(delegate{
            var window=Application.Current.Windows.Cast<Window>().First(d=>d.Owner==W);
            var grid=(Grid)window.Content;
            window.UpdateLayout();
            Verify.Draw(grid,"originals.png",(int)grid.ActualWidth+46,(int)grid.ActualHeight+35);
            var dock=(DockPanel)grid.Children[1];
            var list=(ListBox)dock.Children[1];
            Expect(list.Items.Count==2 && ((ListBoxItem)list.SelectedItem).Tag==song,"missing originals not shown first");
            window.Close();
        }),DispatcherPriority.ApplicationIdle);
        Press(B("Originals"));
        song.Original=original;
    }
    internal void TestGainWindow(){
        var sample=eng.Lib.Songs.First(s=>s.Name.Contains("with cover"));
        var hash=sample.OutputHash;
        var other=eng.Lib.Songs.First(s=>s!=sample);
        other.Gain=-1;
        W.Dispatcher.BeginInvoke(new Action(delegate{
            var window=Application.Current.Windows.Cast<Window>().First(d=>d.Owner==W);
            var grid=(Grid)window.Content;
            var body=(StackPanel)((ScrollViewer)grid.Children[1]).Content;
            var ok=(Button)((StackPanel)grid.Children[2]).Children[1];
            Expect(!ok.IsEnabled,"unknown gain not blocked");
            ((ComboBox)((StackPanel)body.Children[1]).Children[1]).SelectedIndex=25;
            ((RadioButton)((StackPanel)body.Children[3]).Children[1]).IsChecked=true;
            Expect(ok.IsEnabled && ((TextBlock)((Border)body.Children[5]).Child).Text.Contains("27 dB"),"relative gain");
            window.UpdateLayout();
            Verify.Draw(grid,"gain.png",(int)grid.ActualWidth+46,(int)grid.ActualHeight+35);
            window.Close();
        }),DispatcherPriority.ApplicationIdle);
        AdjustSelected(new System.Collections.Generic.List<Song>{sample,other});
        other.Gain=24;
        Expect(!busy && Engine.Hash(sample.Output)==hash,"cancelled adjustment");
        W.Dispatcher.BeginInvoke(new Action(delegate{
            var window=Application.Current.Windows.Cast<Window>().First(d=>d.Owner==W);
            var grid=(Grid)window.Content;
            var body=(StackPanel)((ScrollViewer)grid.Children[1]).Content;
            ((RadioButton)((StackPanel)body.Children[1]).Children[1]).IsChecked=true;
            Press((Button)((StackPanel)grid.Children[2]).Children[1]);
        }),DispatcherPriority.ApplicationIdle);
        AdjustSelected(eng.Lib.Songs.ToList());
        var deadline=DateTime.Now.AddSeconds(20);
        while(busy && DateTime.Now<deadline){
            W.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(delegate{}));Thread.Sleep(15);
        }
        Expect(!busy && eng.Lib.Songs.All(s=>s.Gain==27) && eng.Lib.Gain==24,"batch gain or default changed");
        Expect(Artwork.CoverFile(eng,sample.Output,CancellationToken.None)!=null,"cover lost");
        Console.WriteLine("Warehouse dialog, confirmation, batch edit, artwork, default and cancellation OK");
    }
    internal void TestWaiting(){
        var timing=new CompletionEstimate();
        Expect(timing.Remaining(0,0)==null && timing.Remaining(.5,.01)==null,"premature estimate");
        Expect(timing.Remaining(2,.1)==18 && timing.Remaining(4,.2)==16,"steady prediction");
        Expect(timing.Remaining(5,.12)==15 && timing.Fraction==.2,"progress moved backwards");
        Expect(timing.Remaining(20,.2)==null && timing.Remaining(25,1)==null,"stale estimate");
        active=new CancellationTokenSource();Working(true);
        BeginWait("正在核对设备歌曲");Progress(.92,"读取  4 / 5");
        Thread.Sleep(40);RefreshWait();
        Expect(!C<Grid>("WaitLayer").IsVisible,"quick task flashed");
        EndWait();BeginWait("正在导入设备");
        Progress(.42,"按列表顺序写入   20 / 47     夏日列车.mp3");
        Thread.Sleep(1100);RefreshWait();W.UpdateLayout();
        Expect(C<Grid>("WaitLayer").IsVisible && T("WaitPercent").Text=="42%","stage reset");
        Expect(T("WaitFinish").Text.Contains("完成") && T("WaitETA").Text.Contains("预计还需"),"missing ETA");
        sceneTimer.Stop();progressTimer.Stop();
        journey.Frame(.93);
        var view=(FrameworkElement)W.Content;
        Verify.Draw(view,"waiting.png",(int)view.ActualWidth,(int)view.ActualHeight);
        if(Environment.GetEnvironmentVariable("QT_PREVIEW_FRAMES")=="1"){
            var folder=Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"animation")).FullName;
            var card=(FrameworkElement)C<Grid>("WaitLayer").Children[1];
            T("WaitFinish").Text="预计 15:28:06 完成";
            for(int i=0;i<120;i++){
                double t=i/20.0;
                int percent=41+(int)(t*1.75);
                T("WaitPercent").Text=percent+"%";
                T("WaitETA").Text="预计还需 "+(34-(int)t)+" 秒";
                C<Border>("WaitFill").Width=484*percent/100.0;
                T("WaitTrack").Text="按列表顺序写入   "+(20+(int)(t*.8))+" / 47     "+new[]{"夏日列车","山间来信","橘色天空","晚风","星光车站"}[(int)(t*.8)]+".mp3";
                journey.Frame(t);W.UpdateLayout();
                var bitmap=new RenderTargetBitmap(540,(int)card.ActualHeight,96,96,PixelFormats.Pbgra32);
                var drawing=new DrawingVisual();
                using(var dc=drawing.RenderOpen()){
                    var r=new Rect(0,0,540,card.ActualHeight);
                    dc.DrawRectangle(Brushes.White,null,r);
                    dc.DrawRectangle(new VisualBrush(card),null,r);
                }
                bitmap.Render(drawing);
                var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using(var file=File.Create(Path.Combine(folder,i.ToString("D3")+".png")))encoder.Save(file);
            }
        }
        Press(B("HideWait"));Expect(!C<Grid>("WaitLayer").IsVisible && B("RestoreWait").IsVisible,"collapse");
        Press(B("RestoreWait"));Expect(C<Grid>("WaitLayer").IsVisible,"restore");
        Press(B("WaitCancel"));Expect(active.IsCancellationRequested && !B("Cancel").IsEnabled,"cancel");
        EndWait();active.Dispose();active=null;Working(false);
        Expect(!sceneTimer.IsEnabled && !progressTimer.IsEnabled && !C<Grid>("WaitLayer").IsVisible,"timer leak");
        Console.WriteLine("ETA, separate phases, waiting scene, collapse, restore, stop and cleanup OK");
    }
}
}
