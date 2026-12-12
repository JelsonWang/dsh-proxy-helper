using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

// Build in the same assembly as EnvFile.cs and the production Endpoint class.
internal static class EnvTests
{
    private const string A = "http://127.0.0.1:7892";
    private const string B = "http://127.0.0.1:7890";
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    private static string root;
    private static int passed;

    private sealed class Fixture
    {
        internal readonly string Home, Undo, Env;
        internal Fixture(string id, string initial)
        {
            Home = Path.Combine(root, id, "用户 配置", ".dsh");
            Undo = Path.Combine(root, id, "undo");
            Env = Path.Combine(Home, ".env");
            if (initial != null) Write(initial);
        }
        internal void Write(string text)
        {
            Directory.CreateDirectory(Home);
            File.WriteAllBytes(Env, Utf8.GetBytes(text));
        }
        internal EnvFile Open() { return new EnvFile(Home, Undo); }
        internal void Expect(string text)
        {
            Assert(text == null ? !File.Exists(Env) :
                File.Exists(Env) && File.ReadAllBytes(Env).SequenceEqual(Utf8.GetBytes(text)), "file contents");
        }
        internal string[] Records()
        {
            return Directory.Exists(Undo) ? Directory.GetFiles(Undo, "*.undo") : new string[0];
        }
    }

    private static string Workspace()
    {
        foreach (string path in new[] { AppDomain.CurrentDomain.BaseDirectory, Environment.CurrentDirectory })
        {
            for (var dir = new DirectoryInfo(path); dir != null; dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "EnvFile.cs")) && File.Exists(Path.Combine(dir.FullName, "EnvTests.cs")))
                    return dir.FullName;
                if (File.Exists(Path.Combine(dir.FullName, "work", "EnvFile.cs")))
                    return Path.Combine(dir.FullName, "work");
            }
        }
        throw new InvalidOperationException("Expected the source directory containing EnvFile.cs.");
    }
    private static void Assert(bool ok, string label)
    {
        if (!ok) throw new Exception("Failed: " + label);
        passed++;
    }
    private static void Refuse(Action action, string label)
    {
        try { action(); }
        catch (Guidance) { passed++; return; }
        throw new Exception("Expected rejection: " + label);
    }
    private static void RefuseIo(Action action, string label)
    {
        try { action(); }
        catch (IOException) { passed++; return; }
        catch (UnauthorizedAccessException) { passed++; return; }
        catch (Guidance) { passed++; return; }
        throw new Exception("Expected storage failure: " + label);
    }
    private static string Pair(string url, string eol)
    {
        return "HTTPS_PROXY=" + url + eol + "HTTP_PROXY=" + url + eol;
    }
    private static void CreateAndUndo()
    {
        foreach (bool exists in new[] { false, true })
        {
            string initial = exists ? "" : null;
            var f = new Fixture(exists ? "empty" : "missing", initial);
            EnvFile before = f.Open();
            Assert(before.Exists == exists && !before.CanRestore, "initial state");
            Assert(!before.Matches(A) && before.Plan(A).SequenceEqual(Utf8.GetBytes(Pair(A, "\r\n"))), "plan");
            f.Expect(initial);
            Assert(!Directory.Exists(f.Undo), "plan must not create backup");
            Assert(before.Apply(A), "initial write");
            f.Expect(Pair(A, "\r\n"));
            Assert(f.Open().CanRestore, "undo available");
            f.Open().Restore();
            f.Expect(initial);
            Assert(!f.Open().CanRestore, "undo consumed");
            Refuse(() => f.Open().Restore(), "repeated restore");
        }
    }
    private static void Preserve()
    {
        string head = "\uFEFF# 使用中文和混合换行\r\n\tAPP_NAME='甲 # 乙'  # 保留 \n" +
            "ALL_PROXY=socks5://127.0.0.1:8900\rNO_PROXY=localhost,127.0.0.1\r\n" +
            "HTTP_PROXY_EXTRA=\"中文\" \n";
        string original = head + " export http_proxy \t= 'first'# 首处\nHTTP_PROXY=second  # 重复\r\n" +
            "https_proxy=\"third\"  # 备注\r# HTTPS_PROXY=inactive";
        string exact = head + " export HTTP_PROXY \t= " + A + " # 首处\n# 重复\r\n" +
            "HTTPS_PROXY=" + A + "  # 备注\r# HTTPS_PROXY=inactive";
        var f = new Fixture("preservation", original);
        EnvFile before = f.Open();
        Assert(before.Get("http_proxy") == "second" && before.Get("HTTPS_PROXY") == "third", "duplicate read");
        Assert(before.Get("app_name") == null && before.Get("HTTP_PROXY_EXTRA") == null, "unrelated keys excluded");
        Assert(before.Apply(A), "write with mixed syntax");
        f.Expect(exact);
        EnvFile after = f.Open();
        Assert(after.Get("HTTP_PROXY") == A && after.Get("HTTPS_PROXY") == A, "both proxy assignments");
        Assert(after.Get("all_proxy") == "socks5://127.0.0.1:8900" && after.Get("NO_PROXY") == "localhost,127.0.0.1", "other proxy keys");
        Assert(after.Matches(A), "duplicate consolidation is stable");
        after.Restore();
        f.Expect(original);
        string[] endings = { "\r", "\n", "\r\n" };
        for (int i = 0; i < endings.Length; i++)
        {
            string nl = endings[i];
            string initial = "# 中文 " + nl + "HTTP_PROXY=old" + nl + "FOO=bar";
            f = new Fixture("ending" + i, initial);
            f.Open().Apply(A);
            f.Expect("# 中文 " + nl + "HTTP_PROXY=" + A + nl + "FOO=bar" + nl + "HTTPS_PROXY=" + A + nl);
            f.Open().Restore();
            f.Expect(initial);
        }
    }
    private static void InvalidInput()
    {
        string[] bad = { "[section]", "broken", "A=foo\\", "A='missing", "A=\"quoted\" trailing",
            "A=\"first\nHTTP_PROXY=dummy\nlast\"", "A='quoted\\'embedded'", "A=\0B", "A=\u0060oops" };
        var f = new Fixture("invalid", "");
        foreach (string value in bad)
        {
            f.Write(value);
            Refuse(() => f.Open(), "unsupported syntax");
            f.Expect(value);
        }
        byte[] invalid = { 0xff, 0xfe, 0x41, 0x00 };
        File.WriteAllBytes(f.Env, invalid);
        Refuse(() => f.Open(), "invalid UTF-8");
        Assert(File.ReadAllBytes(f.Env).SequenceEqual(invalid), "invalid bytes preserved");
        f.Write("#" + new string('x', 2 * 1024 * 1024 + 65536));
        Refuse(() => f.Open(), "oversized input");
        f.Write("APP=keep");
        foreach (string url in new[] { "http://example.invalid:7892", "http://127.0.0.1:7892\r\nINJECT=1", "http://127.0.0.1:65536" })
            Refuse(() => f.Open().Apply(url), "invalid URL");
        f.Expect("APP=keep");
        Assert(f.Records().Length == 0, "invalid input did not create backup");
        var folder = new Fixture("directory", null);
        Directory.CreateDirectory(folder.Env);
        Refuse(() => folder.Open(), "file path is a directory");
    }
    private static void NoOp()
    {
        var plain = new Fixture("already", Pair(A, "\n"));
        Assert(!plain.Open().Apply(A) && plain.Records().Length == 0, "already configured");
        var f = new Fixture("no-op", "FOO=untouched\n");
        f.Open().Apply(A);
        string record = f.Records().Single();
        byte[] backup = File.ReadAllBytes(record);
        File.SetLastWriteTimeUtc(f.Env, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        DateTime stamp = File.GetLastWriteTimeUtc(f.Env);
        Assert(!f.Open().Apply(A), "no-op returns false");
        Assert(File.GetLastWriteTimeUtc(f.Env) == stamp, "no-op did not rewrite .env");
        Assert(f.Records().Single() == record && File.ReadAllBytes(record).SequenceEqual(backup), "no-op retained backup");
        f.Open().Restore();
        f.Expect("FOO=untouched\n");
    }
    private static void Concurrency()
    {
        var f = new Fixture("race", null);
        EnvFile absent = f.Open();
        f.Write("APP=new\n");
        Refuse(() => absent.Apply(A), "created after detection");
        f.Expect("APP=new\n");
        EnvFile older = f.Open();
        File.Delete(f.Env);
        Refuse(() => older.Apply(A), "deleted after detection");
        f.Expect(null);
        f.Write("APP=start\n");
        EnvFile reader = f.Open();
        f.Open().Apply(A);
        Refuse(() => reader.Apply(B), "stale second writer");
        f.Expect("APP=start\n" + Pair(A, "\n"));
        string record = f.Records().Single();
        byte[] backup = File.ReadAllBytes(record);
        EnvFile edited = f.Open();
        string external = "APP=changed\n" + Pair(A, "\n");
        f.Write(external);
        Refuse(() => edited.Apply(A), "stale no-op");
        Refuse(() => edited.Restore(), "stale restore");
        Assert(!f.Open().CanRestore, "unrelated edit disabled restore");
        Refuse(() => f.Open().Restore(), "restore after unrelated edit");
        f.Expect(external);
        Assert(File.ReadAllBytes(record).SequenceEqual(backup), "stale write retained backup");
    }
    private static void BackupChecks()
    {
        var f = new Fixture("backups", "APP=原文\n");
        f.Open().Apply(A);
        string first = f.Records().Single();
        byte[] firstBytes = File.ReadAllBytes(first);
        f.Open().Apply(B);
        Assert(File.ReadAllBytes(first).SequenceEqual(firstBytes), "port change retained previous backup");
        f.Open().Apply(A);
        Assert(f.Records().Length == 3, "three undo records for A/B/A");
        Assert(File.ReadAllBytes(first).SequenceEqual(firstBytes), "repeated target retained earliest backup");
        f.Open().Restore();
        f.Expect("APP=原文\n" + Pair(B, "\n"));
        f.Open().Restore();
        f.Expect("APP=原文\n" + Pair(A, "\n"));
        Assert(f.Records().Single() == first, "history consumed newest records only");
        var other = new Fixture("other", "APP=原文\n" + Pair(A, "\n"));
        var second = new EnvFile(other.Home, f.Undo);
        Assert(!second.CanRestore, "same contents in a different home");
        Refuse(() => second.Restore(), "cross-home restore");
        byte[] corrupt = (byte[])firstBytes.Clone();
        corrupt[corrupt.Length / 2] ^= 1;
        File.WriteAllBytes(first, corrupt);
        bool rejected = false;
        try { f.Open().Restore(); }
        catch (CryptographicException) { rejected = true; }
        catch (Guidance) { rejected = true; }
        Assert(rejected, "DPAPI rejected altered backup");
        f.Expect("APP=原文\n" + Pair(A, "\n"));
        File.WriteAllBytes(first, firstBytes);
        f.Open().Restore();
        f.Expect("APP=原文\n");
    }
    private static void StorageFailures()
    {
        const string original = "APP=unchanged\n";
        var f = new Fixture("backup-blocked", original);
        File.WriteAllText(f.Undo, "do not replace");
        RefuseIo(() => f.Open().Apply(A), "blocked undo directory");
        f.Expect(original);
        Assert(File.ReadAllText(f.Undo) == "do not replace", "preserved blocking file");
        f = new Fixture("locked", original);
        EnvFile snapshot = f.Open();
        using (File.Open(f.Env, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            RefuseIo(() => snapshot.Apply(A), "locked .env");
        }
        f.Expect(original);
        Assert(f.Records().Length == 0, "failed write discarded pending undo");
        Assert(f.Open().Apply(A), "retry after unlock");
        using (File.Open(f.Env, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            RefuseIo(() => f.Open().Restore(), "locked restore");
        }
        f.Expect(original + Pair(A, "\n"));
        Assert(f.Open().CanRestore, "failed restore did not consume backup");
        f.Open().Restore();
        f.Expect(original);
    }
    public static int Main(string[] args)
    {
        try
        {
            root = Path.Combine(Workspace(), "test-runs", "env-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            Console.WriteLine("Isolated test directory: " + root);
            CreateAndUndo();
            Preserve();
            InvalidInput();
            NoOp();
            Concurrency();
            BackupChecks();
            StorageFailures();
            Assert(!Directory.EnumerateFiles(root, "*.tmp", SearchOption.AllDirectories).Any(), "no stray temporary files");
            Console.WriteLine("PASS: {0} checks", passed);
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("FAIL after {0} checks: {1}", passed, error);
            return 1;
        }
    }
}
