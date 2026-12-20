using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace QingTing {
public class Song {
    public OriginalFile Original {get;set;}
    public string Source {get;set;}
    public string Name {get;set;}
    public string SourceHash {get;set;}
    public int BaseGain {get;set;}
    public string Output {get;set;}
    public string OutputHash {get;set;}
    public string BeforeCoverHash {get;set;}
    public List<string> Versions = new List<string>();
    public bool Includes(string digest) {
        return !String.IsNullOrEmpty(digest) && (digest==OutputHash || digest==BeforeCoverHash ||
            (Versions!=null && Versions.Contains(digest)));
    }
    public void RememberVersion(string digest) {
        if(Versions==null) Versions=new List<string>();
        if(!String.IsNullOrEmpty(digest) && digest.Length==64 && !Versions.Contains(digest))Versions.Add(digest);
    }
    public int Gain {get;set;}
    public int Rate {get;set;}
    public long Bytes {get;set;}
    public double Duration {get;set;}
    public string Error {get;set;}
    public bool Ready(int gain,int rate) {
        return !String.IsNullOrEmpty(Output) && Gain==gain && Rate==rate && File.Exists(Output);
    }
}
public partial class Library {
    public List<Song> Songs = new List<Song>();
    public Dictionary<string,int> Known = new Dictionary<string,int>();
    public int Gain=24, Rate=320;
    public bool Initialized;
}
public class DeviceSong {
    public string Path;
    public long Size, Ticks, Created;
    public string Name { get {return System.IO.Path.GetFileName(Path);} }
    public DeviceSong(string path) {
        var f=new FileInfo(path);
        Path=f.FullName; Size=f.Length; Ticks=f.LastWriteTimeUtc.Ticks; Created=f.CreationTimeUtc.Ticks;
    }
    public bool Unchanged() {
        var f=new FileInfo(Path);
        return f.Exists && f.Length==Size && f.LastWriteTimeUtc.Ticks==Ticks && f.CreationTimeUtc.Ticks==Created
            && (f.Attributes&(FileAttributes.ReparsePoint|FileAttributes.System|FileAttributes.Hidden))==0;
    }
}
public partial class Engine {
    public readonly string Data, Music, Tools, Converted;
    public string Root {get;private set;}
    public Preferences Options {get; private set;}
    public string Notice {get;private set;}
    public string JournalDirectory {get{return Options==null?Data:Options.Home;}}
    public void ResolveDevice(){if(Options!=null) Root=Options.FindRoot();}
    public void Bind(Preferences options) {Options=options; ResolveDevice();}
    public readonly Library Lib;
    public static readonly HashSet<string> Audio=new HashSet<string>((".mp3 .wav .flac .m4a .aac .ogg .opus .oga .wma .ape .alac .aif .aiff .aifc .amr .ac3 .eac3 .dts .mka .mp2 .mpa .mpc .wv .tak .tta .dsf .dff .au .caf .weba .m4b .ra .spx .av3a .ofr .mpga .awb .3ga .m4r .midi .mid").Split(' '),StringComparer.OrdinalIgnoreCase);
    public static bool Supported(string p) {
        return Audio.Contains(Path.GetExtension(p)) || Regex.IsMatch(p,@"\.(mp4|mov|mkv|avi|webm|flv|ts|m4v|wmv|3gp|mts|m2ts|mpg|mpeg|vob|rmvb)$",RegexOptions.IgnoreCase);
    }
    public Engine(string data,string music,string tools,string root) {
        Data=data; Music=music; Tools=tools; Root=String.IsNullOrEmpty(root)?"":Path.GetFullPath(root);
        Converted=Path.Combine(Music,"音乐仓库");
        Directory.CreateDirectory(Data); Directory.CreateDirectory(Converted);
        string db=Path.Combine(Data,"library.json");
        string mirror=Path.Combine(Music,"轻听.仓库备份.json");
        foreach(string candidate in new[]{db,mirror,db+".bak"}.Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc)){
            try {
                string raw=File.ReadAllText(candidate,Encoding.UTF8);
                if(!raw.Contains("\"Songs\""))continue;
                Library loaded=Json().Deserialize<Library>(raw);
                if(loaded==null || loaded.Songs==null || loaded.Songs.Any(s=>s==null || String.IsNullOrEmpty(s.Name) ||
                    Path.GetFileName(s.Name)!=s.Name || !s.Name.EndsWith(".mp3",StringComparison.OrdinalIgnoreCase)) ||
                    loaded.Songs.GroupBy(s=>s.Name,StringComparer.OrdinalIgnoreCase).Any(g=>g.Count()>1))continue;
                if(loaded.Known==null)loaded.Known=new Dictionary<string,int>();
                if(loaded.Gain<0 || loaded.Gain>48)loaded.Gain=24;
                if(!new[]{128,192,256,320}.Contains(loaded.Rate))loaded.Rate=320;
                foreach(var item in loaded.Songs) {
                    string dst=Path.Combine(Converted,item.Name);
                    if(String.Equals(item.Source,item.Output,StringComparison.OrdinalIgnoreCase))item.Source=dst;
                    item.Output=dst;
                }
                loaded.RestorePlaylists();
                Lib=loaded;
                if(candidate!=db && (!File.Exists(db) || File.ReadAllText(db,Encoding.UTF8)!=raw))
                    Notice="已从备份恢复音乐仓库";
                break;
            }catch(Exception ex) {
                if(!(ex is ArgumentException || ex is InvalidOperationException || ex is FormatException ||
                    ex is OverflowException || ex is InvalidCastException))throw;
            }
        }
        if(Lib==null) {
            Lib=new Library();
            if(File.Exists(db) || File.Exists(mirror)) Notice="仓库记录无法读取，已从 MP3 重建列表";
        }
    }
    public static JavaScriptSerializer Json(){return new JavaScriptSerializer{MaxJsonLength=Int32.MaxValue};}
    public void Save() {
        Lib.SyncPlaylistMembers();
        string p=Path.Combine(Data,"library.json");
        string raw=Json().Serialize(Lib);
        if(!File.Exists(p) || File.ReadAllText(p,Encoding.UTF8)!=raw)Disk.Write(p,raw,p+".bak");
        string mirror=Path.Combine(Music,"轻听.仓库备份.json");
        if(!File.Exists(mirror) || File.ReadAllText(mirror,Encoding.UTF8)!=raw)Disk.Write(mirror,raw,null);
    }
    public static string Hash(string file) {
        using(var f=File.OpenRead(file)) using(var sha=SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(f)).Replace("-","").ToLowerInvariant();
    }
    public static string Unique(string folder,string name,IEnumerable<string> reserved) {
        var set=new HashSet<string>(reserved,StringComparer.OrdinalIgnoreCase);
        string stem=Path.GetFileNameWithoutExtension(name), ext=Path.GetExtension(name);
        string candidate=name;
        for(int i=2; File.Exists(Path.Combine(folder,candidate)) || set.Contains(candidate); i++)
            candidate=stem+" ("+i+")"+ext;
        return candidate;
    }
    public static string Size(long value) {
        if(value>=1073741824) return (value/1073741824d).ToString("0.0")+" GB";
        if(value>=1048576) return (value/1048576d).ToString("0.0")+" MB";
        return Math.Max(1,value/1024)+" KB";
    }
    public static string Time(double value){return value>0 ? ((int)value/60).ToString("00")+":"+((int)value%60).ToString("00") : "—";}
    public static string DigestName(string hash){return String.IsNullOrEmpty(hash)?"":hash.Substring(0,8);}
    public static int ReadGain(string file) {
        if(!file.EndsWith(".mp3",StringComparison.OrdinalIgnoreCase)) return 0;
        using(var f=File.OpenRead(file)) {
            byte[] b=new byte[Math.Min(f.Length,131072)];
            int count=f.Read(b,0,b.Length);
            string tag=Encoding.ASCII.GetString(b,0,count).Replace("\0","");
            var m=Regex.Match(tag,@"QT_ATTENUATION_DB(\d{1,2})",RegexOptions.IgnoreCase);
            return m.Success ? Int32.Parse(m.Groups[1].Value) : 0;
        }
    }
    public void SyncWarehouse(bool checkContents=false) {
        Lib.Songs.RemoveAll(s=>String.IsNullOrEmpty(s.Output) || !File.Exists(s.Output) ||
            (File.GetAttributes(s.Output)&FileAttributes.ReparsePoint)!=0 ||
            !String.Equals(Path.GetDirectoryName(Path.GetFullPath(s.Output)),Converted,StringComparison.OrdinalIgnoreCase) ||
            !String.Equals(s.Name,Path.GetFileName(s.Output),StringComparison.OrdinalIgnoreCase) ||
            new FileInfo(s.Output).Length!=s.Bytes || (checkContents && Hash(s.Output)!=s.OutputHash));
        var paths=new HashSet<string>(Lib.Songs.Select(s=>s.Output),StringComparer.OrdinalIgnoreCase);
        foreach(string p in Directory.EnumerateFiles(Converted,"*.mp3")) {
            if(paths.Contains(p) || !p.EndsWith(".mp3",StringComparison.OrdinalIgnoreCase) ||
                (File.GetAttributes(p)&(FileAttributes.ReparsePoint|FileAttributes.Hidden|FileAttributes.System))!=0)continue;
            string digest=Hash(p); int applied;
            if(!Lib.Known.TryGetValue(digest,out applied)) {
                applied=HasMarker(p)?ReadGain(p):-1;
            }
            var restored=new Song{Source=p,SourceHash=digest,Output=p,OutputHash=digest,BaseGain=applied,Gain=applied,Name=Path.GetFileName(p),Bytes=new FileInfo(p).Length};
            try {
                string log=Run(Path.Combine(Tools,"ffmpeg.exe"),"-nostdin -hide_banner -i "+Quote(p)+" -t 0.05 -map 0:a:0 -f null -",CancellationToken.None);
                restored.Duration=DurationOf(log);
                restored.Rate=Bitrate(log);
            }catch(InvalidDataException){restored.Gain=restored.BaseGain=-1;}
            Lib.Songs.Add(restored);
        }
        Lib.SyncPlaylistMembers();
    }
    public Song Stored(string digest) {
        return Lib.Songs.FirstOrDefault(t=>t.Includes(digest) &&
            String.Equals(Path.GetFullPath(t.Output),Path.Combine(Converted,t.Name),StringComparison.OrdinalIgnoreCase) &&
            File.Exists(t.Output) && (File.GetAttributes(t.Output)&FileAttributes.ReparsePoint)==0 && Hash(t.Output)==t.OutputHash);
    }
    static int Bitrate(string log){
        var rate=Regex.Match(log,@"Audio: mp3[^\r\n]*?([0-9]+) kb/s");
        return rate.Success?int.Parse(rate.Groups[1].Value):0;
    }
    public Song Receive(string file,string name,string digest,CancellationToken token,Func<string,int> identify,bool staged=false) {
        var found=Stored(digest);
        if(found!=null) return found;
        int applied;
        bool known=Lib.Known.TryGetValue(digest,out applied);
        if(!known && file.EndsWith(".mp3",StringComparison.OrdinalIgnoreCase)) {
            applied=ReadGain(file);
            known=applied>0 || HasMarker(file);
        }
        if(!known) applied=identify(name);
        string newName=Unique(Converted,Path.GetFileNameWithoutExtension(name)+".mp3",Lib.Songs.Select(t=>t.Name));
        var s=new Song{Source=file,SourceHash=digest,Name=newName,BaseGain=Math.Max(0,applied)};
        if(applied>=0 && name.EndsWith(".mp3",StringComparison.OrdinalIgnoreCase)) {
            string log=Run(Path.Combine(Tools,"ffmpeg.exe"),"-nostdin -hide_banner -nostats -xerror -i "+Quote(file)+" -map 0:a:0 -f null -",token);
            s.Duration=DurationOf(log); s.Gain=applied; s.OutputHash=digest;
            if(s.Duration<=0) throw new IOException("未能验证设备曲目，已停止操作。");
            s.Rate=Bitrate(log);
            s.Original=StoreOriginal(file,digest,applied,token);
            s.Output=Path.Combine(Converted,newName);
            if(staged && String.Equals(Path.GetPathRoot(file),Path.GetPathRoot(Converted),StringComparison.OrdinalIgnoreCase)){
                token.ThrowIfCancellationRequested();
                File.Move(file,s.Output);
            } else {
                string incoming=Path.Combine(Music,Guid.NewGuid().ToString("N")+".part");
                try {
                    File.Copy(file,incoming);
                    if(Hash(incoming)!=digest) throw new IOException("收回校验失败。");
                    File.Move(incoming,s.Output);
                } finally {if(File.Exists(incoming)) File.Delete(incoming);}
            }
            s.Bytes=new FileInfo(s.Output).Length;
        } else {
            ConvertSong(s,Math.Max(Lib.Gain,s.BaseGain),Lib.Rate,token);
        }
        if(digest!=s.OutputHash)s.RememberVersion(digest);
        s.Source=s.Output;s.SourceHash=s.OutputHash;s.BaseGain=s.Gain;
        Lib.Known[s.OutputHash]=s.Gain; Lib.Songs.Add(s); Save(); return s;
    }
    public static bool HasMarker(string file) {
        using(var f=File.OpenRead(file)) {
            byte[] b=new byte[Math.Min(f.Length,131072)];
            int count=f.Read(b,0,b.Length);
            return Encoding.ASCII.GetString(b,0,count).Replace("\0","").Contains("QT_ATTENUATION_DB");
        }
    }
    public Song Register(string file) {
        file=Path.GetFullPath(file);
        var old=Lib.Songs.FirstOrDefault(s=>String.Equals(s.Output,file,StringComparison.OrdinalIgnoreCase));
        if(old!=null && File.Exists(old.Output) && Hash(file)==old.OutputHash) return old;
        var hash=Hash(file);
        old=Lib.Songs.FirstOrDefault(s=>s.SourceHash==hash || s.Includes(hash) || (s.Original!=null && s.Original.Hash==hash));
        if(old!=null) {
            if(old.SourceHash==hash && !File.Exists(old.Source)) old.Source=file;
            return old;
        }
        int lowered;
        if(!Lib.Known.TryGetValue(hash,out lowered)) lowered=ReadGain(file);
        string name=Path.GetFileNameWithoutExtension(file)+".mp3";
        if(name.Length>165) name=name.Substring(0,148)+"_"+DigestName(hash)+".mp3";
        name=Unique(Converted,name,Lib.Songs.Select(s=>s.Name));
        var item=new Song{Source=file,SourceHash=hash,BaseGain=lowered,Name=name};
        Lib.Songs.Add(item); return item;
    }
    static string Quote(string s){return "\""+s.Replace("\"","")+"\"";}
    static string EncodingLog(StreamReader reader,Action<double> progress){
        var log=new StringBuilder();
        string line;double duration=0;
        while((line=reader.ReadLine())!=null){
            if(duration==0 && line.Contains("Duration:"))duration=DurationOf(line);
            if(line.StartsWith("out_time_us=",StringComparison.Ordinal)){
                long us;
                if(duration>0 && Int64.TryParse(line.Substring(12),out us))
                    progress(Math.Max(0,Math.Min(.94,.94*us/1000000/duration)));
            }
            log.AppendLine(line);
        }
        return log.ToString();
    }
    public static string Run(string exe,string args,CancellationToken token,Action<double> progress=null) {
        token.ThrowIfCancellationRequested();
        if(progress!=null)args="-progress pipe:2 "+args;
        var info=new ProcessStartInfo(exe,args) {UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardErrorEncoding=Encoding.UTF8,WorkingDirectory=Path.GetDirectoryName(exe)};
        using(var p=Process.Start(info)) {
            var errors=progress==null?p.StandardError.ReadToEndAsync():
                System.Threading.Tasks.Task.Run(()=>EncodingLog(p.StandardError,progress));
            var stdout=p.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
            while(!p.WaitForExit(120)) {
                if(token.IsCancellationRequested) {
                    try {p.Kill();} catch {}
                    p.WaitForExit();errors.Wait();stdout.Wait();token.ThrowIfCancellationRequested();
                }
            }
            stdout.Wait(); string log=errors.Result;
            if(p.ExitCode!=0) {
                var lines=log.Split(new[]{'\n','\r'},StringSplitOptions.RemoveEmptyEntries);
                string reason=String.Join(" ",lines.Where(x=>x.IndexOf("error",StringComparison.OrdinalIgnoreCase)>=0 || x.Contains("Invalid ") || x.Contains("No such") || x.Contains("not found")).Take(3));
                throw new InvalidDataException(reason.Length>0 ? reason.Substring(0,Math.Min(reason.Length,500)) : "无法解码此文件，请检查音频格式是否受支持。");
            }
            return log;
        }
    }
    static double DurationOf(string log) {
        var m=Regex.Match(log,@"Duration: (\d+):(\d+):([\d.]+)");
        return m.Success ? int.Parse(m.Groups[1].Value)*3600+int.Parse(m.Groups[2].Value)*60+double.Parse(m.Groups[3].Value,CultureInfo.InvariantCulture) : 0;
    }
    static double? VolumeOf(string log) {
        var m=Regex.Match(log,@"mean_volume: (-?[\d.]+) dB");
        return m.Success ? (double?)double.Parse(m.Groups[1].Value,CultureInfo.InvariantCulture) : null;
    }
    public void ConvertSong(Song s,int gain,int rate,CancellationToken token,Action<double> progress=null) {
        if(s.Output!=null && File.Exists(s.Output))EnsureOriginal(s,s.Gain,token);
        if(s.Original!=null && File.Exists(OriginalPath(s)))
            EncodeSong(s,gain,rate,token,progress,OriginalPath(s),s.Original.Hash,s.Original.Gain,false);
        else EncodeSong(s,gain,rate,token,progress,s.Source,s.SourceHash,s.BaseGain,false);
    }
    public bool AdjustVolume(Song s,int target,int rate,int prior,CancellationToken token,Action<double> progress=null){
        token.ThrowIfCancellationRequested();
        if(target<0 || target>48)throw new IOException("总降幅须在 0 到 48 dB 之间。");
        int current=s.Gain<0?prior:s.Gain;
        if(current<0 || current>48)throw new IOException("请先确认当前降幅。");
        if(!File.Exists(s.Output) || !String.Equals(s.Output,Path.Combine(Converted,s.Name),StringComparison.OrdinalIgnoreCase) ||
            Hash(s.Output)!=s.OutputHash)throw new IOException("仓库文件已改变，请刷新仓库。");
        if(current==target && (rate==0 || rate==s.Rate)){
            if(s.Gain>=0)return false;
            string log=Run(Path.Combine(Tools,"ffmpeg.exe"),"-nostdin -hide_banner -xerror -i "+Quote(s.Output)+" -map 0:a:0 -f null -",token);
            if(!Regex.IsMatch(log,@"Audio: mp3"))throw new IOException("没有有效的 MP3 音轨。");
            token.ThrowIfCancellationRequested();
            EnsureOriginal(s,current,token);
            s.Gain=s.BaseGain=current;Lib.Known[s.OutputHash]=current;
            return true;
        }
        EnsureOriginal(s,current,token);
        if(rate==0)rate=new[]{128,192,256,320}.Contains(s.Rate)?s.Rate:Lib.Rate;
        EncodeSong(s,target,rate,token,progress,OriginalPath(s),s.Original.Hash,s.Original.Gain,true);
        return true;
    }
    void EncodeSong(Song s,int gain,int rate,CancellationToken token,Action<double> progress,
                    string input,string inputHash,int baseline,bool editing){
        if(gain<0 || gain>48 || !new[]{128,192,256,320}.Contains(rate)) throw new ArgumentException("请选择有效的音量和码率。");
        if(baseline<0)throw new IOException("请先确认这首歌是否已经降过音量。");
        if(s.Ready(gain,rate) && Hash(s.Output)==s.OutputHash) {s.Error=null; return;}
        if(!File.Exists(input)) throw new IOException("原文件已移动或设备已断开，请重新添加原文件。");
        if(Hash(input)!=inputHash) throw new IOException("原文件内容已改变，请移除此条目后重新添加。");
        if(gain<baseline) throw new IOException("此文件已降低 "+baseline+" dB。要减少降幅，请添加原始音频。");
        string ff=Path.Combine(Tools,"ffmpeg.exe"), special=Path.Combine(Tools,"av3a","ffmpeg.exe");
        string id=Guid.NewGuid().ToString("N");
        string temp=Path.Combine(Music,"."+id+".part"), wave=Path.Combine(Data,id+".wav");
        string outputName=s.Name;
        string dst=Path.Combine(Converted,outputName);
        bool verifiedPrevious=File.Exists(dst) && String.Equals(s.Output,dst,StringComparison.OrdinalIgnoreCase) && Hash(dst)==s.OutputHash;
        if(editing && !verifiedPrevious)throw new IOException("仓库文件已改变，未覆盖。");
        if(File.Exists(dst) && !verifiedPrevious) {
            outputName=Unique(Converted,s.Name,Lib.Songs.Where(x=>x!=s).Select(x=>x.Name));
            dst=Path.Combine(Converted,outputName);
        }
        string common="-nostdin -hide_banner -nostats -n -i ";
        string cover=null;
        try{
            cover=Artwork.CoverFile(this,input,token);
            if(cover==null && editing && !String.Equals(input,dst,StringComparison.OrdinalIgnoreCase))
                cover=Artwork.CoverFile(this,dst,token);
        }catch(OperationCanceledException){throw;}catch{}
        string map=cover==null?" -map 0:a:0 -vn":" -i "+Quote(cover)+" -map 0:a:0 -map 1:v:0 -c:v copy -disposition:v:0 attached_pic -metadata:s:v:0 title=Cover -metadata:s:v:0 comment=\"Cover (front)\"";
        string opts=map+" -sn -dn -map_metadata 0 -af volumedetect,volume=-"+(gain-baseline)+"dB -ar 44100 -c:a libmp3lame -b:a "+rate+"k -id3v2_version 3 -metadata replaygain_track_gain= -metadata replaygain_track_peak= -metadata replaygain_album_gain= -metadata replaygain_album_peak= -metadata R128_TRACK_GAIN= -metadata R128_ALBUM_GAIN= -metadata QT_ATTENUATION_DB="+gain+" -f mp3 "+Quote(temp);
        try {
            string inputLog;
            try {inputLog=Run(ff,common+Quote(input)+opts,token,progress);}
            catch(InvalidDataException) {
                if(File.Exists(temp)) File.Delete(temp);
                if(!File.Exists(special))throw;
                Run(special,common+Quote(input)+" -map 0:a:0 -vn -ac 2 -c:a pcm_f32le -rf64 auto "+Quote(wave),token);
                inputLog=Run(ff,common+Quote(wave)+opts,token,progress);
            }
            string log=Run(ff,"-nostdin -hide_banner -nostats -xerror -i "+Quote(temp)+" -map 0:a:0 -af volumedetect -f null -",token);
            double seconds=DurationOf(log), original=DurationOf(inputLog);
            if(seconds<=0 || new FileInfo(temp).Length<300) throw new IOException("没有读到可用的音频。");
            if(original>0 && Math.Abs(seconds-original)>Math.Max(1.5,original*.015) && Audio.Contains(Path.GetExtension(input)) && !inputLog.Contains("Estimating duration")) throw new IOException("转换前后时长不一致，已保留原文件。");
            double? a=VolumeOf(inputLog), b=VolumeOf(log);
            if(a.HasValue && b.HasValue && a.Value>-40 && gain-baseline>=6 && b.Value>a.Value-(gain-baseline)+1.5) throw new IOException("降音量校验未通过。");
            token.ThrowIfCancellationRequested();
            string hash=Hash(temp);
            if(s.Original==null)s.Original=StoreOriginal(input,inputHash,baseline,token);
            token.ThrowIfCancellationRequested();
            if(File.Exists(dst)) {
                Disk.Replace(temp,dst,null,delegate{
                    token.ThrowIfCancellationRequested();
                    if(!verifiedPrevious || Hash(dst)!=s.OutputHash)throw new IOException("仓库文件已改变，未覆盖。");
                });
            } else if(editing)throw new IOException("仓库文件已移除，未写入。");
            else File.Move(temp,dst);
            if(verifiedPrevious){
                s.RememberVersion(s.OutputHash);
                s.RememberVersion(s.BeforeCoverHash);
            }
            if(String.Equals(s.Source,dst,StringComparison.OrdinalIgnoreCase)){s.SourceHash=hash;s.BaseGain=gain;}
            if(s.Name!=outputName) {
                if(Lib.Songs.Contains(s))Lib.RenamePlaylistMember(s.Name,outputName);
                s.Name=outputName;
            }
            s.Output=dst; s.OutputHash=hash; s.Gain=gain; s.Rate=rate; s.Duration=seconds;s.BeforeCoverHash=null;
            s.Bytes=new FileInfo(dst).Length; s.Error=null;
            Lib.Known[hash]=gain;
            if(progress!=null)progress(1);
        } finally {
            if(File.Exists(temp)) File.Delete(temp);
            if(File.Exists(wave)) File.Delete(wave);
        }
    }
}
}
