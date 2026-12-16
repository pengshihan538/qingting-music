using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace QingTing {
public class TransferRecord {
    public string Id,Volume;
    public List<TransferItem> Files=new List<TransferItem>();
}
public class TransferItem {
    public string Name,Previous,Incoming;
    public int Part,Hold;
}
public partial class Device {
    string journalPath,journalKey;
    public string RecoveryNotice {get;private set;}
    void SetJournal(){
        journalKey=eng.Options==null?serial.ToString("X8")+"-"+root:eng.Options.TargetId;
        journalPath=Path.Combine(eng.JournalDirectory,"transfer-"+Disk.Key(journalKey)+".json");
    }
    string WorkName(string id,int n,string suffix){
        return Path.Combine(root,".qt-"+id+"-"+n+suffix);
    }
    void Begin(SyncPlan plan,List<Song> writes) {
        if(writes.Count==0)return;
        if(File.Exists(journalPath))throw new IOException("上次传输还未清理，请刷新设备。");
        int hold=0;
        var record=new TransferRecord{Id=plan.Id,Volume=journalKey};
        foreach(var song in writes){
            string previous;
            bool replace=plan.Hashes.TryGetValue(song.Name,out previous);
            var f=new TransferItem{Name=song.Name,Previous=previous,Incoming=song.OutputHash,
                Part=record.Files.Count+1,Hold=replace?hold++:-1};
            if(File.Exists(WorkName(record.Id,f.Part,".part")) || (replace && File.Exists(WorkName(record.Id,f.Hold,".old"))))
                throw new IOException("临时文件名冲突，请重试。");
            record.Files.Add(f);
        }
        Disk.Write(journalPath,Engine.Json().Serialize(record),null);
    }
    // Resume cleanup only. A reconnect must never start another sync or delete a playlist.
    void Recover(){
        if(!File.Exists(journalPath))return;
        Check();
        TransferRecord r;
        try{r=Engine.Json().Deserialize<TransferRecord>(File.ReadAllText(journalPath,Encoding.UTF8));}
        catch(Exception ex){throw new IOException("上次传输记录无法读取，未改动设备。",ex);}
        if(r==null || r.Volume!=journalKey || r.Files==null || !Regex.IsMatch(r.Id??"","^[a-f0-9]{32}$") ||
            r.Files.Any(f=>f==null || String.IsNullOrEmpty(f.Name) || Path.GetFileName(f.Name)!=f.Name ||
            !f.Name.EndsWith(".mp3",StringComparison.OrdinalIgnoreCase) || f.Part<1 || f.Hold < -1 ||
            String.IsNullOrEmpty(f.Incoming) || (f.Hold>=0 && String.IsNullOrEmpty(f.Previous))))
            throw new IOException("传输记录与设备不匹配，未改动设备。");
        int cleaned=0,restored=0;
        foreach(var f in r.Files){
            Check();
            string part=WorkName(r.Id,f.Part,".part");
            string old=WorkName(r.Id,f.Hold,".old");
            string dst=Path.Combine(root,f.Name);
            if(f.Hold>=0 && File.Exists(old)){
                if(Engine.Hash(old)!=f.Previous) throw new IOException("中断前的副本有变动，已保留 "+old);
                if(!File.Exists(dst)){
                    Check();File.Move(old,dst);restored++;
                }else if(Engine.Hash(dst)==f.Incoming && eng.Stored(f.Previous)!=null){
                    Check();File.Delete(old);cleaned++;
                }else{
                    string name=Engine.Unique(root,Path.GetFileNameWithoutExtension(f.Name)+" (中断前).mp3",new string[0]);
                    Check();File.Move(old,Path.Combine(root,name));restored++;
                }
                index.Remove(f.Name);
            }
            if(File.Exists(part)){
                Check();File.Delete(part);cleaned++;
            }
        }
        Check();
        File.Delete(journalPath);
        RecoveryNotice="上次传输中断，恢复 "+restored+" 首，清理 "+cleaned+" 个临时文件。请重新核对歌单。";
        SaveIndex();
    }
    void VerifyRetirement(SyncPlan plan,DeviceSong d){
        Check();
        if(!d.Unchanged())throw new IOException("设备曲目已变化，已停止操作，请刷新。");
        if(Engine.Hash(d.Path)!=plan.Hashes[d.Name] || !d.Unchanged()){
            index.Remove(d.Name);SaveIndex();
            throw new IOException("检测到同名文件内容变化，未移除「"+d.Name+"」。请重新核对后再操作。");
        }
        plan.ReadBytes+=d.Size;
        Check();
    }
}
}
