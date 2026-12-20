using System;
using System.Diagnostics;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace QingTing {
// All samples use active job time. User prompts and the preflight scan have separate clocks.
internal sealed class CompletionEstimate {
    double sampleAt, sampleValue, lastAdvance, lastValue, finish;
    public double Fraction {get{return lastValue;}}
    public double? Remaining(double seconds,double value){
        if(!Double.IsNaN(value) && !Double.IsInfinity(value) && value>lastValue){
            lastAdvance=seconds;
            lastValue=Math.Min(1,value);
        }
        if(seconds<1 || lastValue<=0 || lastValue>=1 || seconds-lastAdvance>12)return null;
        if(lastValue>sampleValue && seconds-sampleAt>=.65){
            double overall=lastValue/seconds;
            double recent=(lastValue-sampleValue)/(seconds-sampleAt);
            double rate=.65*overall+.35*Math.Max(.25*overall,Math.Min(2*overall,recent));
            double predicted=seconds+(1-lastValue)/rate;
            finish=finish<=seconds?predicted:.65*finish+.35*predicted;
            sampleValue=lastValue;sampleAt=seconds;
        }
        if(finish<=seconds || finish-seconds>86400)return null;
        return Math.Max(1,Math.Ceiling(finish-seconds));
    }
    public static string Duration(double seconds){
        int s=(int)Math.Ceiling(seconds);
        if(s>=3600)return s/3600+" 小时 "+s%3600/60+" 分";
        if(s>=60)return s/60+" 分 "+(s%60).ToString("00")+" 秒";
        return s+" 秒";
    }
}
public partial class AppUI {
    sealed class UpdateInfo {
        public readonly double Value;
        public readonly string Note;
        public UpdateInfo(double value,string note){Value=value;Note=note;}
    }
    volatile UpdateInfo latest;
    readonly Stopwatch jobTime=new Stopwatch();
    CompletionEstimate estimate;
    Journey journey;
    DispatcherTimer progressTimer,sceneTimer;
    bool compactWait;
    string waitTitle;

    void SetupWait(){
        progressTimer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(220)};
        progressTimer.Tick+=delegate{RefreshWait();};
        sceneTimer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(33)};
        sceneTimer.Tick+=delegate{
            if(W.WindowState!=WindowState.Minimized && jobTime.IsRunning)journey.Frame(jobTime.Elapsed.TotalSeconds);
        };
        B("RestoreWait").Click+=delegate{compactWait=false;RefreshWait();};
        B("HideWait").Click+=delegate{compactWait=true;CollapseWait();B("RestoreWait").Focus();};
        B("Cancel").Click+=delegate{CancelWait();};
        B("WaitCancel").Click+=delegate{CancelWait();};
    }
    void CancelWait(){
        if(active==null || active.IsCancellationRequested || !B("Cancel").IsEnabled)return;
        active.Cancel();
        B("Cancel").IsEnabled=false;B("WaitCancel").IsEnabled=false;
        SetStatus("正在停止，请稍候…");
        RefreshWait();
    }
    void CollapseWait(){
        sceneTimer.Stop();Show("WaitLayer",false);
    }
    void EndWait(){
        jobTime.Reset();progressTimer.Stop();CollapseWait();Show("RestoreWait",false);
        latest=null;
    }
    void BeginWait(string title){
        EndWait();
        waitTitle=title;estimate=new CompletionEstimate();
        B("WaitCancel").IsEnabled=B("Cancel").IsEnabled=true;
        C<ProgressBar>("Progress").Value=0;
        T("WaitHint").Text=title.Contains("设备")?"请保持设备连接，操作完成后再安全弹出。":"正在本机处理，请保留原始文件。";
        jobTime.Start();progressTimer.Start();
        RefreshWait();
    }
    // The worker can report every 256 KiB. A single slot avoids queuing thousands of UI callbacks.
    void Progress(double value,string note){latest=new UpdateInfo(value,note);}
    void RefreshWait(){
        if(!busy || active==null || !jobTime.IsRunning)return;
        var info=latest;
        double elapsed=jobTime.Elapsed.TotalSeconds;
        bool stopping=active.IsCancellationRequested;
        string note=info==null?"正在准备…":info.Note;
        if(stopping)note="正在清理临时文件，请稍候…";
        var left=estimate.Remaining(elapsed,info==null?0:info.Value);
        double fraction=estimate.Fraction;
        int percent=Math.Min(99,(int)(fraction*100));
        string eta=stopping?"正在停止":fraction>=1?"正在收尾":left.HasValue?
            "预计还需 "+CompletionEstimate.Duration(left.Value):"正在估算剩余时间…";
        string finish=!stopping && left.HasValue?
            "预计 "+DateTime.Now.AddSeconds(left.Value).ToString("HH:mm:ss")+" 完成":
            "已用时 "+CompletionEstimate.Duration(Math.Floor(elapsed));
        if(info!=null && !stopping)SetStatus(note);
        var progress=C<ProgressBar>("Progress");
        progress.Value=fraction;
        if(elapsed<.55 || String.IsNullOrEmpty(waitTitle))return;
        B("RestoreWait").Content=percent+"%    "+eta+"   ↗";
        Show("RestoreWait",true);
        if(compactWait)return;
        if(journey==null)journey=new Journey(C<Canvas>("JourneyScene"));
        if(!C<Grid>("WaitLayer").IsVisible){
            Show("WaitLayer",true);B("HideWait").Focus();
            if(SystemParameters.ClientAreaAnimation)sceneTimer.Start();
            else journey.Frame(1);
        }
        T("WaitTitle").Text=waitTitle;
        T("WaitTrack").Text=note;T("WaitTrack").ToolTip=note;
        T("WaitPercent").Text=percent+"%";
        T("WaitETA").Text=eta;T("WaitFinish").Text=finish;
        C<Border>("WaitFill").Width=484*Math.Min(.995,fraction);
    }
}
}
