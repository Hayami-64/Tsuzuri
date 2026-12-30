using System.IO;
using System.Windows;

namespace LingoLayer.Desktop;

public partial class MainWindow
{
    readonly HashSet<string> streamingIds=[];
    const string QuickKey="quick";
    bool EditingWindows=>EditSubtitles.IsChecked==true;
    string WindowKey(int id)=>(zonePath==null?"desktop":Path.GetFileNameWithoutExtension(zonePath))+":"+id;
    WindowOptions OptionsFor(string key)
    {
        if(settings.Windows.TryGetValue(key,out var saved))return saved;
        // Allow placing the first window before even picking a game or drawing a zone.
        if(key!=QuickKey && (key.EndsWith(":1") || key.EndsWith(":0")))
            return settings.Windows.GetValueOrDefault(WindowKey(0))??settings.Windows.GetValueOrDefault("desktop:0")??new();
        return new();
    }
    PresentationStyle StyleFor(FloatingWindow? window)
    {
        if(window is HistoryWindow)return settings.HistoryStyle;
        if(window is QuickResult or QuickCollectionWindow)return settings.QuickStyle;
        var style=window?.TemporaryStyle??settings.Style;
        return style.PassThrough==OverlayLocked?style:style with {PassThrough=OverlayLocked};
    }
    void AttachWindow(FloatingWindow window,string key)
    {
        ApplyVisibility(window);
        window.SavedBounds=OptionsFor(key).Bounds;
        window.Placed+=bounds=>{
            settings.Windows[key]=new(bounds);
            SaveSettings();
        };
        window.Configure+=()=>{
            EditStyle(window);
            if(window is SubtitleWindow subtitle)subtitle.FinishDismiss();
        };
        window.UseDefault+=()=>ApplyWindowStyle(window,null);
        if(window is QuickResult quick)quick.StyleChanged+=style=>ApplyWindowStyle(quick,style);
    }
    void ApplyWindowStyle(FloatingWindow window,PresentationStyle? style)
    {
        if(window is SubtitleWindow)
        {
            window.TemporaryStyle=style;
            RefreshWindows();
            return;
        }
        if(window is HistoryWindow)
        {
            settings.HistoryStyle=style??PresentationStyle.HistoryDefault;
            RefreshHistoryWindow();
        }
        else
        {
            settings.QuickStyle=style??PresentationStyle.QuickDefault;
            RefreshQuickStyles();
        }
        if(!SaveSettings() && settingsPath!=null)Notify("样式已应用，但未能保存到本机。请检查配置和目录权限。");
    }
    void ToggleWindows()=>EditSubtitles.IsChecked=!EditingWindows;
    // Only the validated live loop can authorize a frame. Style changes and Alt+E
    // must not resurrect lastRows after hiding, changing targets or editing a zone.
    (Target Target,int Version,int Generation)? subtitleFrame;
    bool CanShowSubtitles(Target target)=>!exiting && !selectingScreen && Cover.IsChecked==true &&
        running?.IsCancellationRequested==false && target==keyTarget && target.Active &&
        (!target.IsScreen || (zones.Count!=0 && desktopEditor?.Busy!=true && !IsActive && IsEnabled));
    void RefreshQuickStyles()
    {
        collectionWindow?.Update(collection.Entries,settings.QuickStyle);
        quickResult?.Apply(settings.QuickStyle,EditingWindows);
    }
    void RefreshWindows()
    {
        if(exiting)return;
        RefreshTools();
        RefreshHistoryWindow();
        RefreshQuickStyles();
        quickResult?.SetLeaveClose(quickResult.TemporaryLeaveClose??settings.QuickCloseOnLeave);
        if(CanKeepSubtitleSelection())return;
        if(subtitleFrame is {} frame && frame.Version==zoneVersion && frame.Generation==generation && CanShowSubtitles(frame.Target))
            RenderWindows(true);
        else HideSubtitles();
    }
    bool SubtitleTextFocused=>subtitles.Values.Any(w=>w.IsVisible && w.HasTextFocus);
    bool CanKeepSubtitleSelection()=>SubtitleTextFocused && subtitleFrame is {} frame && frame.Target==keyTarget &&
        frame.Target.Available && frame.Version==zoneVersion && frame.Generation==generation && running?.IsCancellationRequested==false &&
        Cover.IsChecked==true && !exiting && !EditingWindows && !picking && !selectingScreen && desktopEditor?.Busy!=true;
    void HideSubtitles(bool keepFocusedText=false)
    {
        if(!keepFocusedText || !SubtitleTextFocused)subtitleFrame=null;
        if(EditingWindows && !selectingScreen && !exiting){RenderWindows(false);return;}
        foreach(var window in subtitles.Values)if(!keepFocusedText || !window.HasTextFocus)window.Dismiss();
    }
    void CloseSubtitles()
    {
        subtitleFrame=null;
        foreach(var window in subtitles.Values)window.Close();
        subtitles.Clear();
    }
    void ShowSubtitles(Target target)
    {
        if(!CanShowSubtitles(target)){HideSubtitles();return;}
        subtitleFrame=(target,zoneVersion,generation);
        RenderWindows(true);
    }
    void RenderWindows(bool live)
    {
        bool edit=EditingWindows;
        bool split=LayoutChoice.SelectedIndex==1 && zones.Count!=0;
        int[] keys=split?zones.Where(z=>edit || !z.Paused).Select(z=>z.Id).ToArray():[0];
        foreach(int id in subtitles.Keys.Except(keys).ToArray()){subtitles[id].Close();subtitles.Remove(id);}
        for(int i=0;i<keys.Length;i++)
        {
            int id=keys[i];string prefix=id+":";
            string key=WindowKey(id);
            subtitles.TryGetValue(id,out var window);
            var style=StyleFor(window);
            string title=split?$"{zones.First(z=>z.Id==id).ShortLabel} · 译文窗口":"译文窗口";
            var lines=live?lastRows.Select(r=>r.Line).Where(line=>!split || line.Id.StartsWith(prefix,StringComparison.Ordinal)).ToArray():[];
            string text=string.Join("\n",lines.Select(line=>style.Compose(line.Text,lastTranslations.GetValueOrDefault(line.Id)))
                .Where(t=>!string.IsNullOrWhiteSpace(t)));
            if(edit && text.Length==0)text=title+"  ·  Alt + 拖动移动，右键设置";
            if(window==null)
            {
                if(!edit && text.Length==0)continue;
                subtitles[id]=window=new SubtitleWindow(i){Title=title,Report=layout=>log?.Layout(id,layout)};
                // Only attribute a paint when this translation is unambiguously visible.
                window.Painted=()=>{
                    if(liveLatency==null || !window.IsVisible)return;
                    foreach(var row in lastRows)
                        if((id==0 || row.Line.Id.StartsWith(prefix,StringComparison.Ordinal)) && lastTranslations.ContainsKey(row.Line.Id))
                            liveLatency.Painted(row.Line.Id);
                };
                AttachWindow(window,key);
            }
            window.Title=title;
            bool streaming=style.Translation && lines.Any(line=>streamingIds.Contains(line.Id));
            window.UpdateAt(text,style,edit,Environment.TickCount64,streaming,lines.Select(line=>(line.Id,line.Revision)).ToArray());
        }
    }
}
