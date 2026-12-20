using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace QingTing {
internal static class Disk {
    public static void Write(string path,string text,string backup) {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            byte[] bytes=new UTF8Encoding(false).GetBytes(text);
            using(var f=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                f.Write(bytes,0,bytes.Length);f.Flush(true);
            }
            if(!File.Exists(path)){File.Move(tmp,path);return;}
            Replace(tmp,path,backup);
        }finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
    // Retry only transient Windows file locks. Revalidate the old MP3 on every attempt.
    public static void Replace(string tmp,string path,string backup,Action validate=null){
        for(int attempt=0;;attempt++){
            if(validate!=null)validate();
            try{File.Replace(tmp,path,backup,true);return;}
            catch(IOException ex){
                int code=ex.HResult & 0xffff;
                if(attempt>=3 || (code!=32 && code!=33 && code!=1175) ||
                    !File.Exists(path) || !File.Exists(tmp))throw;
                System.Threading.Thread.Sleep(40 << attempt);
            }
        }
    }
    public static string Key(string s){
        using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(s.ToUpperInvariant()))).Replace("-","").Substring(0,20);
    }
    public static bool Inside(string path,string folder){
        if(String.IsNullOrEmpty(folder)||String.IsNullOrEmpty(path))return false;
        return (Path.GetFullPath(path).TrimEnd('\\')+"\\").StartsWith(Path.GetFullPath(folder).TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase);
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool GetVolumeInformation(string path,StringBuilder name,int namesize,out uint sn,out uint max,out uint flags,StringBuilder fs,int fsize);
    public static uint Volume(string root){
        uint sn,max,flags;
        if(String.IsNullOrEmpty(root)||!Directory.Exists(root) || !GetVolumeInformation(Path.GetPathRoot(root),null,0,out sn,out max,out flags,null,0))
            throw new IOException("设备未连接，请连接后刷新。");
        return sn;
    }
    public static string Identity(DriveInfo drive) {
        string path=drive.RootDirectory.FullName;
        return Volume(path).ToString("X8")+"-"+drive.TotalSize+"-"+drive.DriveFormat;
    }
}
public class Target {
    public string Id,Root,Caption;
    public bool Fixed;
    public override string ToString(){return Caption;}
}
public class Preferences {
    public string SourceFolder="",MusicHome="",TargetId="",TargetLabel="";
    [System.Web.Script.Serialization.ScriptIgnore] public string Home;
    [System.Web.Script.Serialization.ScriptIgnore] public string DefaultMusic;
    public static Preferences Read(string home,string music) {
        Preferences p=null;
        string path=Path.Combine(home,"settings.json");
        foreach(string file in new[]{path,path+".bak"}){
            if(!File.Exists(file))continue;
            try{p=Engine.Json().Deserialize<Preferences>(File.ReadAllText(file,Encoding.UTF8));if(p!=null)break;}
            catch(ArgumentException){}catch(InvalidOperationException){}
        }
        if(p==null)p=new Preferences();
        p.Home=home;p.DefaultMusic=music;
        if(String.IsNullOrWhiteSpace(p.MusicHome))p.MusicHome=music;
        return p;
    }
    public Preferences Copy(){return (Preferences)MemberwiseClone();}
    public void Save(){
        string path=Path.Combine(Home,"settings.json");
        Disk.Write(path,Engine.Json().Serialize(this),path+".bak");
    }
    public string DataPath(){
        return String.Equals(MusicHome,DefaultMusic,StringComparison.OrdinalIgnoreCase)?Home:
            Path.Combine(Home,"Libraries",Disk.Key(MusicHome.TrimEnd('\\')));
    }
    public Engine Open(string tools){
        if(DataPath()!=Home && !Directory.Exists(MusicHome))
            throw new IOException("找不到仓库位置，请连接存储盘或重新选择仓库。");
        var e=new Engine(DataPath(),MusicHome,tools,"");
        e.SyncWarehouse();
        if(String.IsNullOrWhiteSpace(SourceFolder)){
            SourceFolder=e.Lib.Songs.Where(s=>!String.IsNullOrEmpty(s.Source) && !Disk.Inside(s.Source,e.Converted))
                .Select(s=>Path.GetDirectoryName(s.Source)).Where(Directory.Exists).GroupBy(x=>x,StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g=>g.Count()).Select(g=>g.Key).FirstOrDefault()??Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
        }
        e.Bind(this);
        return e;
    }
    public IEnumerable<Target> Targets(){
        var result=new List<Target>();
        foreach(var drive in DriveInfo.GetDrives()){
            try{
                string r=drive.RootDirectory.FullName;
                if((drive.DriveType!=DriveType.Removable && drive.DriveType!=DriveType.Fixed) ||
                    Disk.Inside(Environment.SystemDirectory,r) || Disk.Inside(Home,r) || Disk.Inside(MusicHome,r) ||
                    Disk.Inside(SourceFolder,r) || Disk.Inside(AppDomain.CurrentDomain.BaseDirectory,r) || !drive.IsReady)continue;
                string id=Disk.Identity(drive);
                var t=new Target{Id=id,Root=r,Fixed=drive.DriveType==DriveType.Fixed};
                t.Caption=r.Substring(0,2)+"   "+(String.IsNullOrEmpty(drive.VolumeLabel)?"未命名":drive.VolumeLabel)+
                    "   ·   "+Engine.Size(drive.TotalSize)+(t.Fixed?"   ·   固定磁盘":"   ·   可移动");
                result.Add(t);
            }catch(IOException){}catch(UnauthorizedAccessException){}catch(ArgumentException){}
        }
        return result.OrderBy(t=>t.Fixed).ThenBy(t=>t.Root);
    }
    public string FindRoot(){
        if(String.IsNullOrEmpty(TargetId))return "";
        var matching=Targets().Where(t=>t.Id==TargetId).ToList();
        return matching.Count==1?matching[0].Root:"";
    }
}
}
