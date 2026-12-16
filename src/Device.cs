using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Text;
using System.Security.Cryptography;

namespace QingTing {
public class VerifiedTrack {
    public long Bytes, Modified, Created;
    public string Digest;
    public bool Matches(DeviceSong song) {
        return song.Size==Bytes && song.Ticks==Modified && song.Created==Created &&
            !String.IsNullOrEmpty(Digest) && Digest.Length==64;
    }
}
public class SyncPlan : IDisposable {
    internal readonly Device Owner;
    internal readonly List<DeviceSong> Old;
    internal readonly List<Song> Wanted;
    internal readonly Dictionary<string,string> Hashes=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
    internal readonly Dictionary<string,string> Pending=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
    internal readonly string Id=Guid.NewGuid().ToString("N");
    internal readonly string Scratch;
    public readonly List<Song> Same=new List<Song>(), Covers=new List<Song>(), New=new List<Song>(), Changed=new List<Song>();
    public readonly List<DeviceSong> Remove=new List<DeviceSong>(), Receive=new List<DeviceSong>();
    public readonly bool ReceiveOnly;
    public bool IncludeCovers;
    public int Checked, Received, Written;
    public long ReadBytes, WrittenBytes;
    public List<Song> Writes {get{
        return New.Concat(Changed).Concat(IncludeCovers?Covers:Enumerable.Empty<Song>()).ToList();
    }}
    public int Kept {get{return Same.Count+(IncludeCovers?0:Covers.Count);}}
    public bool NothingToDo {get{return Writes.Count==0 && Remove.Count==0 && Receive.Count==0;}}
    internal SyncPlan(Device owner,Engine eng,List<DeviceSong> old,List<Song> add,bool receiveOnly) {
        Owner=owner;Old=new List<DeviceSong>(old);Wanted=new List<Song>(add);ReceiveOnly=receiveOnly;
        Scratch=Path.Combine(eng.Data,"transfer-"+Id);
    }
    public void Dispose(){
        try{
            if(Directory.Exists(Scratch)){
                foreach(string temp in Pending.Values)if(File.Exists(temp) && Path.GetDirectoryName(temp)==Scratch)File.Delete(temp);
                Directory.Delete(Scratch,false);
            }
        }catch(IOException){}catch(UnauthorizedAccessException){}
    }
}
public partial class Device {
    readonly Engine eng;
    readonly string root;
    readonly uint serial;
    readonly string indexPath;
    readonly Func<string,bool?> readDirtyFlag;
    readonly Dictionary<string,VerifiedTrack> index=new Dictionary<string,VerifiedTrack>(StringComparer.OrdinalIgnoreCase);
    public bool CanWrite {get{return FileSystemDirty==false;}}
    public bool? FileSystemDirty {get;private set;}
    public string WriteBlockMessage {
        get{return FileSystemDirty==true ?
            "Windows 标记此盘需要修复。可收回歌曲，请先在资源管理器中修复，再刷新设备。":
            "无法核实设备的文件系统状态。可收回歌曲，请重新连接或在 Windows 中检查设备。";}
    }
    public Device(Engine engine):this(engine,DeviceProtection.ReadDirtyFlag){}
    internal Device(Engine engine,Func<string,bool?> readDirtyFlag) {
        eng=engine;root=eng.Root;serial=Volume();
        this.readDirtyFlag=readDirtyFlag;
        FileSystemDirty=null;
        SetJournal();
        string key=Disk.Key(engine.Options==null?root:journalKey).Substring(0,12);
        indexPath=Path.Combine(eng.Data,"device-"+serial.ToString("X8")+"-"+key+".json");
        try {
            if(File.Exists(indexPath)){
                var data=Engine.Json().Deserialize<Dictionary<string,VerifiedTrack>>(File.ReadAllText(indexPath,Encoding.UTF8));
                if(data!=null)foreach(var pair in data)if(pair.Value!=null)index[pair.Key]=pair.Value;
            }
        }catch {index.Clear();}
    }
    void SaveIndex() {
        try {
            string next=indexPath+".tmp";
            File.WriteAllText(next,Engine.Json().Serialize(index),new UTF8Encoding(false));
            if(File.Exists(indexPath))File.Replace(next,indexPath,null,true);else File.Move(next,indexPath);
        }catch(IOException){}catch(UnauthorizedAccessException){}
    }
    uint Volume(){
        uint sn=Disk.Volume(root);
        if(eng.Options!=null && (root!=eng.Root || Disk.Identity(new DriveInfo(root))!=eng.Options.TargetId))
            throw new IOException("当前磁盘与已选设备不匹配，请重新选择。");
        return sn;
    }
    public void Check(){if(Volume()!=serial) throw new IOException("检测到设备已更换，请刷新列表后重试。");}
    public void ResetVerification(){Check();index.Clear();SaveIndex();}
    void VerifyWritable() {
        Check();
        FileSystemDirty=readDirtyFlag(root);
        Check();
        if(!CanWrite)throw new IOException(WriteBlockMessage);
    }
    public void Eject(CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        Check();
        uint? node;
        try{node=DeviceProtection.FindEjectNode(root);}
        catch(System.Management.ManagementException ex){
            throw new IOException("无法核对要弹出的设备，请使用 Windows 任务栏的「安全删除硬件」。",ex);
        }
        if(!node.HasValue)throw new IOException("此设备无法在轻听内安全弹出，请使用 Windows 任务栏的「安全删除硬件」。");
        ct.ThrowIfCancellationRequested();
        Check();
        DeviceProtection.Eject(node.Value);
        for(int attempt=0;attempt<20;attempt++){
            try{Check();}catch(IOException){return;}
            Thread.Sleep(100);
        }
        throw new IOException("Windows 已接受弹出请求，但卷仍在线，请等系统确认后再拔线。");
    }
    public List<DeviceSong> Scan(){
        Check();
        FileSystemDirty=readDirtyFlag(root);
        Check();
        if(CanWrite)Recover();
        var files=Directory.EnumerateFiles(root).Where(p=>Engine.Audio.Contains(Path.GetExtension(p)) && (File.GetAttributes(p)&(FileAttributes.Hidden|FileAttributes.System|FileAttributes.ReparsePoint))==0)
            .OrderBy(p=>p,StringComparer.CurrentCultureIgnoreCase).Select(p=>new DeviceSong(p)).ToList();
        var valid=new HashSet<string>(files.Where(x=>Known(x)!=null).Select(x=>x.Name),StringComparer.OrdinalIgnoreCase);
        var drop=index.Keys.Where(k=>!valid.Contains(k)).ToList();
        if(drop.Count>0){foreach(var k in drop)index.Remove(k);SaveIndex();}
        return files;
    }
    public string Known(DeviceSong f){
        VerifiedTrack v;
        return index.TryGetValue(f.Name,out v) && v.Matches(f)?v.Digest:null;
    }
    void Remember(DeviceSong f,string hash){
        index[f.Name]=new VerifiedTrack{Bytes=f.Size,Modified=f.Ticks,Created=f.Created,Digest=hash};
    }
    static void Copy(string from,string to,CancellationToken ct,Action<double> segment) {
        byte[] buf=new byte[262144];
        using(var input=new FileStream(from,FileMode.Open,FileAccess.Read,FileShare.Read,buf.Length,FileOptions.SequentialScan))
        using(var output=new FileStream(to,FileMode.CreateNew,FileAccess.Write,FileShare.None,buf.Length,FileOptions.SequentialScan)) {
            int count;
            while((count=input.Read(buf,0,buf.Length))>0) {
                ct.ThrowIfCancellationRequested();
                output.Write(buf,0,count);
                segment((double)input.Position/Math.Max(1,input.Length));
            }
            output.Flush(true);
        }
    }
    // Buffer one song at a time. Read the device only once on a cache miss.
    string Inspect(SyncPlan plan,DeviceSong d,CancellationToken ct,Action<double> segment){
        string cached=Known(d);
        if(cached!=null)return cached;
        bool small=d.Size<=32L*1024*1024;
        string tmp=Path.Combine(plan.Scratch,d.Name);
        if(!small){Directory.CreateDirectory(plan.Scratch);plan.Pending[d.Name]=tmp;}
        string hash;
        using(var output=small?(Stream)new MemoryStream((int)d.Size):new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        using(var sha=SHA256.Create())
        using(var input=new FileStream(d.Path,FileMode.Open,FileAccess.Read,FileShare.Read,262144,FileOptions.SequentialScan)){
            var b=new byte[262144];int n;
            while((n=input.Read(b,0,b.Length))!=0){
                ct.ThrowIfCancellationRequested();output.Write(b,0,n);sha.TransformBlock(b,0,n,null,0);
                plan.ReadBytes+=n;segment((double)input.Position/Math.Max(1,d.Size));
            }
            sha.TransformFinalBlock(new byte[0],0,0);hash=BitConverter.ToString(sha.Hash).Replace("-","").ToLowerInvariant();
            if(input.Position!=d.Size || !d.Unchanged())throw new IOException("核对时歌曲发生变化，请刷新后重试。");
            if(small && !eng.Lib.Songs.Any(s=>s.Includes(hash))){
                Directory.CreateDirectory(plan.Scratch);
                plan.Pending[d.Name]=tmp;
                using(var outFile=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    ((MemoryStream)output).WriteTo(outFile);
            }
        }
        Remember(d,hash);plan.Checked++;return hash;
    }
    void ValidateSong(Song s){
        if(s.Gain<0)throw new IOException("「"+s.Name+"」的降幅待确认，请在仓库选中后点击「重新转换」。");
        if(s.Name!=Path.GetFileName(s.Name) || !s.Name.EndsWith(".mp3",StringComparison.OrdinalIgnoreCase)
            || !String.Equals(Path.GetFullPath(s.Output),Path.Combine(eng.Converted,s.Name),StringComparison.OrdinalIgnoreCase)
            || !File.Exists(s.Output) || (File.GetAttributes(s.Output)&FileAttributes.ReparsePoint)!=0 || new FileInfo(s.Output).Length!=s.Bytes)
            throw new IOException("仓库歌曲已改变，请刷新后重试。");
    }
    public SyncPlan Prepare(List<DeviceSong> touched,List<Song> add,bool receiveOnly,CancellationToken ct,Action<double,string> progress){
        Check();ct.ThrowIfCancellationRequested();
        if(!receiveOnly)VerifyWritable();
        var plan=new SyncPlan(this,eng,touched,add,receiveOnly);
        try {
            var wanted=add.ToDictionary(s=>s.Name,StringComparer.OrdinalIgnoreCase);
            var old=touched.ToDictionary(d=>d.Name,StringComparer.OrdinalIgnoreCase);
            if(receiveOnly && add.Count>0)throw new InvalidOperationException("收回操作不能同时写入歌曲。");
            foreach(var s in add){
                ValidateSong(s);
                if(File.Exists(Path.Combine(root,s.Name)) && !old.ContainsKey(s.Name))throw new IOException("设备上出现了新的同名文件，请刷新后重试。");
                if(!old.ContainsKey(s.Name))plan.New.Add(s);
            }
            int missing=touched.Count(d=>Known(d)==null),i=0;
            foreach(var d in touched){
                ct.ThrowIfCancellationRequested();
                if(!String.Equals(Path.Combine(root,d.Name),d.Path,StringComparison.OrdinalIgnoreCase) || !Engine.Audio.Contains(Path.GetExtension(d.Path)) || !d.Unchanged())throw new IOException("设备列表已变化，请刷新后重试。");
                if(Known(d)==null){Check();i++;progress((i-1d)/missing,"核对未记录的歌曲  "+i+" / "+missing+"   "+d.Name);}
                string hash=Inspect(plan,d,ct,x=>progress((i-1+x)/Math.Max(1,missing),"核对未记录的歌曲  "+i+" / "+missing+"   "+d.Name));
                plan.Hashes.Add(d.Name,hash);
                Song current;
                if(wanted.TryGetValue(d.Name,out current)){
                    if(current.OutputHash==hash){plan.Same.Add(current);continue;}
                    if(current.BeforeCoverHash==hash){plan.Covers.Add(current);continue;}
                    plan.Changed.Add(current);
                } else if(!receiveOnly)plan.Remove.Add(d);
                if(eng.Stored(hash)==null)plan.Receive.Add(d);
            }
            Check();ct.ThrowIfCancellationRequested();
            return plan;
        }catch{plan.Dispose();throw;}
        finally{if(plan.Checked>0)SaveIndex();}
    }
    public int Apply(List<DeviceSong> touched,List<Song> add,bool receiveOnly,CancellationToken ct,Action<double,string> progress,Func<string,int> identify) {
        using(var plan=Prepare(touched,add,receiveOnly,ct,progress))return Commit(plan,ct,progress,identify);
    }
    public int Commit(SyncPlan plan,CancellationToken ct,Action<double,string> progress,Func<string,int> identify){
        if(plan.Owner!=this)throw new InvalidOperationException("设备发生变化。");
        Check();ct.ThrowIfCancellationRequested();
        if(!plan.ReceiveOnly)VerifyWritable();
        if(plan.Old.Any(d=>!d.Unchanged()))throw new IOException("设备曲目已变化，请刷新后重试。");
        var writes=plan.Writes;
        var old=plan.Old.ToDictionary(d=>d.Name,StringComparer.OrdinalIgnoreCase);
        var retire=new List<DeviceSong>(plan.Remove);
        retire.AddRange(writes.Where(s=>old.ContainsKey(s.Name)).Select(s=>old[s.Name]));
        foreach(var s in writes){
            ValidateSong(s);
            if(Engine.Hash(s.Output)!=s.OutputHash)throw new IOException("仓库歌曲发生变化，请重新转换。");
            if(!old.ContainsKey(s.Name) && File.Exists(Path.Combine(root,s.Name)))throw new IOException("设备上出现同名曲目，请刷新后重试。");
        }
        if(writes.Sum(s=>s.Bytes)>new DriveInfo(Path.GetPathRoot(root)).AvailableFreeSpace)
            throw new IOException("设备可用空间不足，请先从设备删除一些已有仓库副本的歌曲。");
        var receipts=new Dictionary<string,Song>(StringComparer.OrdinalIgnoreCase);
        var staged=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var replaced=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var installed=new List<Song>();
        double total=Math.Max(1,writes.Count+plan.Receive.Count),done=0;
        bool committed=false; int deleted=0;
        try{
            foreach(var d in plan.Receive){
                ct.ThrowIfCancellationRequested();Check();
                string digest=plan.Hashes[d.Name];
                var existing=eng.Stored(digest);
                if(existing!=null){receipts[d.Name]=existing;done++;continue;}
                string status="收回仓库缺少的歌曲  "+(done+1)+" / "+plan.Receive.Count+"   "+d.Name;
                progress(done/total,status);
                string tmp;
                if(!plan.Pending.TryGetValue(d.Name,out tmp)){
                    Directory.CreateDirectory(plan.Scratch);
                    tmp=Path.Combine(plan.Scratch,d.Name);
                    plan.Pending[d.Name]=tmp;
                    Copy(d.Path,tmp,ct,x=>progress((done+.94*x)/total,status));
                    plan.ReadBytes+=d.Size;
                }
                if(!d.Unchanged() || Engine.Hash(tmp)!=digest) {
                    index.Remove(d.Name);throw new IOException("收回时歌曲发生变化，已停止，请刷新后重试。");
                }
                int before=eng.Lib.Songs.Count;
                var receipt=eng.Receive(tmp,d.Name,digest,ct,identify,true);
                if(eng.Lib.Songs.Count>before)plan.Received++;
                receipts[d.Name]=receipt;
                done++;
            }
            if(plan.ReceiveOnly)return plan.Received;
            if(writes.Count==0 && retire.Count==0)return plan.Received;
            if(writes.Count>0 || retire.Count>0)VerifyWritable();
            Begin(plan,writes);
            int pos=0;
            foreach(var s in writes){
                ct.ThrowIfCancellationRequested();Check();
                string status="仅写入变动的歌曲  "+(++pos)+" / "+writes.Count+"   "+s.Name;
                progress(done/total,status);
                string temp=Path.Combine(root,".qt-"+plan.Id+"-"+pos+".part");
                if(File.Exists(temp))throw new IOException("设备存在临时文件，请刷新后重试。");
                staged.Add(s.Name,temp);
                Copy(s.Output,temp,ct,x=>progress((done+.9*x)/total,status));
                plan.WrittenBytes+=s.Bytes;
                progress((done+.92)/total,"校验写入  "+pos+" / "+writes.Count+"   "+s.Name);
                if(Engine.Hash(temp)!=s.OutputHash)throw new IOException("新歌校验失败，设备旧歌尚未移除。");
                done++;
            }
            // Recheck local copies after the confirmation window and any slow writes.
            foreach(var d in retire){
                ct.ThrowIfCancellationRequested();
                Song receipt;
                bool safe=receipts.TryGetValue(d.Name,out receipt)
                    ? File.Exists(receipt.Output) && Engine.Hash(receipt.Output)==receipt.OutputHash
                    : eng.Stored(plan.Hashes[d.Name])!=null;
                if(!safe)throw new IOException("仓库副本已改变，未删除设备里的 "+d.Name+"。请刷新后重试。");
            }
            Check();ct.ThrowIfCancellationRequested();
            if(plan.Old.Any(d=>!d.Unchanged()))throw new IOException("写入期间设备内容发生变化，请刷新重试。");
            progress(.99,"正在更新设备曲目，请保持连接…");
            foreach(var s in writes) {
                Check();
                string dst=Path.Combine(root,s.Name);
                if(old.ContainsKey(s.Name)){
                    progress(.99,"正在核对待替换的文件   "+s.Name);
                    VerifyRetirement(plan,old[s.Name]);
                    string hold=Path.Combine(root,".qt-"+plan.Id+"-"+replaced.Count+".old");
                    File.Move(dst,hold);replaced.Add(s.Name,hold);
                }
                File.Move(staged[s.Name],dst);installed.Add(s);
                var installedFile=new DeviceSong(dst);
                if(installedFile.Size!=s.Bytes)throw new IOException("更新后文件大小不符。");
                Remember(installedFile,s.OutputHash);
            }
            plan.Written=installed.Count;committed=true;
            foreach(string hold in replaced.Values){Check();File.Delete(hold);}
            foreach(var d in plan.Remove){
                Check();
                progress(.99,"删除前核对  "+(deleted+1)+" / "+plan.Remove.Count+"   "+d.Name);
                VerifyRetirement(plan,d);
                File.Delete(d.Path);index.Remove(d.Name);deleted++;
            }
            return plan.Received;
        }catch(Exception ex){
            if(!committed){
                try{
                    Check();
                    foreach(var song in installed){
                        string dst=Path.Combine(root,song.Name);
                        if(File.Exists(dst) && Engine.Hash(dst)==song.OutputHash)File.Delete(dst);
                        index.Remove(song.Name);
                    }
                    foreach(var entry in replaced){
                        Check();string dst=Path.Combine(root,entry.Key);
                        if(!File.Exists(dst))File.Move(entry.Value,dst);
                        index.Remove(entry.Key);
                    }
                }catch{}
            }
            if(ex is OperationCanceledException)throw;
            throw new IOException(ex.Message+(committed?"\n已写入 "+plan.Written+" 首，已从设备删除 "+deleted+" 首。":"")+(plan.Received>0?"\n已收回的歌曲保留在仓库。":""),ex);
        }finally{
            try{
                Check();
                foreach(string tmp in staged.Values){Check();if(File.Exists(tmp))File.Delete(tmp);}
                if(writes.Count>0 && !replaced.Values.Any(File.Exists) && File.Exists(journalPath)){
                    Check();
                    var pending=Engine.Json().Deserialize<TransferRecord>(File.ReadAllText(journalPath,Encoding.UTF8));
                    if(pending.Id==plan.Id)File.Delete(journalPath);
                }
            }catch{}
            SaveIndex();
        }
    }
}
}
