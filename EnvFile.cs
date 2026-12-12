using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;

internal sealed class Guidance : Exception
{
    public Guidance(string text) : base(text) { }
}

// One snapshot per reload. Keep byte-for-byte line endings and all unrelated assignments.
internal sealed class EnvFile
{
    internal readonly string FileName;
    internal readonly bool Exists;
    internal readonly Dictionary<string,string> Values = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
    private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false,true);
    private const int MaxBytes = 2 * 1024 * 1024;
    private readonly byte[] original;
    private readonly string undoDir;
    private readonly string input;
    private readonly bool bom;
    private readonly string newline;
    private static readonly string[] Keys = { "HTTPS_PROXY", "HTTP_PROXY" };
    private static readonly Regex Assignment = new Regex(@"^(?<prefix>[ \t]*(?:export[ \t]+)?)(?<name>[A-Za-z_][A-Za-z0-9_.-]*)(?<eq>[ \t]*=[ \t]*)(?<rest>.*)$", RegexOptions.CultureInvariant);

    internal static string Home()
    {
        string profile=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string h=Environment.GetEnvironmentVariable("DSH_HOME");
        if (string.IsNullOrWhiteSpace(h)) h=Path.Combine(profile,".dsh");
        else if (h=="~") h=profile;
        else if (h.StartsWith(@"~\") || h.StartsWith("~/")) h=Path.Combine(profile,h.Substring(2));
        if (!Regex.IsMatch(h,@"^[a-zA-Z]:[\\/]") || h.Substring(2).Contains(":"))
            throw new Guidance("DSH_HOME 需要指向本机的绝对路径。请检查后再打开工具。");
        string path=Path.GetFullPath(h);
        if (path.TrimEnd('\\')==Path.GetPathRoot(path).TrimEnd('\\'))
            throw new Guidance("DSH_HOME 指向磁盘根目录。请改用 DSH 专用目录。");
        return path;
    }
    internal static string BackupDirectory()
    {
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DshProxyHelper","undo");
    }

    internal EnvFile(string home, string backups)
    {
        FileName=Path.Combine(Path.GetFullPath(home),".env");
        undoDir=Path.GetFullPath(backups);
        original=Read(FileName);
        Exists=original!=null;
        byte[] bytes=original??new byte[0];
        bom=bytes.Length>=3 && bytes[0]==239 && bytes[1]==187 && bytes[2]==191;
        try { input=Utf8.GetString(bytes,bom?3:0,bytes.Length-(bom?3:0)); }
        catch (DecoderFallbackException) { throw new Guidance("现有 .env 不是有效的 UTF-8 文件。请先检查文件编码，原文件未改动。"); }
        if (input.IndexOf('\0')>=0) throw new Guidance("现有 .env 含二进制字符，无法安全修改。请检查编码。");
        Match nl=Regex.Match(input,@"\r\n|\n|\r");
        newline=nl.Success ? nl.Value : "\r\n";
        Rewrite(null);
    }
    private static byte[] Read(string path)
    {
        try
        {
            var attrs=File.GetAttributes(path);
            if ((attrs & (FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)
                throw new Guidance("目标文件是链接或目录，已停止操作。请检查 .env 路径。");
            using (var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                if (f.Length>MaxBytes+65536) throw new Guidance("文件过大，已停止操作。请检查 .env 和备份文件。");
                using (var b=new MemoryStream()) { f.CopyTo(b); return b.ToArray(); }
            }
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }
    private static bool Same(byte[] a, byte[] b)
    {
        return a==null ? b==null : b!=null && a.SequenceEqual(b);
    }
    private static bool IsProxy(string name) { return Keys.Contains(name,StringComparer.OrdinalIgnoreCase); }

    // Do not mistake the contents of a multiline secret for an independent setting.
    // Ambiguous quoting is left untouched by rejecting the whole edit.
    private string Rewrite(string url)
    {
        var text=new StringBuilder();
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string[] parts=Regex.Split(input,@"(\r\n|\r|\n)");
        int row=0;
        for(int i=0;i<parts.Length;i+=2)
        {
            row++;
            string line=parts[i];
            string eol=(i+1<parts.Length) ? parts[i+1] : "";
            string trim=line.TrimStart(' ','\t');
            if (trim=="" || trim.StartsWith("#")) { text.Append(line).Append(eol); continue; }
            Match m=Assignment.Match(line);
            if(!m.Success) throw InvalidLine(row);
            string name=m.Groups["name"].Value;
            string rest=m.Groups["rest"].Value;
            string value, tail;
            if (rest.Length>0 && (rest[0]=='\'' || rest[0]=='"' || rest[0]==(char)96))
            {
                int end=rest.IndexOf(rest[0],1);
                if (end<1 || (end>1 && rest[end-1]=='\\')) throw InvalidLine(row);
                value=rest.Substring(1,end-1);
                tail=rest.Substring(end+1);
                if (tail.TrimStart()!="" && !tail.TrimStart().StartsWith("#")) throw InvalidLine(row);
            }
            else
            {
                int hash=rest.IndexOf('#');
                value=(hash<0?rest:rest.Substring(0,hash)).TrimEnd(' ','\t');
                tail=rest.Substring(value.Length);
                if (value.EndsWith("\\")) throw InvalidLine(row);
            }
            if (url==null && (IsProxy(name) || name.Equals("ALL_PROXY",StringComparison.OrdinalIgnoreCase) || name.Equals("NO_PROXY",StringComparison.OrdinalIgnoreCase)))
                Values[name]=value;
            if (url!=null && IsProxy(name))
            {
                // Keep inline comments, consolidate earlier duplicate assignments.
                if (tail.StartsWith("#")) tail=" "+tail;
                if (seen.Add(name)) line=m.Groups["prefix"].Value+name.ToUpperInvariant()+m.Groups["eq"].Value+url+tail;
                else line=tail.TrimStart();
            }
            text.Append(line).Append(eol);
        }
        if (url!=null)
        {
            foreach (string name in Keys)
            {
                if (seen.Contains(name)) continue;
                if (text.Length>0 && text[text.Length-1]!='\r' && text[text.Length-1]!='\n') text.Append(newline);
                text.Append(name).Append('=').Append(url).Append(newline);
            }
        }
        return text.ToString();
    }
    private static Guidance InvalidLine(int row)
    {
        return new Guidance("第 "+row+" 行可能包含多行值或特殊语法。为保留原内容，已停止修改。请检查 .env。");
    }
    internal string Get(string name) { string v; return Values.TryGetValue(name,out v)?v:null; }
    internal byte[] Plan(string url)
    {
        if (!Endpoint.IsCanonical(url)) throw new Guidance("只支持本机 HTTP 或 Mixed 代理端口。");
        byte[] bytes=Utf8.GetBytes((bom?"\uFEFF":"")+Rewrite(url));
        if(bytes.Length>MaxBytes) throw new Guidance("配置文件超过 2 MB，已停止修改。");
        return bytes;
    }
    internal bool Matches(string url)
    {
        if (!Exists || Get("HTTP_PROXY")!=url || Get("HTTPS_PROXY")!=url) return false;
        return Same(original,Utf8.GetBytes((bom?"\uFEFF":"")+Rewrite(url)));
    }

    private static byte[] Digest(byte[] data)
    {
        using(var sha=SHA256.Create()) return sha.ComputeHash(data);
    }
    private byte[] Context(byte[] data)
    {
        return Digest(Utf8.GetBytes("DshProxyHelper/v1\n"+FileName.ToUpperInvariant()+"\n"+Convert.ToBase64String(Digest(data))));
    }
    private string BackupPrefix(byte[] data)
    {
        return BitConverter.ToString(Context(data)).Replace("-","");
    }
    private string LatestBackup()
    {
        if (!Exists || !Directory.Exists(undoDir)) return null;
        return Directory.GetFiles(undoDir,BackupPrefix(original)+"-*.undo")
            .OrderByDescending(p=>p,StringComparer.Ordinal).FirstOrDefault();
    }
    internal bool CanRestore
    {
        get
        {
            try { return LatestBackup()!=null; }
            catch(IOException) { return false; }
            catch(UnauthorizedAccessException) { return false; }
        }
    }

    private void CheckOriginal()
    {
        if (!Same(original,Read(FileName))) throw new Guidance("检测期间 .env 已被其他程序修改。请点「重新检测」后再操作。");
    }
    private static void Store(string name,byte[] bytes,Action check)
    {
        string dir=Path.GetDirectoryName(name);
        Directory.CreateDirectory(dir);
        string tmp=Path.Combine(dir,".dsh-proxy-"+Guid.NewGuid().ToString("N")+".tmp");
        try
        {
            using (var stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                stream.Write(bytes,0,bytes.Length);
                stream.Flush(true);
            }
            if (check!=null) check();
            if(File.Exists(name)) File.Replace(tmp,name,null);
            else File.Move(tmp,name);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
    internal bool Apply(string url)
    {
        byte[] data=Plan(url);
        CheckOriginal();
        if (Same(original,data)) return false;
        byte[] block=new byte[(Exists?original.Length:0)+1];
        if (Exists) { block[0]=1; Buffer.BlockCopy(original,0,block,1,original.Length); }
        byte[] encrypted=ProtectedData.Protect(block,Context(data),DataProtectionScope.CurrentUser);
        string record=Path.Combine(undoDir,BackupPrefix(data)+"-"+DateTime.UtcNow.Ticks.ToString("D19")+"-"+Guid.NewGuid().ToString("N").Substring(0,8)+".undo");
        Store(record,encrypted,null);
        try { Store(FileName,data,CheckOriginal); }
        catch
        {
            if (Same(original,Read(FileName))) File.Delete(record);
            throw;
        }
        if (!Same(data,Read(FileName))) throw new Guidance("写入后的文件校验失败，请重新检测并核对 .env。");
        return true;
    }
    internal void Restore()
    {
        CheckOriginal();
        string record=LatestBackup();
        if (record==null) throw new Guidance("没有与当前文件匹配的备份。为保护后续修改，未执行还原。");
        byte[] block=ProtectedData.Unprotect(Read(record),Context(original),DataProtectionScope.CurrentUser);
        if (block.Length==0 || block[0]>1 || (block[0]==0 && block.Length!=1)) throw new Guidance("无法识别这份备份，未执行还原。");
        byte[] before=(block[0]==1) ? block.Skip(1).ToArray() : null;
        if (before==null) { CheckOriginal(); File.Delete(FileName); }
        else Store(FileName,before,CheckOriginal);
        if (!Same(before,Read(FileName))) throw new Guidance("请重新检测，还原后的文件未通过校验。");
        try { File.Delete(record); } catch(IOException) { } catch(UnauthorizedAccessException) { }
    }
}
