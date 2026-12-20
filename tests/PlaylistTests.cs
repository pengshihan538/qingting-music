using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace QingTing {
public static class PlaylistTests {
    static void Check(bool ok,string reason){if(!ok)throw new Exception(reason);}
    static void Invalid(Action action){
        try{action();}catch(ArgumentException){return;}
        throw new Exception("Invalid playlist operation was accepted");
    }
    public static void Test(){
        string parent=Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
        string name="QingTing-playlists-"+Guid.NewGuid().ToString("N");
        var temp=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),name));
        try{Run(temp.FullName);}
        finally{
            if(temp.Name==name && temp.Parent.FullName.TrimEnd(Path.DirectorySeparatorChar)==parent)temp.Delete(true);
        }
    }
    static void Run(string root){
        string data=Path.Combine(root,"data"),music=Path.Combine(root,"music");
        string db=Path.Combine(data,"library.json");
        Func<Engine> open=()=>new Engine(data,music,root,"");
        var seed=open();
        string a="Alpha.mp3",b="Beta.mp3",c="音乐.mp3";
        foreach(string name in new[]{a,b,c}){
            string file=Path.Combine(seed.Converted,name);
            File.WriteAllText(file,name);
            seed.Lib.Songs.Add(new Song{Name=name,Output=file,Bytes=new FileInfo(file).Length,OutputHash=Engine.Hash(file)});
        }
        File.WriteAllText(db,Engine.Json().Serialize(new {Songs=seed.Lib.Songs,Gain=18,Rate=192}));
        var e=open();
        e.SyncWarehouse(true);
        var lib=e.Lib;
        var favorites=lib.Playlists.Single();
        Check(lib.Gain==18 && lib.Rate==192 && favorites.Name=="我喜欢的音乐","legacy warehouse");
        var p=lib.CreatePlaylist("  Run  ");
        Check(p.Name=="Run","trim playlist name");
        foreach(string name in new[]{null,"  ","\n","跑\n步",new string('歌',41),"rUN"," 全部音乐","我喜欢的音乐 "})
            Invalid(()=>lib.CreatePlaylist(name));
        Invalid(()=>lib.RenamePlaylist(favorites,"新名称"));
        Invalid(()=>lib.DeletePlaylist(favorites));
        Invalid(()=>lib.RenamePlaylist(p,favorites.Name));
        lib.RenamePlaylist(p,new string('歌',40));
        lib.RenamePlaylist(p,"跑步");
        var q=lib.CreatePlaylist("散步");
        Invalid(()=>lib.RenamePlaylist(q,"跑步"));
        Check(q.Name=="散步","invalid rename changed the list");
        using(File.Open(Path.Combine(e.Converted,a),FileMode.Open,FileAccess.Read,FileShare.None)){
            Check(lib.AddToPlaylist(favorites,new[]{a,c})==2,"add favorites");
            Check(lib.AddToPlaylist(p,new[]{b,a.ToUpperInvariant(),a,null,"Missing.mp3",c})==3,"add unique existing songs");
            Check(lib.AddToPlaylist(q,p.Members)==3 && lib.AddToPlaylist(p,p.Members)==0,"copy and deduplicate");
            Check(!lib.MoveInPlaylist(p,b,-1) && !lib.MoveInPlaylist(p,c,1) && !lib.MoveInPlaylist(p,"missing",1),"move bounds");
            Check(lib.MoveInPlaylist(p,b,1) && lib.MoveInPlaylist(p,c,-1) && p.Members.SequenceEqual(new[]{a,c,b}),"ordered playlist");
            Check(lib.PlaceInPlaylist(p,new[]{b,a},c,false) && p.Members.SequenceEqual(new[]{a,b,c}),"drop above anchor in playlist order");
            Check(lib.PlaceInPlaylist(p,new[]{b},c,true) && p.Members.SequenceEqual(new[]{a,c,b}),"drop below anchor");
            Check(!lib.PlaceInPlaylist(p,new[]{b,a},a,true) && !lib.PlaceInPlaylist(p,new[]{b},"missing",false),"invalid drag");
            Check(lib.RemoveFromPlaylist(p,new[]{c,c})==1 && q.Contains(c) && favorites.Contains(c),"remove affected another list");
            lib.DeletePlaylist(q);
            Invalid(()=>lib.AddToPlaylist(q,new[]{a}));
            e.Save();
            Check(lib.Playlists[1]==p && p.Contains("ALPHA.MP3"),"live list reference");
        }
        Check(Directory.GetFiles(e.Converted).Length==3 && lib.Songs.All(s=>File.ReadAllText(s.Output)==s.Name),"song files changed");
        e=open();
        Check(e.Lib.Playlists.Count==2 && e.Lib.Playlists[1].Members.SequenceEqual(new[]{a,b}),"playlist did not persist");
        Invalid(()=>e.Lib.DeletePlaylist(p));
        File.Delete(db);
        e=open();
        p=e.Lib.Playlists[1];
        Check(p.Name=="跑步" && p.Members.SequenceEqual(new[]{a,b}) && e.Lib.Playlists[0].Contains(c),"mirror recovery");
        File.Delete(Path.Combine(e.Converted,a));
        e.SyncWarehouse(true);
        Check(e.Lib.Playlists[1]==p && p.Members.Single()==b && e.Lib.Playlists[0].Members.Single()==c,"refresh removed song");
        e.Lib.Songs.RemoveAll(s=>s.Name==b);
        e.Save();
        Check(p.Members.Count==0 && open().Lib.Playlists[1].Members.Count==0,"stale song after save");
        var other=new Engine(Path.Combine(root,"other-data"),Path.Combine(root,"other-music"),root,"");
        Check(other.Lib.Playlists.Single().Members.Count==0,"playlists leaked across warehouses");
        var broken=new Library();
        broken.Songs.Add(new Song{Name=c});
        broken.Playlists=new List<Playlist>{null,new Playlist{Name="  "},new Playlist{Name="Mix",Members=null},
            new Playlist{Name="mix",Members=new List<string>{c,null,c,"gone.mp3"}}};
        broken.RestorePlaylists();
        Check(broken.Playlists.Count==2 && broken.Playlists[0].Name=="我喜欢的音乐" && broken.Playlists[1].Members.Single()==c,"repair stale metadata");
        Console.WriteLine("Playlist creation, names, favorites, order, deduplication, persistence, recovery and file preservation OK.");
    }
}
}
