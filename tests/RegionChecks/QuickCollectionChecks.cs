using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using LingoLayer.Desktop;

static class QuickCollectionChecks
{
    internal static QuickCollectionWindow ShowResult(MainWindow ui)
    {
        const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
        var batch=(QuickCollection)typeof(MainWindow).GetField("collection",flags)!.GetValue(ui)!;
        using var job=new CancellationTokenSource();
        batch.Begin(job);batch.Source(job,"PRIVATE_CROP");batch.Finish(job,"PRIVATE_RESULT",null);
        typeof(MainWindow).GetMethod("RefreshCollection",flags)!.Invoke(ui,null);
        return System.Windows.Application.Current.Windows.OfType<QuickCollectionWindow>().Single(w=>w.IsVisible);
    }

    internal static void Run()
    {
        using var first=new CancellationTokenSource();using var second=new CancellationTokenSource();
        using var third=new CancellationTokenSource();
        var batch=new QuickCollection();
        batch.Begin(first);batch.Begin(second);batch.Begin(third);
        batch.Source(first,"Alpha");batch.Source(second,"Bravo");batch.Source(third,"Charlie");
        batch.Finish(third,"丙",null);batch.Finish(second,null,"失败");
        if(!batch.Busy || batch.Entries[0].Translation!=null || batch.Entries[1].Error!="失败" || batch.Entries[2].Translation!="丙")
            throw new Exception("reversed replies reordered pending rows");
        var style=new PresentationStyle(Original:true,Font:"Arial",Size:24,Ink:"#FFEEDD",Background:"#163248",
            Opacity:65,Alignment:System.Windows.TextAlignment.Right,PassThrough:true);
        var copied=new List<string>();
        var window=new QuickCollectionWindow(copied.Add);
        try
        {
            window.Update(batch.Entries,style);
            var widget=(System.Windows.FrameworkElement)window.Content;
            widget.Measure(new System.Windows.Size(450,340));widget.Arrange(new System.Windows.Rect(0,0,450,340));
            RichTextBox? Find(System.Windows.DependencyObject obj)
            {
                if(obj is RichTextBox found)return found;
                for(int i=0;i<VisualTreeHelper.GetChildrenCount(obj);i++)
                    if(Find(VisualTreeHelper.GetChild(obj,i)) is {} child)return child;
                return null;
            }
            var box=Find(widget)??throw new Exception("missing collection text");
            string Content()=>new TextRange(box.Document.ContentStart,box.Document.ContentEnd).Text;
            if(!HistoryChecks.Controls(widget).OfType<Button>().Select(b=>b.Content).SequenceEqual(new[]{"× 关闭"}))
                throw new Exception("collection caption must only have a close button");
            if(window.ContextMenu==null || box.ContextMenu!=window.ContextMenu)throw new Exception("collection menu missing on text");
            if(!box.ContextMenu.Items.OfType<MenuItem>().Any(m=>Equals(m.Header,"重置位置和大小")))
                throw new Exception("collection reset must remain in the context menu");
            if(!box.Focusable || window.ShowActivated || box.ToolTip is not string hint ||
                !hint.Contains("单击正文") || !hint.Contains("Ctrl+C") || !hint.Contains("右键") || !hint.Contains("全部文字"))
                throw new Exception("collection did not explain how to copy or took focus on show");
            var keyCopy=box.InputBindings.OfType<KeyBinding>().Single(k=>k.Key==Key.C && k.Modifiers==ModifierKeys.Control);
            if(keyCopy.Command is not RoutedCommand copyCommand || copyCommand!=ApplicationCommands.Copy)
                throw new Exception("collection Ctrl+C is not routed to copy");
            var menuCopy=box.ContextMenu.Items.OfType<MenuItem>().Single(m=>m.InputGestureText=="Ctrl+C");
            void CheckCopy(string expected,string label)
            {
                if(!Equals(menuCopy.Header,label) || !copyCommand.CanExecute(null,box))
                    throw new Exception("collection copy not available for the current selection");
                copied.Clear();copyCommand.Execute(null,box);
                menuCopy.RaiseEvent(new System.Windows.RoutedEventArgs(MenuItem.ClickEvent));
                if(!copied.SequenceEqual(new[]{expected,expected}))
                    throw new Exception("collection shortcut and menu copied different or unexpected text");
            }
            CheckCopy(Content(),"复制全部文字");
            bool configured=false,restored=false;
            window.Configure+=()=>configured=true;window.UseDefault+=()=>restored=true;
            foreach(var item in box.ContextMenu.Items.OfType<MenuItem>().Where(m=>m.Header is "样式设置…" or "恢复默认样式"))
                item.RaiseEvent(new System.Windows.RoutedEventArgs(MenuItem.ClickEvent));
            if(!configured || !restored)throw new Exception("collection style actions");
            var body=(Paragraph)((Section)box.Document.Blocks.FirstBlock!).Blocks.LastBlock!;
            var source=(Run)body.Inlines.FirstInline!;
            if(source.FontSize!=style.Size || source.FontFamily.Source!=style.Family.Source ||
                ((SolidColorBrush)source.Foreground).Color!=style.Color || body.TextAlignment!=style.Alignment ||
                box.Background is not SolidColorBrush background || background.Color!=style.Backdrop.Color ||
                background.Opacity!=style.Backdrop.Opacity || box.Parent is not Border{Background:null})
                throw new Exception("collection ignored text style or blocked background opacity");
            foreach(var (opacity,alpha) in new[]{(0,0),(50,128),(100,255)})
            {
                window.Update(batch.Entries,style with{Opacity=opacity});widget.UpdateLayout();
                var rendered=new System.Windows.Media.Imaging.RenderTargetBitmap(450,340,96,96,PixelFormats.Pbgra32);
                rendered.Render(widget);
                var pixel=new byte[4];rendered.CopyPixels(new System.Windows.Int32Rect(18,320,1,1),pixel,4,0);
                if(Math.Abs(pixel[3]-alpha)>1)throw new Exception($"collection opacity {opacity}% rendered as alpha {pixel[3]}");
                HistoryChecks.CheckChrome(rendered,"collection");
            }
            var sourceOnly=style with{Translation=false};
            var translated=style with{Original=false};
            window.Update(batch.Entries,translated);
            if(Content().Contains("Alpha") || Content().Contains("Bravo") || !Content().Contains("翻译中…") ||
                !Content().Contains("失败") || !Content().Contains("丙"))throw new Exception("translation-only collection status");
            window.Update(batch.Entries,sourceOnly);
            if(!Content().Contains("Alpha") || !Content().Contains("翻译中…") || !Content().Contains("失败") || Content().Contains("丙"))
                throw new Exception("source-only collection status");
            box.Selection.Select(source.ContentStart,source.ContentEnd);
            batch.Finish(first,"甲",null);
            if(batch.Busy || batch.Finish(first,"重复",null))throw new Exception("duplicate completion");
            window.Update(batch.Entries,style with{Size=20});
            if(box.Selection.Text!="Alpha" || source.FontSize!=20)throw new Exception("collection lost selection on reply or restyle");
            CheckCopy("Alpha","复制选中文字");
            box.Selection.Select(source.ContentStart,source.ContentStart);
            CheckCopy(Content(),"复制全部文字");
            var content=Content();
            int at=0;
            foreach(var token in new[]{"Alpha","甲","Bravo","失败","Charlie","丙"})
            {
                at=content.IndexOf(token,at,StringComparison.Ordinal);
                if(at<0)throw new Exception("result pair not in selection order");
                at+=token.Length;
            }
            using var missing=new CancellationTokenSource();
            batch.Begin(missing);window.Update(batch.Entries,translated);
            if(!Content().Contains("正在识别…"))throw new Exception("collection OCR status missing");
            batch.Finish(missing,null,"识别失败");
            foreach(var mode in new[]{sourceOnly,translated,style})
            {
                window.Update(batch.Entries,mode);
                if(!Content().Contains("未识别到原文") || !Content().Contains("识别失败"))
                    throw new Exception("collection hid missing source or failure");
            }
            for(int i=5;i<=24;i++)
            {
                using var next=new CancellationTokenSource();
                batch.Begin(next);batch.Source(next,"Source "+i);batch.Finish(next,"译文 "+i,null);
                window.Update(batch.Entries,style);
                if(i==20)
                {
                    var last=(Paragraph)((Section)box.Document.Blocks.LastBlock!).Blocks.LastBlock!;
                    var selected=last.Inlines.FirstInline!;
                    box.Selection.Select(selected.ContentStart,selected.ContentEnd);
                }
            }
            if(box.Selection.Text!="Source 20")throw new Exception("collection lost selection on eviction");
            if(batch.Entries.Count!=20 || batch.Entries[0].Id!=5 || box.Document.Blocks.Count!=20 || !Content().Contains("译文 24"))
                throw new Exception("collection omitted newer shortcut presses");
            if(!box.IsReadOnly || !window.Interactive || !window.Topmost)throw new Exception("collection interaction");
        }
        finally {window.Close();}
        batch.Clear();using var late=new CancellationTokenSource();batch.Begin(late);batch.Clear();
        if(!late.IsCancellationRequested || batch.Finish(late,"过期",null) || batch.Entries.Count!=0)throw new Exception("late result reopened collection");
        RunSettings();
        Console.WriteLine("Ordered bilingual multi-crop results, partial failure and close cancellation PASS");
    }

    internal static void RunSettings()
    {
        Shortcut[] oldDefaults=[new(Key.Q,ModifierKeys.Alt),new(Key.G,ModifierKeys.Alt),new(Key.T,ModifierKeys.Alt),
            new(Key.E,ModifierKeys.Alt),new(Key.H,ModifierKeys.Alt),new(Key.F5,ModifierKeys.Alt),
            new(Key.F6,ModifierKeys.Alt),new(Key.F7,ModifierKeys.Alt)];
        var screenshot=new Shortcut(Key.F8,ModifierKeys.Alt);
        var defaults=Shortcut.Defaults();
        if(!defaults.SequenceEqual(oldDefaults.Append(screenshot)) || !Shortcut.ValidSet(defaults))
            throw new Exception("screenshot should append Alt+F8 without changing existing shortcut defaults");
        var conflicting=defaults.ToArray();conflicting[8]=defaults[0];
        if(Shortcut.ValidSet(conflicting))throw new Exception("screenshot shortcut accepted a duplicate");
        var path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".dat");
        try
        {
            LocalSettings LoadFixture(object fields)
            {
                var data=JsonSerializer.SerializeToUtf8Bytes(fields);
                File.WriteAllBytes(path,ProtectedData.Protect(data,null,DataProtectionScope.CurrentUser));
                return LocalSettings.Load(path);
            }
            void CheckLegacy(Shortcut[] keys,Shortcut[] expected)
            {
                var saved=LoadFixture(new{Keys=keys,CollectQuickResults=false});
                if(!saved.Keys.SequenceEqual(expected) || saved.CollectQuickResults || saved.ScreenshotSeconds!=30)
                    throw new Exception($"legacy {keys.Length}-slot shortcuts or missing screenshot expiry migrated incorrectly");
            }

            var eight=oldDefaults.ToArray();eight[1]=default;eight[7]=default;
            CheckLegacy(eight,[..eight,screenshot]);
            eight[7]=screenshot;
            CheckLegacy(eight,[..eight,default]);

            var seven=oldDefaults[..7];
            CheckLegacy(seven,[..seven,oldDefaults[7],screenshot]);
            seven[0]=oldDefaults[7];seven[1]=screenshot;seven[2]=default;
            CheckLegacy(seven,[..seven,default,default]);

            if(LocalSettings.Load(path+".missing").ScreenshotSeconds!=30)
                throw new Exception("screenshot expiry default should be 30 seconds");
            foreach(var (stored,expected) in new[]{(-5,1),(1,1),(42,42),(300,300),(999,300)})
                if(LoadFixture(new{ScreenshotSeconds=stored}).ScreenshotSeconds!=expected)
                    throw new Exception($"screenshot expiry {stored} should load as {expected}");

            var disabled=defaults.ToArray();disabled[8]=default;
            new LocalSettings{Keys=disabled,ScreenshotSeconds=42}.Save(path);
            var reloaded=LocalSettings.Load(path);
            if(!reloaded.Keys.SequenceEqual(disabled) || reloaded.ScreenshotSeconds!=42)
                throw new Exception("disabled screenshot shortcut or custom expiry did not round-trip");
        }
        finally {File.Delete(path);}
        Console.WriteLine("Legacy shortcuts, disabled screenshot shortcut and screenshot expiry settings PASS");
    }
}
