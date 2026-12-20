using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace QingTing {
public partial class AppUI {
    Playlist currentPlaylist;
    Playlist Favorites {get{return eng.Lib.Playlists[0];}}
    // scope is the full, ordered playlist. lv is its current search result.
    List<Track> scope=new List<Track>();
    readonly List<Track> queue=new List<Track>();
    int queueIndex=-1;
    bool paused;
    bool CanImportPlaylist {get{return currentPlaylist!=null && scope.Count>0 && String.IsNullOrWhiteSpace(Box("LocalSearch").Text);}}

    internal List<Song> SongsToSend(bool allowWhole){
        var selected=scope.Where(t=>t.Marked).ToList();
        if(allowWhole && selected.Count==0 && CanImportPlaylist)selected=scope;
        return selected.Select(t=>t.Local).ToList();
    }

    void WirePlaylists(){
        Click("AllSongs",()=>SwitchPlaylist(null));
        Click("Favorites",()=>SwitchPlaylist(Favorites));
        foreach(string button in new[]{"NewPlaylist","NewCompactButton","FirstPlaylist"})
            Click(button,()=>NamePlaylist(null,scope.Where(t=>t.Marked).ToList()));
        Click("PlaylistChooser",ChoosePlaylist);
        Click("PlaylistMore",PlaylistOptions);
        Click("PickSongs",PickSongs);
        Click("EmptyPick",PickSongs);
        Click("AddToPlaylist",delegate{
            var menu=Dropdown("AddToPlaylist");
            FillDestinations(menu,scope.Where(t=>t.Marked).ToList());
            menu.IsOpen=true;
        });
        Click("RemoveFromPlaylist",()=>RemoveTracks(scope.Where(t=>t.Marked).ToList()));
        Click("PlayAll",()=>StartQueue(lv));
        Click("PrevTrack",()=>PlayAt(queueIndex-1));
        Click("NextTrack",()=>PlayAt(queueIndex+1));
        Click("PausePlay",delegate{
            if(playing==null)return;
            paused=!paused;
            if(paused)player.Pause();else player.Play();
            UpdatePlayback();
        });
        var list=C<ListBox>("LocalList");
        list.PreviewMouseMove+=delegate(object sender,MouseEventArgs e){
            if(pressedRow==null)return;
            if(e.LeftButton!=MouseButtonState.Pressed){CancelRowGesture();return;}
            Point pt=e.GetPosition(W);
            if(!dragging && Math.Abs(pt.X-pressedAt.X)<SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(pt.Y-pressedAt.Y)<SystemParameters.MinimumVerticalDragDistance)return;
            dragging=true;
            Show("RowGuide",true);
            RowTarget(pt);
            e.Handled=true;
        };
        list.PreviewMouseLeftButtonUp+=delegate(object sender,MouseButtonEventArgs e){
            if(pressedRow==null)return;
            var row=pressedRow;
            bool click=!dragging;
            var commit=click?null:RowTarget(e.GetPosition(W));
            CancelRowGesture();e.Handled=true;
            if(busy || !scope.Contains(row))return;
            if(click)row.Marked=!row.Marked;
            else if(commit!=null)commit();
        };
        list.LostMouseCapture+=delegate{if(pressedRow!=null)CancelRowGesture();};
        list.PreviewMouseRightButtonUp+=delegate(object sender,MouseButtonEventArgs e){
            var container=ItemsControl.ContainerFromElement(list,e.OriginalSource as DependencyObject) as ListBoxItem;
            if(busy || container==null || !(container.DataContext is Track))return;
            TrackOptions((Track)container.DataContext);e.Handled=true;
        };
    }
    // These gestures stay in the window. No system file drag or MP3 copy is started.
    Track pressedRow;
    List<Track> moving;
    Point pressedAt;
    bool dragging;
    void BeginRowGesture(Track row,MouseButtonEventArgs e){
        if(!C<ListBox>("LocalList").CaptureMouse()){row.Marked=!row.Marked;return;}
        pressedRow=row;pressedAt=e.GetPosition(W);
        moving=row.Marked?scope.Where(t=>t.Marked).ToList():new List<Track>{row};
    }
    void CancelRowGesture(){
        if(pressedRow==null)return;
        pressedRow=null;moving=null;dragging=false;
        Show("RowGuide",false);
        C<ListBox>("LocalList").ReleaseMouseCapture();
    }
    void Guide(FrameworkElement element,double offset,double height){
        var guide=C<Border>("DropLine");
        var point=element.TranslatePoint(new Point(0,offset),C<Canvas>("RowGuide"));
        guide.Width=element.ActualWidth;guide.Height=height;
        Canvas.SetLeft(guide,point.X);Canvas.SetTop(guide,point.Y);
        Show("DropLine",true);
    }
    Action RowTarget(Point pt){
        var source=W.InputHitTest(pt) as DependencyObject;
        var rows=moving;
        var label=C<Border>("MovingBadge");
        var pos=W.TranslatePoint(pt,C<Canvas>("RowGuide"));
        Canvas.SetLeft(label,Math.Max(0,Math.Min(pos.X+12,W.ActualWidth-310)));
        Canvas.SetTop(label,Math.Max(0,pos.Y-42));
        var hint=T("MovingText");
        hint.Text="拖到歌单即可添加"+(currentPlaylist==null?"":"，拖到歌曲之间可排序");
        Show("DropLine",false);
        while(source!=null && source!=W){
            var button=source as Button;
            var item=source as ListBoxItem;
            if(button!=null){
                var p=button==B("Favorites")?Favorites:button.Tag as Playlist;
                if(p!=null && p!=currentPlaylist && eng.Lib.Playlists.Contains(p)){
                    Guide(button,0,button.ActualHeight);
                    hint.Text="加入「"+p.Name+"」 · "+rows.Count+" 首";
                    return ()=>AddTracks(p,rows);
                }
            }
            if(item!=null && currentPlaylist!=null && item.DataContext is Track){
                var target=(Track)item.DataContext;
                if(!scope.Contains(target) || rows.Contains(target))return null;
                if(!String.IsNullOrWhiteSpace(Box("LocalSearch").Text)){hint.Text="请先清空搜索再排序";return null;}
                bool below=W.TranslatePoint(pt,item).Y>=item.ActualHeight/2;
                Guide(item,below?item.ActualHeight-2:0,2);
                hint.Text="移动 "+rows.Count+" 首到这里";
                return delegate{
                    if(eng.Lib.PlaceInPlaylist(currentPlaylist,rows.Select(t=>t.Name),target.Name,below)){
                        SavePlaylist("已调整歌单顺序");
                        C<ListBox>("LocalList").ScrollIntoView(rows[0]);
                    }
                };
            }
            source=source is Visual?VisualTreeHelper.GetParent(source):LogicalTreeHelper.GetParent(source);
        }
        return null;
    }
    void StartQueue(IEnumerable<Track> tracks){
        Stop();
        queue.AddRange(tracks);
        PlayAt(0);
    }
    void PlayAt(int index){
        if(index<0 || index>=queue.Count){Stop();return;}
        var item=queue[index];
        if(!File.Exists(item.Path)){Stop();SetStatus("文件不可用，请刷新列表。");return;}
        if(playing!=null)playing.Playing=false;
        queueIndex=index;playing=item;playing.Playing=true;paused=false;
        Show("Transport",true);
        UpdatePlayback();
        player.Open(new Uri(item.Path));player.Play();
    }
    void UpdatePlayback(){
        B("PausePlay").Content=paused?"\uE768":"\uE769";
        Show("PrevTrack",queue.Count>1);Show("NextTrack",queue.Count>1);
        B("PrevTrack").IsEnabled=queueIndex>0;B("NextTrack").IsEnabled=queueIndex<queue.Count-1;
        T("Status").Text=(paused?"已暂停":"正在播放")+(queue.Count>1?"   "+(queueIndex+1)+" / "+queue.Count:"")+"   ·   "+playing.Title;
    }

    void ArrangePlaylists(){
        bool compact=W.ActualWidth<1050;
        Show("PlaylistRail",!compact);Show("PlaylistChooser",compact);
        Show("NewCompact",compact && currentPlaylist==null);
        C<Border>("LocalSearchBar").Width=compact?128:150;
        B("PickSongs").Content=compact?"＋ 添加":"＋ 添加歌曲";
    }
    void Highlight(Button b,bool selected){
        b.Background=selected?BrushOf("#DDF3EA"):Brushes.Transparent;
        b.Foreground=BrushOf(selected?"#006650":"#365653");
        b.FontWeight=selected?FontWeights.DemiBold:FontWeights.Normal;
    }
    void RefreshPlaylists(){
        var byName=local.ToDictionary(t=>t.Name,StringComparer.OrdinalIgnoreCase);
        var liked=new HashSet<string>(Favorites.Members,StringComparer.OrdinalIgnoreCase);
        foreach(var t in local)t.Liked=liked.Contains(t.Name);
        scope=currentPlaylist==null?local:currentPlaylist.Members.Where(byName.ContainsKey).Select(name=>byName[name]).ToList();
        bool all=currentPlaylist==null;
        Highlight(B("AllSongs"),all);Highlight(B("Favorites"),currentPlaylist==Favorites);
        T("PlaylistTitle").Text=all?"全部音乐":currentPlaylist.Name;
        T("PlaylistTitle").ToolTip=T("PlaylistTitle").Text;
        T("PlaylistCount").Text="我的歌单   "+(eng.Lib.Playlists.Count-1);
        Show("FirstPlaylist",eng.Lib.Playlists.Count==1);
        Show("PickSongs",!all);Show("PlaylistMore",!all);
        Show("LocalDelete",all);Show("RemoveFromPlaylist",!all);
        ArrangePlaylists();
        var items=C<StackPanel>("PlaylistItems");
        items.Children.Clear();
        foreach(var playlist in eng.Lib.Playlists.Skip(1)){
            var p=playlist;
            var b=new Button{Tag=p,Style=(Style)W.FindResource("Nav"),Height=50,ToolTip=p.Name+"  ·  "+p.Members.Count+" 首"};
            Highlight(b,p==currentPlaylist);
            var row=new DockPanel();
            var tile=new Border{Width=32,Height=32,CornerRadius=new CornerRadius(6),Background=BrushOf("#D8EAE6"),Margin=new Thickness(0,0,9,0)};
            tile.Child=new TextBlock{Text="\uE8D6",FontFamily=new FontFamily("Segoe MDL2 Assets"),Foreground=BrushOf("#267C6D"),FontSize=16,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
            Track first;
            if(p.Members.Count>0 && byName.TryGetValue(p.Members[0],out first)){
                var brush=new ImageBrush{Stretch=Stretch.UniformToFill};
                BindingOperations.SetBinding(brush,ImageBrush.ImageSourceProperty,new Binding("Cover"){Source=first});
                var symbol=tile.Child;
                tile.Child=null;
                tile.Child=new Grid{Children={symbol,new Border{Background=brush,CornerRadius=new CornerRadius(6)}}};
            }
            row.Children.Add(tile);
            var info=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
            info.Children.Add(new TextBlock{Text=p.Name,TextTrimming=TextTrimming.CharacterEllipsis});
            info.Children.Add(new TextBlock{Text=p.Members.Count+" 首",FontWeight=FontWeights.Normal,FontSize=11,Foreground=BrushOf("#678880"),Margin=new Thickness(0,2,0,0)});
            row.Children.Add(info);
            b.Content=row;
            b.Click+=delegate{if(!busy)SwitchPlaylist(p);};
            b.MouseRightButtonUp+=delegate(object sender,MouseButtonEventArgs e){
                if(busy)return;
                var menu=new ContextMenu();AddManagement(menu,p);menu.IsOpen=true;e.Handled=true;
            };
            items.Children.Add(b);
        }
    }
    internal void SwitchPlaylist(Playlist p){
        if(busy || (p!=null && !eng.Lib.Playlists.Contains(p)))return;
        group=true;foreach(var t in local)t.Marked=false;group=false;
        currentPlaylist=p;
        RefreshPlaylists();
        if(Box("LocalSearch").Text=="")Filter(true);else Box("LocalSearch").Clear();
        if(lv.Count>0)C<ListBox>("LocalList").ScrollIntoView(lv[0]);
        if(p!=null && p!=Favorites){
            int index=eng.Lib.Playlists.IndexOf(p)-1;
            ((Button)C<StackPanel>("PlaylistItems").Children[index]).BringIntoView();
        }
    }
    void SavePlaylist(string message,bool refreshRows=true){
        try{eng.Save();SetStatus(message);}
        catch(Exception ex){Prompt("歌单未能完整保存","请检查仓库是否可写，然后重试。\n\n"+ex.Message,"知道了",false,false);}
        RefreshPlaylists();
        if(refreshRows)Filter(true);
        else Update();
    }
    void ToggleFavorite(Track t){
        if(t.Liked){
            eng.Lib.RemoveFromPlaylist(Favorites,new[]{t.Name});
            if(currentPlaylist==Favorites)t.Marked=false;
            SavePlaylist("已取消喜欢 · "+t.Title,currentPlaylist==Favorites);
        }else{
            eng.Lib.AddToPlaylist(Favorites,new[]{t.Name});
            SavePlaylist("已加入「我喜欢的音乐」 · "+t.Title,false);
        }
    }
    void RemoveTracks(List<Track> tracks){
        if(currentPlaylist==null || tracks.Count==0)return;
        int count=eng.Lib.RemoveFromPlaylist(currentPlaylist,tracks.Select(t=>t.Name));
        group=true;foreach(var t in tracks)t.Marked=false;group=false;
        SavePlaylist("已从「"+currentPlaylist.Name+"」移出 "+count+" 首，仓库文件已保留");
    }
    void AddTracks(Playlist p,List<Track> tracks){
        int count=eng.Lib.AddToPlaylist(p,tracks.Select(t=>t.Name));
        string message=count==0?"所选歌曲已在「"+p.Name+"」中":
            "已将 "+count+" 首加入「"+p.Name+"」"+(count<tracks.Count?"，跳过 "+(tracks.Count-count)+" 首重复歌曲":"");
        SavePlaylist(message,p==currentPlaylist);
    }
    void MoveTrack(Track t,int delta){
        if(!eng.Lib.MoveInPlaylist(currentPlaylist,t.Name,delta))return;
        SavePlaylist("已调整歌单顺序");
        C<ListBox>("LocalList").ScrollIntoView(t);
    }

    ContextMenu Dropdown(string button){
        return new ContextMenu{Placement=PlacementMode.Bottom,PlacementTarget=B(button),FontFamily=W.FontFamily,MinWidth=165};
    }
    MenuItem Option(ItemsControl menu,string text,Action action,bool enabled=true){
        var item=new MenuItem{Header=new TextBlock{Text=text,MaxWidth=300,TextTrimming=TextTrimming.CharacterEllipsis},IsEnabled=enabled,Padding=new Thickness(7,6,13,6)};
        if(action!=null)item.Click+=delegate{if(!busy)action();};
        menu.Items.Add(item);
        return item;
    }
    void ChoosePlaylist(){
        var menu=Dropdown("PlaylistChooser");
        Option(menu,"全部音乐",()=>SwitchPlaylist(null)).IsChecked=currentPlaylist==null;
        foreach(var p in eng.Lib.Playlists){
            Option(menu,p.Name+"   ·   "+p.Members.Count,()=>SwitchPlaylist(p)).IsChecked=currentPlaylist==p;
        }
        menu.Items.Add(new Separator());
        Option(menu,"＋ 新建歌单",()=>NamePlaylist(null,scope.Where(t=>t.Marked).ToList()));
        menu.IsOpen=true;
    }
    void FillDestinations(ItemsControl menu,List<Track> tracks){
        Option(menu,"＋ 新建歌单",()=>NamePlaylist(null,tracks));
        menu.Items.Add(new Separator());
        foreach(var p in eng.Lib.Playlists){
            var members=new HashSet<string>(p.Members,StringComparer.OrdinalIgnoreCase);
            bool added=tracks.All(t=>members.Contains(t.Name));
            Option(menu,p.Name+"    "+members.Count,()=>AddTracks(p,tracks),!added).IsChecked=added;
        }
    }
    void AddManagement(ContextMenu menu,Playlist p){
        Option(menu,"重命名歌单",()=>NamePlaylist(p,null));
        Option(menu,"删除歌单",delegate{
            if(!Prompt("删除歌单","确定删除「"+p.Name+"」吗？\n\n仓库、其他歌单和设备中的歌曲都会保留。","删除歌单",true,true))return;
            eng.Lib.DeletePlaylist(p);
            if(p==currentPlaylist)SwitchPlaylist(null);
            SavePlaylist("已删除歌单「"+p.Name+"」",false);
        }).Foreground=BrushOf("#B54440");
    }
    void OrderOptions(ContextMenu menu,Track row){
        bool available=row!=null && String.IsNullOrWhiteSpace(Box("LocalSearch").Text);
        int i=available?scope.IndexOf(row):-1;
        Option(menu,"上移一位",()=>MoveTrack(row,-1),i>0);
        Option(menu,"下移一位",()=>MoveTrack(row,1),i>=0 && i<scope.Count-1);
    }
    void PlaylistOptions(){
        var menu=Dropdown("PlaylistMore");
        var selected=scope.Where(t=>t.Marked).ToList();
        if(selected.Count!=1 || !String.IsNullOrWhiteSpace(Box("LocalSearch").Text))
            Option(menu,"清空搜索并勾选一首歌可调整顺序",null,false);
        OrderOptions(menu,selected.Count==1?selected[0]:null);
        if(currentPlaylist!=Favorites){
            menu.Items.Add(new Separator());
            AddManagement(menu,currentPlaylist);
        }
        menu.IsOpen=true;
    }
    void TrackOptions(Track t){
        var menu=new ContextMenu{FontFamily=W.FontFamily};
        var tracks=t.Marked?scope.Where(x=>x.Marked).ToList():new List<Track>{t};
        Option(menu,"从这里播放",()=>StartQueue(lv.SkipWhile(row=>row!=t)));
        Option(menu,t.Liked?"取消喜欢":"我喜欢的音乐",()=>ToggleFavorite(t));
        Option(menu,"调整降幅…"+(tracks.Count>1?" ("+tracks.Count+")":""),()=>AdjustSelected(tracks.Select(x=>x.Local).ToList()));
        FillDestinations(Option(menu,"加入歌单"+(tracks.Count>1?" ("+tracks.Count+")":""),null),tracks);
        if(currentPlaylist!=null){
            menu.Items.Add(new Separator());
            OrderOptions(menu,t);
            Option(menu,"移出歌单"+(tracks.Count>1?" ("+tracks.Count+")":""),()=>RemoveTracks(tracks));
        }
        menu.IsOpen=true;
    }
    void NamePlaylist(Playlist editing,List<Track> tracks){
        bool create=editing==null;
        Grid grid;var w=Dialog(create?"新建歌单":"重命名歌单",428,263,out grid);
        var body=new StackPanel();Grid.SetRow(body,1);grid.Children.Add(body);
        var box=new TextBox{Text=create?"":editing.Name,Height=38,Padding=new Thickness(10,0,10,0),VerticalContentAlignment=VerticalAlignment.Center,
            FontSize=14,BorderBrush=BrushOf("#92C5B9"),MaxLength=40};
        body.Children.Add(box);
        var include=new CheckBox{IsChecked=true,Margin=new Thickness(0,12,0,0)};
        if(create && tracks.Count>0){
            include.Content="加入已选的 "+tracks.Count+" 首歌";body.Children.Add(include);
        }
        var hint=Line(create && tracks.Count!=0?"":"最多 40 个字符，例如「夜跑」或「上班路上」。",false);
        body.Children.Add(hint);
        var footer=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
        Grid.SetRow(footer,2);grid.Children.Add(footer);
        var cancel=DialogButton("取消",()=>w.DialogResult=false,false,false);cancel.IsCancel=true;footer.Children.Add(cancel);
        Playlist target=editing;
        var save=DialogButton(create?"创建":"保存",delegate{
            try{
                if(create){
                    target=eng.Lib.CreatePlaylist(box.Text);
                    if(include.IsChecked==true)eng.Lib.AddToPlaylist(target,tracks.Select(t=>t.Name));
                }else eng.Lib.RenamePlaylist(editing,box.Text);
                w.DialogResult=true;
            }catch(ArgumentException ex){
                hint.Foreground=BrushOf("#AC3935");hint.Text=ex.Message;box.Focus();box.SelectAll();
            }
        },true,false);
        save.IsDefault=true;footer.Children.Add(save);
        w.Loaded+=delegate{box.Focus();box.SelectAll();};
        modal=true;
        try{if(w.ShowDialog()!=true)return;}finally{modal=false;}
        if(create)SwitchPlaylist(target);
        SavePlaylist((create?"已创建歌单":"已重命名为")+"「"+target.Name+"」",false);
        if(create && target.Members.Count==0 && local.Count>0)PickSongs();
    }

    void PickSongs(){
        var target=currentPlaylist;
        if(target==null)return;
        var members=new HashSet<string>(target.Members,StringComparer.OrdinalIgnoreCase);
        var choices=local.Where(t=>!members.Contains(t.Name)).Select((t,i)=>new Track(t.Local,null,i){Cover=t.Cover,PickerRow=true}).ToList();
        if(choices.Count==0){
            SetStatus(local.Count==0?"先将歌曲拖入轻听，转换后就能加入歌单。":"仓库里的歌曲都在这个歌单里了。");
            return;
        }
        Grid grid;var w=Dialog("从仓库添加",552,593,out grid);
        var pane=new DockPanel();Grid.SetRow(pane,1);grid.Children.Add(pane);
        var heading=new TextBlock{Text="加入「"+target.Name+"」",TextTrimming=TextTrimming.CharacterEllipsis,Foreground=BrushOf("#007F69"),Margin=new Thickness(0,0,0,10)};
        DockPanel.SetDock(heading,Dock.Top);pane.Children.Add(heading);
        var input=new TextBox{Height=36,Padding=new Thickness(10,0,10,0),VerticalContentAlignment=VerticalAlignment.Center,BorderBrush=BrushOf("#BFDBD4"),ToolTip="搜索歌名或歌手"};
        var search=new DockPanel();DockPanel.SetDock(search,Dock.Top);pane.Children.Add(search);
        search.Children.Add(new TextBlock{Text="搜索",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,10,0)});
        search.Children.Add(input);
        var all=new CheckBox{Content="全选当前结果",Margin=new Thickness(0,12,0,12),HorizontalAlignment=HorizontalAlignment.Left};
        DockPanel.SetDock(all,Dock.Top);pane.Children.Add(all);
        var list=new ListBox{ItemTemplate=(DataTemplate)W.FindResource("Track"),BorderBrush=BrushOf("#E0E9E8"),BorderThickness=new Thickness(1)};
        var empty=new TextBlock{Text="没有匹配的歌曲",HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,Foreground=BrushOf("#61817A")};
        pane.Children.Add(new Grid{Children={list,empty}});
        var footer=new DockPanel{Margin=new Thickness(0,14,0,0)};Grid.SetRow(footer,2);grid.Children.Add(footer);
        var go=DialogButton("加入歌单",()=>w.DialogResult=true,true,false);go.IsDefault=true;
        var cancel=DialogButton("取消",()=>w.DialogResult=false,false,false);cancel.IsCancel=true;
        DockPanel.SetDock(go,Dock.Right);DockPanel.SetDock(cancel,Dock.Right);
        footer.Children.Add(go);footer.Children.Add(cancel);
        var count=new TextBlock{Foreground=BrushOf("#52736A"),VerticalAlignment=VerticalAlignment.Center};
        footer.Children.Add(count);
        List<Track> display=choices;
        bool batch=false;
        Action update=delegate{
            if(batch)return;
            int n=choices.Count(t=>t.Marked),selected=display.Count(t=>t.Marked);
            count.Text="已选 "+n+" 首   ·   可添加 "+choices.Count+" 首";
            go.IsEnabled=n!=0;all.IsEnabled=display.Count!=0;
            all.IsChecked=selected==0?(bool?)false:selected==display.Count?(bool?)true:null;
            empty.Visibility=display.Count==0?Visibility.Visible:Visibility.Collapsed;
        };
        foreach(var row in choices)row.Changed=update;
        list.ItemsSource=choices;
        input.TextChanged+=delegate{
            display=choices.Where(t=>t.Name.IndexOf(input.Text.Trim(),StringComparison.OrdinalIgnoreCase)>=0).ToList();
            list.ItemsSource=display;update();
        };
        all.Click+=delegate{batch=true;foreach(var row in display)row.Marked=all.IsChecked==true;batch=false;update();};
        list.PreviewMouseLeftButtonDown+=delegate(object sender,MouseButtonEventArgs e){
            var source=e.OriginalSource as DependencyObject;
            while(source!=null && source!=list){
                if(source is ButtonBase)return;
                if(source is ListBoxItem){
                    var t=(Track)((ListBoxItem)source).DataContext;
                    t.Marked=!t.Marked;e.Handled=true;return;
                }
                source=VisualTreeHelper.GetParent(source);
            }
        };
        list.AddHandler(ButtonBase.ClickEvent,new RoutedEventHandler(delegate(object sender,RoutedEventArgs e){
            var b=e.OriginalSource as Button;
            if(b!=null && (string)b.Tag=="Play")Play((Track)b.DataContext);
        }));
        update();w.Loaded+=delegate{input.Focus();};modal=true;
        try{if(w.ShowDialog()!=true)return;}
        finally{modal=false;if(playing!=null && playing.PickerRow)Stop();}
        Box("LocalSearch").Clear();
        AddTracks(target,choices.Where(t=>t.Marked).ToList());
    }
}
}
