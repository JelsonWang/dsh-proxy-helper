using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;

[assembly: AssemblyTitle("DSH 代理助手")]
[assembly: AssemblyDescription("为 DeepSeek Harness 检测并配置本机 HTTP 代理")]
[assembly: AssemblyProduct("DSH 代理助手")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

internal static class Program
{
    [STAThread]
    public static void Main()
    {
        using(var single=new Mutex(false,@"Local\DshProxyHelper_v1"))
        {
            bool owned=false;
            try
            {
                try { owned=single.WaitOne(0); } catch(AbandonedMutexException) { owned=true; }
                if(!owned) { MessageBox.Show("助手已经打开，请切换到原来的窗口。","DSH 代理助手"); return; }
                var application=new Application();
                var screen=new MainView();
                screen.Root.Loaded+=async delegate { await screen.Scan(); };
                application.Run(screen.Root);
            }
            catch(Exception ex) { MessageBox.Show(MainView.Explain(ex),"DSH 代理助手",MessageBoxButton.OK,MessageBoxImage.Warning); }
            finally { if(owned) single.ReleaseMutex(); }
        }
    }
}

internal sealed class MainView
{
    internal readonly Window Root;
    private readonly Button apply,undo,refresh,toggle;
    private readonly TextBox port;
    private readonly ComboBox pick;
    private EnvFile file;
    private readonly string backupDir;
    private bool manual,updating,busy,legacy,desktop,finished;
    private string verified;
    private int scanId;
    private bool Blocked { get { return legacy && !desktop; } }
    private Endpoint Choice { get { return manual ? Endpoint.Manual(port.Text) : pick.SelectedItem as Endpoint; } }

    internal MainView(string undoDirectory=null)
    {
        backupDir=undoDirectory??EnvFile.BackupDirectory();
        using(var source=Assembly.GetExecutingAssembly().GetManifestResourceStream("Main.xaml"))
            Root=(Window)XamlReader.Load(source);
        Root.MaxHeight=Math.Max(330,SystemParameters.WorkArea.Height-30);
        Root.Width=Math.Min(Root.Width,Math.Max(Root.MinWidth,SystemParameters.WorkArea.Width-30));
        apply=Get<Button>("Apply"); undo=Get<Button>("Undo"); refresh=Get<Button>("Refresh");
        toggle=Get<Button>("SwitchMode"); pick=Get<ComboBox>("Pick"); port=Get<TextBox>("Port");
        refresh.Click+=async delegate { await Scan(); };
        toggle.Click+=async delegate {
            if(manual) { await Scan(); return; }
            SetMode(true); Changed(); port.Focus(); port.SelectAll();
        };
        port.TextChanged+=delegate { if(!updating && manual) Changed(); };
        pick.SelectionChanged+=delegate { if(!updating && !manual) Changed(); };
        apply.Click+=async delegate { if(finished) Root.Close(); else await Save(); };
        undo.Click+=delegate { Undo(); };
        Root.Closed+=delegate { ++scanId; };
    }
    internal T Get<T>(string name) where T:FrameworkElement { return (T)Root.FindName(name); }
    private void SetMode(bool value)
    {
        manual=value;
        pick.Visibility=manual?Visibility.Collapsed:Visibility.Visible;
        Get<Border>("ManualBox").Visibility=manual?Visibility.Visible:Visibility.Collapsed;
        Get<TextBlock>("AddressTitle").Text=manual?"本机 HTTP / Mixed 端口":"检测到的代理端口";
        toggle.Content=manual?"自动检测":"手动填写";
    }
    private static Brush ColorOf(string hex) { return (Brush)new BrushConverter().ConvertFromString(hex); }
    private void Display(string kind,string title,string detail)
    {
        string bg="#EAF3FE",fg="#1D5C94";
        if(kind=="ok"){ bg="#E5F6EF"; fg="#096653"; }
        else if(kind=="error"){ bg="#FFF0ED"; fg="#AB372B"; }
        else if(kind=="warn"){ bg="#FFF4DD"; fg="#885014"; }
        Get<Border>("Status").Background=ColorOf(bg);
        Get<Ellipse>("Lamp").Fill=ColorOf(fg);
        Get<TextBlock>("Summary").Foreground=ColorOf(fg);
        Get<TextBlock>("Summary").Text=title;
        Get<TextBlock>("Detail").Text=detail;
    }
    private void Update()
    {
        var e=Choice;
        bool match=file!=null && e!=null && file.Matches(e.Url);
        var alerts=new List<string>();
        if (legacy) alerts.Add(desktop ?
            "检测到旧版 dsh 命令行。此配置适用于新版桌面端，旧命令行会拒绝启动。使用命令行前请先升级。" :
            "检测到不支持此配置的旧版 dsh 命令行。请先升级 DeepSeek Harness，再重新检测。");
        if (file!=null)
        {
            string conflicts=Discovery.Conflicts(file,e);
            if(conflicts.Length>0) alerts.Add(conflicts);
            Get<TextBlock>("Target").Text=file.FileName;
            Get<TextBlock>("Impact").Text=match ?
                "文件中的两项代理地址已经匹配，无需重复写入。" :
                (file.Exists ? "将加密备份原文件，只更新 HTTP_PROXY 和 HTTPS_PROXY。" :
                "将创建 .env，写入 HTTP_PROXY 和 HTTPS_PROXY。");
        }
        Get<Border>("Notice").Visibility=alerts.Count>0?Visibility.Visible:Visibility.Collapsed;
        Get<TextBlock>("Caution").Text=string.Join("\n",alerts);
        bool available=!busy && file!=null;
        bool done=match && e!=null && e.Url==verified;
        finished=done;
        apply.Content=finished?"完成":(match?"验证配置":(e!=null && verified==e.Url?"一键配置":"验证并配置"));
        apply.IsEnabled=available && e!=null && (!Blocked || match);
        refresh.IsEnabled=!busy;
        toggle.IsEnabled=available;
        port.IsEnabled=available;
        pick.IsEnabled=available && pick.Items.Count>0;
        undo.IsEnabled=available && file.CanRestore;
        undo.ToolTip=undo.IsEnabled?"恢复这次修改前的文件":"当前文件没有匹配的备份";
        ToolTipService.SetShowOnDisabled(undo,true);
    }
    private void Changed()
    {
        ++scanId;
        verified=null;
        busy=false;
        if(Choice==null) Display("info","请输入 1 至 65535 之间的端口号","可在代理软件中查看 HTTP 或 Mixed 端口。仅支持免登录的本机代理。");
        else Display("info","等待验证","点击下方按钮后，将通过此端口连接 api.deepseek.com，验证通过后再保存。");
        Update();
    }
    internal static string Explain(Exception ex)
    {
        if (ex is Guidance) return ex.Message;
        if (ex is UnauthorizedAccessException) return "无法访问 DSH 配置或备份目录。请检查当前账户的文件权限。";
        if (ex is CryptographicException) return "Windows 无法处理这份加密备份。请使用创建备份时的 Windows 账户。";
        if (ex is PathTooLongException) return "配置路径过长。请检查 DSH_HOME。";
        if (ex is IOException) return "读写失败。请检查配置目录是否可用、磁盘空间是否足够或文件是否被占用。";
        return "操作未完成。请重新打开助手。错误类型为 "+ex.GetType().Name+"。";
    }
    private void Failed(Exception ex)
    {
        verified=null;
        busy=false;
        if (ex is UnauthorizedAccessException || ex is IOException) file=null;
        Display("error","操作未完成",Explain(ex));
        Update();
    }
    private void ReadFile()
    {
        file=null;
        string home=EnvFile.Home();
        Get<TextBlock>("Target").Text=System.IO.Path.Combine(home,".env");
        file=new EnvFile(home,backupDir);
    }
    internal async Task Scan()
    {
        int run=++scanId;
        busy=true; verified=null;
        try
        {
            updating=true;
            SetMode(false);
            pick.ItemsSource=null;
            port.Text="";
            Get<TextBlock>("Impact").Text="只更新 HTTP_PROXY 和 HTTPS_PROXY，保留其他设置。";
            ReadFile();
            Update();
            Display("info","正在查找本机代理","优先检查已启用的 Windows 系统代理。");
            EnvFile snapshot=file;
            var found=await Task.Run(()=>new { Items=Discovery.Find(snapshot), Legacy=Compatibility.HasLegacyCli(), Desktop=Compatibility.HasDesktop() });
            if (scanId!=run) return;
            legacy=found.Legacy; desktop=found.Desktop;
            List<Endpoint> items=found.Items;
            pick.ItemsSource=items;
            if(items.Count==0)
            {
                SetMode(true);
                Display("warn","没有找到本机代理","请先打开代理软件并启用系统代理，再点「重新检测」。也可以直接填写 HTTP 或 Mixed 端口。");
                return;
            }
            string error=null;
            // Stop at the first validated candidate. Changing the selection cancels
            // further automatic checks and always requires a fresh validation.
            foreach(var ep in items.Take(6))
            {
                updating=true;
                pick.SelectedItem=ep;
                updating=false;
                busy=false;
                Update();
                apply.IsEnabled=false;
                Display("info","正在验证端口 "+ep.Port,"正在通过本机代理连接 api.deepseek.com，不会发送 API 密钥。");
                string failure=await Task.Run(()=>ep.Verify());
                if(scanId!=run) return;
                if(failure==null)
                {
                    verified=ep.Url;
                    bool conflict=Discovery.Conflicts(file,ep)!="";
                    Display(conflict?"warn":"ok",conflict?"连接已通过，存在环境变量冲突":
                        (file.Matches(verified)?"代理可用，配置已匹配":"代理连接验证通过"),
                        "已通过 "+ep.Url+" 与 api.deepseek.com 建立加密连接。");
                    return;
                }
                if(error==null) error=failure;
            }
            updating=true;
            pick.SelectedIndex=0;
            Display("error","未找到通过验证的端口",error+" 可切换地址或手动填写。");
        }
        catch(Exception ex) { if(scanId==run) Failed(ex); }
        finally { if(scanId==run) { busy=false; updating=false; Update(); } }
    }
    internal async Task Save()
    {
        if(busy || file==null || Choice==null) return;
        Endpoint e=Choice;
        bool change=!file.Matches(e.Url);
        if(change && Blocked) return;
        bool otherProxy=new[]{"HTTP_PROXY","HTTPS_PROXY"}.Any(k=>file.Get(k)!=null && Endpoint.Parse(file.Get(k),"")==null);
        if(change && (legacy || Discovery.Conflicts(file,e)!="" || otherProxy))
        {
            string info=Get<TextBlock>("Caution").Text;
            if(otherProxy)
                info+="\n原代理包含其他地址、协议或登录信息，将被替换。";
            if(MessageBox.Show(Root,info.Trim()+"\n\n仍将 "+e.Url+" 写入 DSH 配置吗？","确认更改",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
        }
        int run=++scanId;
        busy=true; verified=null;
        try
        {
            Update();
            Display("info","正在验证代理","通过 HTTP 隧道和 TLS 证书验证后再写入文件。");
            string failure=await Task.Run(()=>e.Verify());
            if(run!=scanId) return;
            if(failure!=null) { Display("error","验证失败，未更改配置",failure); return; }
            bool changed=file.Apply(e.Url);
            ReadFile();
            verified=e.Url;
            bool conflict=Discovery.Conflicts(file,e)!="";
            Display(conflict?"warn":"ok",conflict?"文件已匹配，请处理环境变量":(changed?"配置已保存":"连接验证通过，配置已匹配"),
                conflict?"请按下方提示处理冲突，随后完全退出并重新打开 DSH。":"请完全退出 DSH（包括系统托盘），再重新打开。代理软件需保持运行。");
        }
        catch(Exception ex) { if(scanId==run) Failed(ex); }
        finally { if(run==scanId) { busy=false; Update(); } }
    }
    private void Undo()
    {
        if(file==null || busy || !file.CanRestore) return;
        if(MessageBox.Show(Root,"将还原到上次配置前的状态。如果原来没有 .env，将移除本工具新建的文件。\n\n确定还原吗？","还原 DSH 配置",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
        ++scanId;
        try
        {
            verified=null;
            file.Restore();
            ReadFile();
            Update();
            Display("ok","已还原上次配置","请完全退出并重新打开 DSH。此操作没有更改系统代理。");
            Get<TextBlock>("Impact").Text=file.Exists?"已恢复修改前的文件内容。":"已移除由助手创建的 .env 文件。";
        }
        catch(Exception ex) { Failed(ex); }
    }
}
