using System;
using System.Collections.Generic;
using System.Linq;

namespace QingTing {
public class Playlist {
    public string Name {get;set;}
    // Warehouse filenames are unique. They stay the same when the warehouse moves.
    public List<string> Members {get;set;}
    public Playlist(){Members=new List<string>();}
    public bool Contains(string name){return Members.Contains(name,StringComparer.OrdinalIgnoreCase);}
}

public partial class Library {
    const string FavoritesName="我喜欢的音乐";
    static readonly StringComparer NameComparer=StringComparer.OrdinalIgnoreCase;
    public List<Playlist> Playlists=new List<Playlist>{new Playlist{Name=FavoritesName}};

    static string CleanName(string name){
        name=(name??"").Trim();
        if(name.Length==0)throw new ArgumentException("请输入歌单名称。");
        if(name.Length>40)throw new ArgumentException("歌单名称最多 40 个字符。");
        if(name.Any(Char.IsControl) || name.Contains("\u2028") || name.Contains("\u2029"))
            throw new ArgumentException("歌单名称不能包含换行或控制字符。");
        if(name=="全部音乐")throw new ArgumentException("「全部音乐」是系统名称，请换一个名字。");
        return name;
    }
    string CheckName(string name,Playlist editing){
        name=CleanName(name);
        if(Playlists.Any(p=>p!=editing && NameComparer.Equals(p.Name,name)))
            throw new ArgumentException("已有同名歌单，请换一个名字。");
        return name;
    }
    void CheckPlaylist(Playlist p,bool customOnly=false){
        if(p==null || !Playlists.Contains(p))throw new ArgumentException("在当前仓库中找不到这个歌单。");
        if(customOnly && p==Playlists[0])throw new ArgumentException("「我喜欢的音乐」不能重命名或删除。");
    }
    public Playlist CreatePlaylist(string name){
        var p=new Playlist{Name=CheckName(name,null)};
        Playlists.Add(p);
        return p;
    }
    public void RenamePlaylist(Playlist p,string name){
        CheckPlaylist(p,true);
        p.Name=CheckName(name,p);
    }
    public void DeletePlaylist(Playlist p){
        CheckPlaylist(p,true);
        Playlists.Remove(p);
    }
    public int AddToPlaylist(Playlist p,IEnumerable<string> names){
        CheckPlaylist(p);
        var index=Songs.ToDictionary(s=>s.Name,NameComparer);
        var seen=new HashSet<string>(p.Members,NameComparer);
        var additions=new List<string>();
        foreach(var name in names){
            Song s;
            if(name!=null && index.TryGetValue(name,out s) && seen.Add(s.Name))additions.Add(s.Name);
        }
        p.Members.AddRange(additions);
        return additions.Count;
    }
    public int RemoveFromPlaylist(Playlist p,IEnumerable<string> names){
        CheckPlaylist(p);
        var remove=new HashSet<string>(names,NameComparer);
        return p.Members.RemoveAll(remove.Contains);
    }
    public bool MoveInPlaylist(Playlist p,string name,int direction){
        CheckPlaylist(p);
        if(direction!=1 && direction!=-1)return false;
        int i=p.Members.FindIndex(n=>NameComparer.Equals(n,name)),j=i+direction;
        if(i<0 || j<0 || j>=p.Members.Count)return false;
        string item=p.Members[i];
        p.Members[i]=p.Members[j];
        p.Members[j]=item;
        return true;
    }
    public bool PlaceInPlaylist(Playlist p,IEnumerable<string> names,string anchor,bool after){
        CheckPlaylist(p);
        var selected=new HashSet<string>(names,NameComparer);
        if(selected.Contains(anchor))return false;
        var ordered=p.Members.Where(selected.Contains).ToList();
        if(ordered.Count==0)return false;
        var rest=p.Members.Where(name=>!selected.Contains(name)).ToList();
        int at=rest.FindIndex(n=>NameComparer.Equals(n,anchor));
        if(at<0)return false;
        rest.InsertRange(at+(after?1:0),ordered);
        if(rest.SequenceEqual(p.Members))return false;
        p.Members.Clear();p.Members.AddRange(rest);
        return true;
    }

    internal void RenamePlaylistMember(string previous,string current){
        foreach(var p in Playlists){
            int i=p.Members.FindIndex(n=>NameComparer.Equals(n,previous));
            if(i>=0)p.Members[i]=current;
        }
    }

    // Only used while opening the database. Merge duplicate lists in saved order.
    internal void RestorePlaylists(){
        var restored=new List<Playlist>();
        var byName=new Dictionary<string,Playlist>(NameComparer);
        foreach(var p in Playlists??new List<Playlist>()){
            if(p==null)continue;
            try{p.Name=CleanName(p.Name);}catch(ArgumentException){continue;}
            if(p.Members==null)p.Members=new List<string>();
            Playlist first;
            if(byName.TryGetValue(p.Name,out first))first.Members.AddRange(p.Members);
            else {
                byName.Add(p.Name,p);
                if(p.Name==FavoritesName)restored.Insert(0,p);
                else restored.Add(p);
            }
        }
        if(!byName.ContainsKey(FavoritesName))restored.Insert(0,new Playlist{Name=FavoritesName});
        Playlists=restored;
        SyncPlaylistMembers();
    }

    // Retain the live playlist and membership objects across refreshes and saves.
    internal void SyncPlaylistMembers(){
        if(!Playlists.Any(p=>p.Members.Count!=0))return;
        var index=Songs.ToDictionary(s=>s.Name,NameComparer);
        foreach(var p in Playlists){
            var seen=new HashSet<string>(NameComparer);
            p.Members.RemoveAll(n=>n==null || !index.ContainsKey(n) || !seen.Add(n));
            for(int i=0;i<p.Members.Count;i++){
                string name=index[p.Members[i]].Name;
                if(p.Members[i]!=name)p.Members[i]=name;
            }
        }
    }
}
}
