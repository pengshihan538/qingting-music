using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
namespace QingTing {
public static class Artwork {
    static readonly SemaphoreSlim slots=new SemaphoreSlim(2);
    static string Key(FileInfo f) {
        string tag=f.FullName.ToLowerInvariant()+"|"+f.Length+"|"+f.LastWriteTimeUtc.Ticks;
        using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(tag))).Replace("-","");
    }
    public static string CoverFile(Engine eng,string input,CancellationToken token) {
        if(String.IsNullOrEmpty(input) || !File.Exists(input)) return null;
        string dir=Path.Combine(eng.Data,"Covers");
        Directory.CreateDirectory(dir);
        string target=Path.Combine(dir,Key(new FileInfo(input))+".jpg");
        if(File.Exists(target)) return target;
        if(File.Exists(target+".none"))return null;
        string temp=Path.Combine(dir,Guid.NewGuid().ToString("N")+".jpg");
        try {
            Engine.Run(Path.Combine(eng.Tools,"ffmpeg.exe"),
                "-nostdin -hide_banner -loglevel error -n -i \""+input+"\" -map 0:v:disp:attached_pic -frames:v 1 -an -sn -vf scale=500:500:force_original_aspect_ratio=decrease -q:v 3 -f image2 -update 1 \""+temp+"\"",token);
            if(File.Exists(temp) && new FileInfo(temp).Length>0) {
                if(!File.Exists(target))File.Move(temp,target);
                return target;
            }
        } catch(InvalidDataException) {
            if(File.Exists(input)) File.WriteAllText(target+".none","");
        } catch(IOException) {if(File.Exists(target))return target;}
        finally {try{if(File.Exists(temp))File.Delete(temp);}catch{}}
        return null;
    }
    public static async Task<BitmapSource> Get(Engine eng,string source,string fallback,CancellationToken token) {
        try {
            await slots.WaitAsync(token).ConfigureAwait(false);
            try {
                return await Task.Run<BitmapSource>(delegate {
                    token.ThrowIfCancellationRequested();
                    string cover=CoverFile(eng,source,token);
                    if(cover==null && !String.Equals(source,fallback,StringComparison.OrdinalIgnoreCase))
                        cover=CoverFile(eng,fallback,token);
                    if(cover==null)return null;
                    var image=new BitmapImage();
                    using(var f=File.OpenRead(cover)) {
                        image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;
                        image.StreamSource=f;image.DecodePixelWidth=112;image.EndInit();image.Freeze();
                    }
                    return image;
                },token).ConfigureAwait(false);
            } finally {slots.Release();}
        } catch(Exception) {return null;}
    }
}
}
