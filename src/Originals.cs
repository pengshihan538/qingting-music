using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace QingTing {
public sealed class OriginalFile {
    public string Name,Hash;
    public int Gain;
    public long Bytes,Ticks;
    public bool Damaged;
    public static OriginalFile From(string file,string hash,int gain){
        var info=new FileInfo(file);
        return new OriginalFile{Name=info.Name,Hash=hash,Gain=gain,Bytes=info.Length,Ticks=info.LastWriteTimeUtc.Ticks};
    }
}

public partial class Engine {
    public string Originals {get{return Path.Combine(Music,"原曲备份库");}}
    public string OriginalPath(Song song){
        var item=song.Original;
        if(item==null || String.IsNullOrEmpty(item.Name) || item.Name!=Path.GetFileName(item.Name)
            || String.IsNullOrEmpty(item.Hash) || item.Gain<0 || item.Gain>48)return null;
        return Path.Combine(item.Gain==0?Originals:Path.Combine(Originals,"已降幅副本"),item.Name);
    }
    public bool HasOriginal(Song s){return s.Original!=null && s.Original.Gain==0 && !s.Original.Damaged && File.Exists(OriginalPath(s));}
    static bool EqualPath(string a,string b){return String.Equals(a,b,StringComparison.OrdinalIgnoreCase);}
    static bool Independent(Song s){return !EqualPath(s.Source,s.Output) && !String.IsNullOrEmpty(s.Source);}
    public bool CanAdjust(Song s,int target){
        return (s.Original!=null && s.Original.Gain<=target && File.Exists(OriginalPath(s))) ||
            (Independent(s) && s.BaseGain>=0 && s.BaseGain<=target && File.Exists(s.Source));
    }

    // Complete and verify an independent copy before committing changes to a warehouse MP3.
    OriginalFile StoreOriginal(string source,string hash,int gain,CancellationToken token){
        token.ThrowIfCancellationRequested();
        if(gain<0 || gain>48)throw new IOException("请先确认原文件的降幅。");
        string folder=gain==0?Originals:Path.Combine(Originals,"已降幅副本");
        Directory.CreateDirectory(folder);
        string name=Path.GetFileName(source);
        string dest=Path.Combine(folder,name);
        if(File.Exists(dest) && Hash(dest)!=hash){
            string stem=Path.GetFileNameWithoutExtension(name);
            name=(stem.Length>126?stem.Substring(0,126):stem)+" ["+DigestName(hash)+"]"+Path.GetExtension(name);
            dest=Path.Combine(folder,name);
            if(File.Exists(dest) && Hash(dest)!=hash)throw new IOException("备份库存在同名的不同文件，已停止覆盖。");
        }
        if(!File.Exists(dest)){
            string temp=Path.Combine(folder,".qt-"+Guid.NewGuid().ToString("N")+".part");
            try{
                var buffer=new byte[512*1024];
                using(var src=File.OpenRead(source))
                using(var dst=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    int n;while((n=src.Read(buffer,0,buffer.Length))>0){
                        token.ThrowIfCancellationRequested();dst.Write(buffer,0,n);
                    }
                    dst.Flush(true);
                }
                if(Hash(temp)!=hash)throw new IOException("原曲备份校验失败，已保留原文件。");
                token.ThrowIfCancellationRequested();File.Move(temp,dest);
            }finally{if(File.Exists(temp))File.Delete(temp);}
        }
        return OriginalFile.From(dest,hash,gain);
    }
    public void EnsureOriginal(Song song,int current,CancellationToken token){
        token.ThrowIfCancellationRequested();
        var path=OriginalPath(song);
        if(File.Exists(path)){
            song.Original.Damaged=Hash(path)!=song.Original.Hash;
            if(song.Original.Damaged)throw new IOException("备份文件内容已变动，请在原曲备份库重新关联。");
            if(song.Original.Gain==0 || !Independent(song) || !File.Exists(song.Source) || song.BaseGain>=song.Original.Gain)return;
        }
        if(Independent(song) && File.Exists(song.Source)){
            if(Hash(song.Source)!=song.SourceHash)throw new IOException("原曲内容已变化，请在原曲备份库重新关联。");
            song.Original=StoreOriginal(song.Source,song.SourceHash,song.BaseGain,token);
        }else if(song.Original!=null){
            throw new IOException("原有备份已移走，请先在原曲备份库找回或重新关联。");
        }else{
            if(!File.Exists(song.Output) || Hash(song.Output)!=song.OutputHash)throw new IOException("仓库副本已改变，请刷新。");
            song.Original=StoreOriginal(song.Output,song.OutputHash,current,token);
        }
    }
    public void LinkOriginal(Song song,string file,CancellationToken token){
        token.ThrowIfCancellationRequested();
        if(!Supported(file) || Disk.Inside(file,Root) || Disk.Inside(file,Converted) ||
            Disk.Inside(file,Path.Combine(Originals,"已降幅副本")))throw new IOException("请选取本机上可播放的原始音频。");
        string hash=Hash(file);
        int gain;
        if(Lib.Songs.Any(s=>s.OutputHash==hash && s.Gain>0) || ReadGain(file)>0 || (Lib.Known.TryGetValue(hash,out gain) && gain>0))
            throw new IOException("这份文件已经降低过音量，请选择未经处理的原曲。");
        var existing=Lib.Songs.FirstOrDefault(s=>HasOriginal(s) && s.Original.Hash==hash);
        if(existing!=null && existing!=song && song!=null)throw new IOException("该原曲已关联到 "+existing.Name+"，请先核对歌曲。");
        if(existing!=null && Hash(OriginalPath(existing))==hash)return;
        Run(Path.Combine(Tools,"ffmpeg.exe"),"-nostdin -hide_banner -xerror -i "+Quote(file)+" -map 0:a:0 -f null -",token);
        if(Hash(file)!=hash)throw new IOException("原曲正在变化，请在复制完成后重试。");
        var backup=StoreOriginal(file,hash,0,token);
        if(song!=null)song.Original=backup;
        Lib.Known[hash]=0;
    }

    public string ScanOriginals(bool fill,CancellationToken token,Action<double,string> progress,bool quick=false){
        Directory.CreateDirectory(Originals);
        var files=Directory.GetFiles(Originals).Where(f=>Supported(f) &&
            (File.GetAttributes(f)&(FileAttributes.ReparsePoint|FileAttributes.Hidden|FileAttributes.System))==0).ToList();
        var found=new Dictionary<string,string>();
        var known=Lib.Songs.Where(s=>HasOriginal(s)).Select(s=>s.Original)
            .GroupBy(o=>o.Name,StringComparer.OrdinalIgnoreCase).ToDictionary(g=>g.Key,g=>g.First(),StringComparer.OrdinalIgnoreCase);
        var errors=new List<string>();
        int index=0,total=Math.Max(1,files.Count+(fill?Lib.Songs.Count:0));
        foreach(string file in files){
            token.ThrowIfCancellationRequested();
            progress((double)index++/total,"核对原曲   "+Path.GetFileName(file));
            try{
                var info=new FileInfo(file);
                OriginalFile item;
                string hash=quick && known.TryGetValue(info.Name,out item) && item.Bytes==info.Length && item.Ticks==info.LastWriteTimeUtc.Ticks?item.Hash:Hash(file);
                if(!found.ContainsKey(hash))found.Add(hash,file);
            }catch(IOException){errors.Add(Path.GetFileName(file)+"  文件被占用，复制完成后请重新匹配。");}
            catch(UnauthorizedAccessException){errors.Add(Path.GetFileName(file)+"  无法读取。");}
        }
        int linked=0;
        foreach(var s in Lib.Songs){
            token.ThrowIfCancellationRequested();
            if(fill)progress((double)index++/total,"补齐备份   "+s.Name);
            try{
                string file;
                if(s.Original!=null && s.Original.Gain==0 && found.TryGetValue(s.Original.Hash,out file)){
                    s.Original=OriginalFile.From(file,s.Original.Hash,0);continue;
                }
                // Never infer identity from a title. A previous version must be unattenuated.
                var candidates=new List<string>();
                if(Independent(s) && s.BaseGain==0)candidates.Add(s.SourceHash);
                if(!Independent(s) && s.Gain==0)candidates.Add(s.OutputHash);
                if(s.Versions!=null)candidates.AddRange(s.Versions);
                bool matched=false;
                foreach(var digest in candidates.Where(h=>!String.IsNullOrEmpty(h)).Distinct()){
                    int gain;
                    if(!found.TryGetValue(digest,out file) || (Lib.Known.TryGetValue(digest,out gain) && gain>0)
                        || (s.OutputHash==digest && s.Gain>0) || ReadGain(file)>0)continue;
                    s.Original=OriginalFile.From(file,digest,0);
                    Lib.Known[digest]=0;matched=true;linked++;break;
                }
                if(matched)continue;
                if(s.Original!=null && s.Original.Gain==0 && File.Exists(OriginalPath(s))){
                    s.Original.Damaged=true;errors.Add(s.Name+"  备份内容已变动，请重新关联。");continue;
                }
                if(fill && (Independent(s) && File.Exists(s.Source) || s.Gain==0)){
                    EnsureOriginal(s,s.Gain,token);if(HasOriginal(s))linked++;
                }
            }catch(IOException e){errors.Add(s.Name+"  "+e.Message);}
            catch(UnauthorizedAccessException e){errors.Add(s.Name+"  "+e.Message);}
        }
        int count=Lib.Songs.Count(HasOriginal);
        string summary="原曲备份库   ·   已备份 "+count+" 首   ·   待补原曲 "+(Lib.Songs.Count-count)+" 首   ·   本次新增 "+linked+" 首";
        if(errors.Count!=0)throw new IOException(summary+"\n\n"+String.Join("\n",errors.Take(10)));
        return summary;
    }
}
}
