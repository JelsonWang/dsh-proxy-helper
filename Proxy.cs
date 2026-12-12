using System;
using System.IO;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using Microsoft.Win32;

internal sealed class Endpoint
{
    internal readonly IPAddress Address;
    internal readonly int Port;
    internal readonly string Source;
    internal string Url { get { return "http://"+new IPEndPoint(Address,Port).ToString(); } }
    public override string ToString() { return new IPEndPoint(Address,Port).ToString()+"     ·     "+Source; }
    private Endpoint(IPAddress addr,int port,string source) { Address=addr; Port=port; Source=source; }

    internal static Endpoint Parse(string raw,string source)
    {
        if(string.IsNullOrWhiteSpace(raw)) return null;
        Match m=Regex.Match(raw.Trim(),@"\A(?:http://)?(localhost|127\.0\.0\.1|\[::1\]):([0-9]{1,5})/?\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        if(!m.Success) return null;
        int port=int.Parse(m.Groups[2].Value);
        if(port==0 || port>65535) return null;
        IPAddress a=m.Groups[1].Value=="[::1]"?IPAddress.IPv6Loopback:IPAddress.Loopback;
        return new Endpoint(a,port,source);
    }
    internal static bool IsCanonical(string raw)
    {
        var ep=Parse(raw,"");
        return ep!=null && ep.Url==raw;
    }
    internal static Endpoint Manual(string port)
    {
        if(port==null || !Regex.IsMatch(port.Trim(),@"\A[0-9]{1,5}\z")) return null;
        return Parse("127.0.0.1:"+port.Trim(),"手动填写");
    }

    // A successful CONNECT alone is insufficient. Validate the public server certificate
    // through the tunnel without sending an API request, a password, or any file content.
    internal string Verify()
    {
        const string host="api.deepseek.com";
        string stage="该端口没有响应。请先打开代理软件。";
        try
        {
            using(var tcp=new TcpClient(Address.AddressFamily))
            {
                tcp.NoDelay=true;
                IAsyncResult ar=tcp.BeginConnect(Address,Port,null,null);
                using (var handle=ar.AsyncWaitHandle)
                {
                    if(!handle.WaitOne(1300)) return stage;
                    tcp.EndConnect(ar);
                }
                using(var stream=tcp.GetStream())
                {
                    stage="未收到 HTTP 代理响应。请确认使用 HTTP 或 Mixed 端口。";
                    stream.WriteTimeout=2000;
                    stream.ReadTimeout=4000;
                    byte[] request=Encoding.ASCII.GetBytes("CONNECT "+host+":443 HTTP/1.1\r\nHost: "+host+":443\r\n\r\n");
                    stream.Write(request,0,request.Length);
                    var header=new StringBuilder();
                    Stopwatch deadline=Stopwatch.StartNew();
                    bool complete=false;
                    for(int i=0;i<8192 && deadline.ElapsedMilliseconds<4500;i++)
                    {
                        int ch=stream.ReadByte();
                        if(ch<0 || ch==0) return stage;
                        header.Append((char)ch);
                        if(ch==10 && i>=3 && header[i-1]==13 && header[i-2]==10 && header[i-3]==13)
                        { complete=true; break; }
                    }
                    if(!complete) return stage;
                    Match m=Regex.Match(header.ToString(),@"\AHTTP/1\.[01] ([0-9]{3})(?: |\r\n)");
                    if(!m.Success) return stage;
                    string code=m.Groups[1].Value;
                    if(code=="407") return "代理要求身份验证。请选择免登录的本机 HTTP 或 Mixed 端口。";
                    if(code!="200") return "代理返回 HTTP "+code+"。请检查节点或改用 HTTP / Mixed 端口。";
                    stage="通过代理连接 DeepSeek 时，TLS 握手或证书验证失败。请检查节点、网络和系统时间。";
                    using(var ssl=new SslStream(stream,false))
                    {
                        IAsyncResult handshake=ssl.BeginAuthenticateAsClient(host,null,SslProtocols.Tls12,false,null,null);
                        using (var handle=handshake.AsyncWaitHandle)
                        {
                            if(!handle.WaitOne(6000)) return "连接 DeepSeek 超时。请更换节点后重新检测。";
                            ssl.EndAuthenticateAsClient(handshake);
                        }
                        return ssl.IsAuthenticated && ssl.IsEncrypted ? null : stage;
                    }
                }
            }
        }
        catch(SocketException) { return stage; }
        catch(IOException) { return stage; }
        catch(AuthenticationException) { return stage; }
        catch(ObjectDisposedException) { return stage; }
        catch(InvalidOperationException) { return stage; }
    }
}
internal sealed class Discovery
{
    internal readonly List<Endpoint> Items=new List<Endpoint>();
    internal void Add(string raw,string source)
    {
        Endpoint candidate=Endpoint.Parse(raw,source);
        if(candidate!=null && !Items.Any(e=>e.Url==candidate.Url)) Items.Add(candidate);
    }
    internal void AddSystem(string setting)
    {
        if(string.IsNullOrWhiteSpace(setting)) return;
        foreach(string scheme in new[]{"https","http",""})
        {
            foreach(string item in setting.Split(';'))
            {
                int eq=item.IndexOf('=');
                string key=eq<0?"":item.Substring(0,eq).Trim();
                if(!scheme.Equals(key,StringComparison.OrdinalIgnoreCase)) continue;
                Add(item.Substring(eq+1),"Windows 系统代理");
            }
        }
    }
    private static int Preference(int port)
    {
        switch(port)
        {
            case 7890: case 7897: case 7892: case 10809: case 10808:
            case 8080: case 2080: case 1080: case 8888: return 0;
            default: return 1;
        }
    }
    internal static List<Endpoint> Find(EnvFile file)
    {
        var list=new Discovery();
        try
        {
            using(var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings"))
            {
                if(key!=null && Convert.ToString(key.GetValue("ProxyEnable"))=="1")
                    list.AddSystem(key.GetValue("ProxyServer") as string);
            }
        }
        catch(System.Security.SecurityException) { }
        catch(UnauthorizedAccessException) { }
        catch(IOException) { }
        string[] keys={"HTTPS_PROXY","HTTP_PROXY","ALL_PROXY"};
        foreach(var variable in keys) list.Add(Environment.GetEnvironmentVariable(variable),"环境变量 "+variable);
        if(file!=null) foreach(var variable in keys) list.Add(file.Get(variable),"DSH 原有配置");
        foreach(var p in ClientPorts.GetIPv4().OrderBy(p=>Preference(p.Key)))
            list.Add("127.0.0.1:"+p.Key,p.Value);
        // Discard stale loopback ports. Only configured endpoints or identified
        // clients can enter the list, never arbitrary listening services.
        try
        {
            var active=IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners();
            list.Items.RemoveAll(e=>!active.Any(l=>l.Port==e.Port && (l.Address.Equals(e.Address) ||
                l.Address.Equals(IPAddress.IPv6Any) || (l.Address.Equals(IPAddress.Any) && e.Address.Equals(IPAddress.Loopback)))));
        }
        catch(NetworkInformationException) { }
        return list.Items.Take(12).ToList();
    }
    internal static bool BypassesTarget(string value)
    {
        if(value==null) return false;
        foreach(string part in value.Split(','))
        {
            var rule=part.Trim().ToLowerInvariant();
            if (rule.EndsWith(":443")) rule=rule.Substring(0,rule.Length-4);
            if(rule=="*") return true;
            if(rule.StartsWith("*.")) rule=rule.Substring(2);
            rule=rule.TrimStart('.');
            if(rule.Length>0 && ("api.deepseek.com"==rule || "api.deepseek.com".EndsWith("."+rule,StringComparison.Ordinal))) return true;
        }
        return false;
    }
    internal static string Conflicts(EnvFile file,Endpoint ep)
    {
        var messages=new List<string>();
        if(ep!=null)
        {
            var conflicts=new List<string>();
            foreach(var name in new[]{"HTTPS_PROXY","HTTP_PROXY"})
            {
                string inherited=Environment.GetEnvironmentVariable(name);
                Endpoint other=Endpoint.Parse(inherited,"");
                if(inherited!=null && (other==null || other.Url!=ep.Url)) conflicts.Add(name);
            }
            if(conflicts.Count!=0) messages.Add("启动环境中的 "+string.Join("、",conflicts)+" 会优先于文件。请将其改为同一地址或在启动 DSH 前取消设置。");
        }
        if (BypassesTarget(Environment.GetEnvironmentVariable("NO_PROXY")??file.Get("NO_PROXY")))
            messages.Add("NO_PROXY 指定了 DeepSeek 直连。要使用代理，请先移除对应的例外规则。");
        return string.Join("\n",messages);
    }
}

internal static class Compatibility
{
    internal static bool HasDesktop()
    {
        string[] roots={Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs"),
                        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)};
        return roots.Any(d=>!string.IsNullOrEmpty(d) && File.Exists(Path.Combine(d,"DeepSeek Harness","DeepSeek Harness.exe")));
    }
    internal static bool LegacyLoader(string code)
    {
        return code.Contains("BOOTSTRAP_NAMES") && code.Contains("HTTP_PROXY") &&
            Regex.IsMatch(code,@"function\s+readEnvLayer\(\s*binName\s*,\s*dir\s*,\s*warn\s*\)") &&
            code.Contains("isBootstrapOnly(name)") && !code.Contains("HOME_LAYER_PROXY_NAMES");
    }
    internal static bool HasLegacyCli()
    {
        string npm=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"npm");
        foreach(string prefix in new[]{npm}.Concat((Environment.GetEnvironmentVariable("PATH")??"").Split(';')).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                string dir=prefix.Trim().Trim('"');
                if(!Regex.IsMatch(dir,@"^[a-zA-Z]:[\\/]")) continue;
                if (!File.Exists(Path.Combine(dir,"dsh.cmd")) && !File.Exists(Path.Combine(dir,"dsh.ps1"))) continue;
                string scope=Path.Combine(dir,"node_modules","@deepseek-ai");
                foreach (string parent in new[]{Path.Combine(scope,"dsh","node_modules","@deepseek-ai"),scope})
                {
                    var f=new FileInfo(Path.Combine(parent,"dsh-app-boot","lib","index.js"));
                    if(f.Exists && f.Length<4*1024*1024 && LegacyLoader(File.ReadAllText(f.FullName))) return true;
                }
            }
            catch (Exception) { /* Version detection is optional for nonstandard installations. */ }
        }
        return false;
    }
}
