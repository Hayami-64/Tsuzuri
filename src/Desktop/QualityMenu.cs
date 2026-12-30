using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace LingoLayer.Desktop;

public partial class MainWindow
{
    internal readonly VisionPool Models=new();
    string GlossaryScope
    {
        get
        {
            if(keyTarget is not {IsScreen:false} target)return "desktop-screen";
            using var game=Process.GetProcessById((int)target.Pid);
            return game.ProcessName;
        }
    }

    void ShowQuality(object sender,RoutedEventArgs e)
    {
        if(running!=null || checking!=null || selectingScreen || QuickBusy)
        {
            Status.Text="请先停止连续识别或等待当前操作完成";
            return;
        }
        var menu=new ContextMenu{PlacementTarget=Quality,Placement=PlacementMode.Bottom};
        MenuItem Action(string text,Action open)
        {
            var item=new MenuItem{Header=text};
            item.Click+=(_,_)=>{
                if(exiting || running!=null || checking!=null || selectingScreen || QuickBusy)return;
                try { open(); }
                catch(Exception ex) when(ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
                { Status.Text="无法打开设置，请检查目标窗口或重新选择图源"; }
            };
            menu.Items.Add(item);return item;
        }
        menu.Items.Add(ModelChoices());
        Action("OCR 增强与取色…",EditOcr);
        Action("AI 翻译风格与上下文…",EditAiQuality);
        Action("简中术语库…",EditGlossary);
        menu.Items.Add(new Separator());
        foreach(var (name,hint) in new[]{("节能","连续识别中提前回收闲置辅助模型，会话结束或单次用后释放全部模型"),("均衡","停止连续识别且空闲时立即释放。识别中复核与 CPU 引擎闲置一分钟、检测器闲置两分钟后释放"),("性能优先","仅预热选定的主识别器，检测器和回退模型按需加载")})
        {
            var choice=Action("模型 · "+name,()=>{
                settings.ModelMode=name;
                Models.Configure(name,settings.OcrModel);
                if(SaveSettings())Status.Text=name+" · "+hint;
            });
            choice.IsChecked=settings.ModelMode==name;
            choice.ToolTip=hint;
        }
        Quality.ContextMenu=menu;
        menu.IsOpen=true;
    }
    internal MenuItem ModelChoices()
    {
        var recognizers=new MenuItem{Header="识别模型"};
        foreach(var (id,name,hint) in new[]{
            (OcrModelChoice.Auto,"中日英 · Medium + Small 复核","疑难行用 Small 复核，指定其他原文语言时使用对应引擎"),
            (OcrModelChoice.Medium,"PP-OCRv6 Medium","中日英及拉丁字母；优先精度"),
            (OcrModelChoice.Small,"PP-OCRv6 Small","中日英及拉丁字母；轻量模型"),
            (OcrModelChoice.Meiki,"MeikiOCR · 游戏日语","自动或日语的横排短句；竖排和过长行使用原模型"),
            (OcrModelChoice.KoreanV6,"韩语 PP-OCRv6 Small","自动或韩语选区；其他指定语言保留原模型")})
        {
            if(id==settings.OcrModel)recognizers.Header="识别模型 · "+name;
            var item=new MenuItem{Header=name,IsChecked=id==settings.OcrModel,ToolTip=hint};
            item.Click+=(_,_)=>{
                if(exiting || running!=null || checking!=null || selectingScreen || QuickBusy || settings.OcrModel==id)return;
                settings.OcrModel=id;
                Models.Configure(settings.ModelMode,id);
                if(SaveSettings())Status.Text="识别模型："+name+" · "+hint;
                if(offlineImage)_=RescanImage();
            };
            recognizers.Items.Add(item);
        }
        return recognizers;
    }
}
