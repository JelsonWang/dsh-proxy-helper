using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Threading.Tasks;
using System.Reflection;

internal class TestView
{
    static void Check(bool condition,string message)
    {
        if(!condition) throw new Exception(message);
        Console.WriteLine("PASS "+message);
    }
    static void Render(MainView view,string name)
    {
        Window w=view.Root;
        w.UpdateLayout();
        var ui=(FrameworkElement)w.Content;
        int width=(int)Math.Ceiling(ui.ActualWidth), height=(int)Math.Ceiling(ui.ActualHeight);
        var bmp=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        bmp.Render(ui);
        var encoder=new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using(var s=File.Create(name+".png")) encoder.Save(s);
        Console.WriteLine(name+" "+width+"x"+height);
    }
    static string Reject(string response)
    {
        var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        int port=((IPEndPoint)listener.LocalEndpoint).Port;
        var worker=Task.Run(()=>{
           using(var c=listener.AcceptTcpClient())
           using(var s=c.GetStream())
           {
               s.ReadTimeout=2000;
               var req=new byte[1024];
               var got=Encoding.ASCII.GetString(req,0,s.Read(req,0,req.Length));
               if(!got.StartsWith("CONNECT api.deepseek.com:443 HTTP/1.1") || got.Contains("Authorization")) throw new Exception("bad proxy request");
               byte[] b=Encoding.ASCII.GetBytes(response);
               s.Write(b,0,b.Length);
           }
        });
        try { string status=Endpoint.Manual(port.ToString()).Verify(); worker.Wait(); return status; }
        finally { listener.Stop(); }
    }
    static void NetworkTests()
    {
        var list=new Discovery();
        list.AddSystem("http=localhost:7890;https=127.0.0.1:10809;socks=127.0.0.1:7891");
        list.Add("http://127.0.0.1:7890/","dup");
        Check(list.Items.Count==2 && list.Items[0].Port==10809,"HTTPS system setting priority, SOCKS ignored, duplicate removal");
        foreach(var x in new[]{"socks5://127.0.0.1:7890","http://a:b@127.0.0.1:7890","https://127.0.0.1:1","0.0.0.0:81","example.org:90","127.0.0.1:80?q=abc","127.0.0.1:65536","localhost:0","localhost:1\r\nextra","http://[::2]:1080"})
            Check(Endpoint.Parse(x,"")==null,"refuse non-local, unsupported, or malformed input");
        Check(Endpoint.Parse("http://[::1]:1080","").Url=="http://[::1]:1080","IPv6 loopback");
        Check(Discovery.BypassesTarget("127.0.0.1,.deepseek.com:443") && !Discovery.BypassesTarget("*.test.com,api.deepseek.com:80"),"NO_PROXY distinction");
        Check(Reject("HTTP/1.1 407 Authentication Required\r\n\r\n").Contains("身份验证"),"authenticated proxy rejected");
        Check(Reject("HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\n\r\nHello")!=null,"plain HTTP service cannot pass TLS");
        Check(Reject("HTTP/1.1 502 Bad Gateway\r\n\r\n").Contains("502"),"tunnel errors rejected");
    }
    static async Task Run()
    {
        NetworkTests();
        string root=Path.GetFullPath("ui-run-"+Guid.NewGuid().ToString("N").Substring(0,7));
        string home=Path.Combine(root,"示例用户",".dsh");
        string undo=Path.Combine(root,"undo");
        Directory.CreateDirectory(home);
        Environment.SetEnvironmentVariable("DSH_HOME",home);
        string env=Path.Combine(home,".env");
        const string original="# 用户原配置\r\nOTHER=kept  # 备注\r\n";
        File.WriteAllText(env,original,new UTF8Encoding(false));
        var view=new MainView(undo);
        Window w=view.Root;
        w.ShowInTaskbar=false; w.Opacity=0;
        w.WindowStartupLocation=WindowStartupLocation.Manual;
        w.Left=-20000; w.Top=-20000;
        w.Show();
        await view.Scan();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(File.ReadAllText(env)==original,"on open no config change");
        Check(view.Get<Button>("Apply").IsEnabled,"selection enabled");
        var ep=(Endpoint)view.Get<ComboBox>("Pick").SelectedItem;
        Console.WriteLine("Chosen: "+ep);
        Check(view.Get<TextBlock>("Summary").Text.Contains("通过"),"real CONNECT plus TLS");
        Render(view,"screen-before");
        // The product prompts on mixed legacy installations. Exercise the same
        // save flow as a modern-only desktop without interacting with the real app.
        typeof(MainView).GetField("legacy",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(view,false);
        if(Discovery.Conflicts(new EnvFile(home,undo),ep)!="") throw new Exception("fixture needs matching environment");
        await view.Save();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Render(view,"screen-after");
        Check(File.ReadAllText(env).StartsWith(original) && new EnvFile(home,undo).Matches(ep.Url),"Save preserved other lines and wrote both variables");
        Check(view.Get<Button>("Undo").IsEnabled,"undo enabled");
        Check(Directory.GetFiles(undo,"*.undo").Length==1,"one encrypted backup");
        await view.Scan();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(view.Get<Button>("Apply").Content.ToString()=="完成","repeat launch no-op");
        view.Get<Button>("SwitchMode").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        view.Get<TextBox>("Port").Text="65536";
        Check(!view.Get<Button>("Apply").IsEnabled,"invalid manual port disabled");
        Render(view,"screen-manual");
        File.WriteAllText("integration-home.txt",home);
        File.WriteAllText("integration-url.txt",ep.Url);
        Console.WriteLine("Fixture ready");
        w.Close();
    }
    [STAThread] public static int Main()
    {
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Startup+=async delegate {
            try { await Run(); app.Shutdown(0); }
            catch(Exception ex) { Console.Error.WriteLine(ex); app.Shutdown(1); }
        };
        return app.Run();
    }
}
