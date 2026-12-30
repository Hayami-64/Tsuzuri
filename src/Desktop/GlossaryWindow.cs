using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;

namespace LingoLayer.Desktop;

public partial class MainWindow
{
    void EditGlossary() => new GlossaryWindow(this,GlossaryScope).ShowDialog();
}

sealed class GlossaryWindow : Window
{
    const string DesktopScope = "desktop-screen";
    const string Formats = "CSV 表格 (*.csv)|*.csv|JSON 数组 (*.json)|*.json";
    readonly ComboBox scope = new();
    readonly TextBox query = new() { ToolTip="按原文、译文或说话人查找" };
    readonly DataGrid table = new()
    {
        AutoGenerateColumns=false, IsReadOnly=true, CanUserAddRows=false, CanUserDeleteRows=false,
        CanUserReorderColumns=false, SelectionMode=DataGridSelectionMode.Single,
        HeadersVisibility=DataGridHeadersVisibility.Column, Background=Brushes.White,
        GridLinesVisibility=DataGridGridLinesVisibility.Vertical, VerticalGridLinesBrush=Brushes.Silver,
        BorderBrush=Brushes.Gray, BorderThickness=new Thickness(2,2,1,1), RowHeight=25, ColumnHeaderHeight=27,
        ClipboardCopyMode=DataGridClipboardCopyMode.None
    };
    readonly TextBlock status = new() { VerticalAlignment=VerticalAlignment.Center };
    readonly Button add,edit,delete,import,export;
    readonly List<string> keys = [];
    GlossaryEntry[] rows = [];
    long version;
    string Scope => keys[scope.SelectedIndex];
    string ScopeName => (string)scope.SelectedItem;
    GlossaryEntry? Selected => table.SelectedItem as GlossaryEntry;
    TermStore Open() => new(((MainWindow)Owner).ZoneRoot,Scope);

    internal GlossaryWindow(MainWindow owner,string game)
    {
        var panel = QualityDialog.Frame(this,owner,"术语库  -  简体中文",800);
        Height=Math.Min(534,MaxHeight); MinWidth=Math.Min(520,Width); MinHeight=Math.Min(354,Height);
        var filters = new DockPanel { Margin=new Thickness(0,0,0,8) };
        var range = new DockPanel();
        void ArrangeFilters(double width)
        {
            bool narrow=width<600;
            DockPanel.SetDock(range,narrow?Dock.Top:Dock.Left);
            range.Width=narrow?double.NaN:244;
            range.Margin=narrow?new Thickness(0,0,0,6):new Thickness(0,0,14,0);
        }
        ArrangeFilters(Width-27);
        filters.SizeChanged+=(_,e)=>ArrangeFilters(e.NewSize.Width);
        void Option(string key,string title) { keys.Add(key); scope.Items.Add(title); }
        if (!string.IsNullOrWhiteSpace(game) && game != DesktopScope && game != TermStore.GlobalScope)
            Option(game,"游戏："+game);
        Option(DesktopScope,"桌面");
        Option(TermStore.GlobalScope,"全局后备");
        scope.SelectedIndex=0;
        range.Children.Add(LabelFor("范围",scope));
        range.Children.Add(scope);
        filters.Children.Add(range);
        filters.Children.Add(LabelFor("查找",query));
        Place(filters,MakeButton("清空",query.Clear),Dock.Right);
        Place(filters,MakeButton("刷新",()=>Reload()),Dock.Right);
        filters.Children.Add(query);

        Place(panel,new Border { Style=(Style)FindResource("statusCell"), Child=status, MinHeight=26, Margin=new Thickness(0) },Dock.Bottom);
        status.TextWrapping=TextWrapping.Wrap;
        var tools = new DockPanel { Margin=new Thickness(0,6,0,8) };
        Place(panel,tools,Dock.Bottom);
        var close=MakeButton("关闭",Close); close.IsCancel=true; close.VerticalAlignment=VerticalAlignment.Bottom;
        Place(tools,close,Dock.Right);
        add=MakeButton("新增…",()=>Change(null));
        edit=MakeButton("编辑…",EditSelected);
        delete=MakeButton("删除",DeleteSelected);
        import=MakeButton("导入…",Import);
        export=MakeButton("导出…",Export);
        import.ToolTip="UTF-8 CSV：source,target,speaker 或同名字段的 JSON 数组。说话人可省略。";
        export.ToolTip="只导出当前列表中的术语，不含其他范围。";
        var buttons = new WrapPanel();
        foreach (var b in new[]{add,edit,delete,import,export})
        {
            b.Margin=new Thickness(0,4,6,0);
            buttons.Children.Add(b);
        }
        tools.Children.Add(buttons);
        var body=new DockPanel();
        if (MaxHeight<354)
        {
            // Keep the grid bounded even when the filter and list share a scroll area.
            table.Height=132;
            panel.Children.Add(new ScrollViewer { Content=body, VerticalScrollBarVisibility=ScrollBarVisibility.Auto });
        }
        else panel.Children.Add(body);
        Place(body,filters,Dock.Top);
        Place(body,new TextBlock { Text="当前范围优先于全局；同一范围内，指定说话人优先。联网翻译会发送命中的术语。",
            Margin=new Thickness(0,7,0,0), TextWrapping=TextWrapping.Wrap, Foreground=(Brush)FindResource("Soft"), FontSize=13 },Dock.Bottom);

        table.Resources[SystemColors.HighlightBrushKey]=Brushes.Navy;
        table.Resources[SystemColors.InactiveSelectionHighlightBrushKey]=Brushes.Navy;
        table.Resources[SystemColors.InactiveSelectionHighlightTextBrushKey]=Brushes.White;
        table.ColumnHeaderStyle=new Style(typeof(DataGridColumnHeader)) { Setters={
            new Setter(BackgroundProperty,Brushes.Silver), new Setter(BorderBrushProperty,Brushes.Gray),
            new Setter(BorderThicknessProperty,new Thickness(0,0,1,1)), new Setter(PaddingProperty,new Thickness(6,0,0,0)) } };
        void Column(string title,string field,double width) => table.Columns.Add(new DataGridTextColumn {
            Header=title, Binding=new Binding(field), Width=new DataGridLength(width,DataGridLengthUnitType.Star),
            ElementStyle=new Style(typeof(TextBlock)) { Setters={
                new Setter(MarginProperty,new Thickness(5,2,4,0)), new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis) } }
        });
        Column("原文",nameof(GlossaryEntry.Source),3);
        Column("简中译文",nameof(GlossaryEntry.Target),3);
        Column("说话人（空白通用）",nameof(GlossaryEntry.Speaker),2);
        table.Columns[2].MinWidth=152;
        body.Children.Add(table);
        table.SelectionChanged+=(_,_)=>edit.IsEnabled=delete.IsEnabled=Selected!=null;
        table.MouseDoubleClick+=(_,e)=> { if (e.OriginalSource is DependencyObject item && ItemsControl.ContainerFromElement(table,item) is DataGridRow) EditSelected(); };
        table.PreviewKeyDown+=(_,e)=>
        {
            if (e.Key==Key.Enter) { e.Handled=true; EditSelected(); }
            if (e.Key==Key.Delete) { e.Handled=true; Run(this,DeleteSelected); }
        };
        query.TextChanged+=(_,_)=>Filter();
        scope.SelectionChanged+=(_,_)=> { query.Clear(); Reload(); };
        Loaded+=(_,_)=> { Reload(); query.Focus(); };
    }

    void Reload(GlossaryEntry? select=null)
    {
        rows=[];
        add.IsEnabled=import.IsEnabled=false;
        Run(this,()=>
        {
            using var db=Open();
            version=db.Version;
            rows=db.ListTerms();
            add.IsEnabled=import.IsEnabled=true;
        });
        if (select!=null) query.Clear();
        Filter();
        if (select!=null && rows.Contains(select)) { table.SelectedItem=select; table.ScrollIntoView(select); }
    }

    void Filter()
    {
        string key=query.Text.Trim();
        bool Has(string text)=>text.Contains(key,StringComparison.OrdinalIgnoreCase);
        var shown=key.Length==0 ? rows : rows.Where(r=>Has(r.Source)||Has(r.Target)||Has(r.Speaker)).ToArray();
        table.ItemsSource=shown;
        edit.IsEnabled=delete.IsEnabled=Selected!=null;
        export.IsEnabled=shown.Length>0;
        status.Text=!add.IsEnabled ? "读取失败，请刷新。" : rows.Length==0 ? "尚无术语。选择“新增”或从文件导入。" :
            $"显示 {shown.Length} / {rows.Length} 条　　双击编辑，或选中后按 Delete 删除。";
    }

    void EditSelected() { if (Selected is { } row) Change(row); }

    void Change(GlossaryEntry? old)
    {
        var dialog=new Window { SizeToContent=SizeToContent.Height, ResizeMode=ResizeMode.NoResize };
        var panel=QualityDialog.Frame(dialog,this,(old==null?"新增":"编辑")+"术语  -  "+ScopeName,476);
        var actions=new StackPanel { Orientation=Orientation.Horizontal, HorizontalAlignment=HorizontalAlignment.Right, Margin=new Thickness(0,10,0,0) };
        Place(panel,actions,Dock.Bottom);
        var fields=new StackPanel();
        panel.Children.Add(new ScrollViewer { Content=fields, VerticalScrollBarVisibility=ScrollBarVisibility.Auto });
        TextBox Field(string title,string? initial)
        {
            var box=new TextBox { Text=initial??"", Margin=new Thickness(0,0,0,9) };
            fields.Children.Add(LabelFor(title,box));
            fields.Children.Add(box);
            return box;
        }
        var source=Field("原文",old?.Source);
        var target=Field("简中译文",old?.Target);
        var speaker=Field("说话人（留空表示通用）",old?.Speaker);
        var keep=new CheckBox { Content="保留原文（译文与原文相同）", IsChecked=old!=null && old.Source==old.Target };
        fields.Children.Add(keep);
        void Sync()
        {
            target.IsEnabled=keep.IsChecked!=true;
            if (!target.IsEnabled) target.Text=source.Text;
        }
        keep.Click+=(_,_)=>Sync(); source.TextChanged+=(_,_)=>Sync(); Sync();
        GlossaryEntry? saved=null;
        var save=MakeButton("保存",()=>
        {
            var row=new GlossaryEntry(source.Text.Trim(),target.Text.Trim(),speaker.Text.Trim());
            if (rows.Any(x=>x!=old && x.Source==row.Source && x.Speaker==row.Speaker))
                throw new InvalidDataException("已有相同原文和说话人，请编辑已有条目。");
            using var db=Open();
            if (old==null) db.Merge([row],version); else db.Edit(old,row,version);
            saved=row;
            dialog.DialogResult=true;
        },dialog);
        save.IsDefault=true;
        var cancel=MakeButton("取消",dialog.Close,dialog); cancel.IsCancel=true;
        actions.Children.Add(save); actions.Children.Add(cancel);
        dialog.Loaded+=(_,_)=>source.Focus();
        if (dialog.ShowDialog()==true) Reload(saved);
    }

    void DeleteSelected()
    {
        if (Selected is not { } row || !Confirm($"从“{ScopeName}”删除“{row.Source}”？\n说话人：{(row.Speaker==""?"通用":row.Speaker)}")) return;
        using (var db=Open()) db.Edit(row,null,version);
        Reload();
    }

    void Import()
    {
        var file=new OpenFileDialog { Title="导入术语（UTF-8）", Filter=Formats, AddToRecent=false };
        if (file.ShowDialog(this)!=true) return;
        var incoming=GlossaryFile.Read(file.FileName);
        var index=rows.ToDictionary(r=>(r.Source,r.Speaker));
        int added=0,updated=0;
        foreach (var row in incoming)
            if (!index.TryGetValue((row.Source,row.Speaker),out var current)) added++;
            else if (current!=row) updated++;
        if (!Confirm($"将 {incoming.Length} 条术语合并到“{ScopeName}”？\n新增 {added} 条，覆盖 {updated} 条，不变 {incoming.Length-added-updated} 条。\n\n按原文和说话人匹配，不删除其他条目。\n联网翻译会发送命中的术语，请只导入可信文件。")) return;
        using (var db=Open()) db.Merge(incoming,version);
        query.Clear(); Reload();
        status.Text=$"已导入：新增 {added} 条，覆盖 {updated} 条。";
    }

    void Export()
    {
        var shown=(GlossaryEntry[])table.ItemsSource;
        var file=new SaveFileDialog { Title="导出列表中的术语", Filter=Formats, AddToRecent=false, OverwritePrompt=true, FileName="glossary" };
        if (file.ShowDialog(this)!=true || !Confirm($"将“{ScopeName}”列表中的 {shown.Length} 条术语导出到所选文件？\n文件包含原文、译文和说话人，未加密。")) return;
        GlossaryFile.Write(file.FileName,shown);
        status.Text=$"已导出 {shown.Length} 条术语。";
    }

    bool Confirm(string text)=>MessageBox.Show(this,text,"术语库",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;

    static void Run(Window owner,Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or SqliteException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            string message=ex switch
            {
                InvalidDataException => ex.Message, InvalidOperationException => ex.Message,
                SqliteException => "无法访问术语库。请检查数据目录权限或稍后刷新。",
                _ => "无法读写文件，请检查路径、权限和文件占用情况。"
            };
            MessageBox.Show(owner,message,"术语库",MessageBoxButton.OK,MessageBoxImage.Warning);
        }
    }

    Button MakeButton(string title,Action action,Window? owner=null)
    {
        var button=new Button { Content=title, Margin=new Thickness(6,0,0,0), MinWidth=owner==null?70:84, Padding=new Thickness(8,4,8,4) };
        button.Click+=(_,_)=>Run(owner??this,action);
        return button;
    }

    static Label LabelFor(string text,Control control)=>new() { Content=text, Target=control, VerticalAlignment=VerticalAlignment.Center, Padding=new Thickness(0,2,7,3) };
    static void Place(DockPanel panel,UIElement child,System.Windows.Controls.Dock edge)
    {
        DockPanel.SetDock(child,edge); panel.Children.Add(child);
    }

}

// Shared classic frame for the dialogs opened from the Quality menu.
internal static class QualityDialog
{
    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo
    {
        public int Size;
        public Native.Bounds Monitor,Work;
        public uint Flags;
    }
    [DllImport("user32")] static extern nint MonitorFromWindow(nint handle,uint flags);
    [DllImport("user32")] static extern bool GetMonitorInfoW(nint monitor,ref MonitorInfo info);

    internal static Native.Bounds? WorkArea(nint handle)
    {
        var monitor=MonitorFromWindow(handle,2);
        var info=new MonitorInfo { Size=Marshal.SizeOf<MonitorInfo>() };
        return GetMonitorInfoW(monitor,ref info)?info.Work:null;
    }

    static Size Available(Window owner)
    {
        if(WorkArea(new WindowInteropHelper(owner).Handle) is not {} work)return SystemParameters.WorkArea.Size;
        var dpi=VisualTreeHelper.GetDpi(owner);
        return new Size(Math.Floor((work.Right-work.Left)/dpi.DpiScaleX),Math.Floor((work.Bottom-work.Top)/dpi.DpiScaleY));
    }

    internal static DockPanel Frame(Window window,Window owner,string title,double width)
    {
        var area=Available(owner);
        window.Width=Math.Min(width,area.Width-12);
        window.MaxHeight=area.Height-12;
        window.Owner=owner; window.Title=title; window.ShowInTaskbar=false;
        window.WindowStartupLocation=WindowStartupLocation.CenterOwner;
        window.FontFamily=owner.FontFamily; window.FontSize=owner.FontSize;
        window.UseLayoutRounding=true; window.Background=Brushes.Silver;
        window.Resources.MergedDictionaries.Add(owner.Resources);
        TextOptions.SetTextFormattingMode(window,TextFormattingMode.Display);
        WindowChrome.SetWindowChrome(window,new WindowChrome { CaptionHeight=32, GlassFrameThickness=new Thickness(0),
            ResizeBorderThickness=new Thickness(window.ResizeMode==ResizeMode.NoResize ? 0 : 4), CornerRadius=new CornerRadius(0), UseAeroCaptionButtons=false });
        var frame=new DockPanel { LastChildFill=true, Margin=new Thickness(3) };
        window.Content=new Border { BorderBrush=Brushes.White, BorderThickness=new Thickness(1,1,0,0), Child=frame };
        var bar=new DockPanel { Height=30, Background=(Brush)window.FindResource("Caption") };
        var close=new Button { Content="×", ToolTip="关闭", FontWeight=FontWeights.Bold, Style=(Style)window.FindResource("captionButton"), Margin=new Thickness(4) };
        close.Click+=(_,_)=>window.Close();
        WindowChrome.SetIsHitTestVisibleInChrome(close,true);
        DockPanel.SetDock(close,Dock.Right); bar.Children.Add(close);
        bar.Children.Add(new TextBlock { Text=title, TextTrimming=TextTrimming.CharacterEllipsis, Foreground=Brushes.White, FontWeight=FontWeights.Bold, VerticalAlignment=VerticalAlignment.Center, Margin=new Thickness(8,0,0,0) });
        DockPanel.SetDock(bar,Dock.Top); frame.Children.Add(bar);
        var content=new DockPanel { Margin=new Thickness(10) };
        frame.Children.Add(content);
        return content;
    }
}
