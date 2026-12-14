using System;
using System.IO;
using System.Windows.Forms;
using WinPreflight;

internal class Tests {
    static void Verify(bool ok, string name) {
        if (!ok) throw new Exception(name);
        Console.WriteLine("PASS: " + name);
    }
    static T Find<T>(Control root, string prefix) where T : Control {
        if (root is T && root.Text.StartsWith(prefix)) return (T)root;
        foreach (Control child in root.Controls) {
            T result = Find<T>(child,prefix);
            if (result != null) return result;
        }
        return null;
    }
    [STAThread] static int Main() {
        string dir = Directory.CreateDirectory(Path.Combine(Environment.CurrentDirectory, "预检 样本-" + Guid.NewGuid().ToString("N"))).FullName;
        Verify(Checks.Temp(dir).Level == State.Observed && Directory.GetFiles(dir).Length == 0, "temporary round trip and cleanup");
        Item missing = Checks.Temp(Path.Combine(dir,"missing"));
        Verify(missing.Level == State.Error && missing.Detail.Contains("找不到路径"), "missing temp path");
        Verify(Checks.Space(512UL*1024*1024-1).Level == State.Warning && Checks.Space(512UL*1024*1024).Level == State.Observed, "space boundary");
        var inaccessible = Checks.Probe("event log", () => { throw new UnauthorizedAccessException("PRIVATE_MARKER"); });
        Verify(inaccessible.Level == State.Unknown && !inaccessible.Detail.Contains("PRIVATE_MARKER"), "unavailable check and redaction");
        Verify(!Checks.Local(@"\\server\share\folder"), "UNC excluded");
        var r = new Result();
        r.Items.Add(Checks.Space(900000000)); Verify(r.ExitCode == 0, "observations only");
        r.Items.Add(inaccessible); Verify(r.ExitCode == 1, "unknown not passing");
        r.Items.Add(missing); Verify(r.ExitCode == 2, "errors take priority");
        var report = Path.Combine(dir, "报告 1.txt");
        Program.WriteNew(report, r);
        bool refused = false;
        try { Program.WriteNew(report, new Result()); } catch (IOException) { refused = true; }
        Verify(refused && File.ReadAllText(report).TrimEnd() == r.Text, "report does not overwrite");
        var originalTmp = Environment.GetEnvironmentVariable("TMP");
        var originalTemp = Environment.GetEnvironmentVariable("TEMP");
        Environment.SetEnvironmentVariable("TMP",dir); Environment.SetEnvironmentVariable("TEMP",dir);
        var baseline = Path.Combine(dir,"sample.txt");
        const string fixture = "Windows 环境检查   /   1.0     2025-01-01 12:00:00 +00:00\n" +
            "【已检查】系统信息\nWindows 版本号 19045   /   64 位系统   /   检查器 CLR 4.0.0\n" +
            "【异常】临时文件读写与清理（请求关闭时自动删除）\n创建测试文件失败（0x80070005）。\n" +
            "【已检查】临时目录所在卷\n512 MB 是提醒线。\n";
        File.WriteAllText(baseline,fixture);
        var reference = Snapshot.Read(baseline);
        Verify(reference.TempError && reference.TempTest == "创建失败 0x80070005", "read synthetic 1.0 baseline");
        Verify(reference.Compare(reference).Contains("两次均异常"), "two errors are not a pass");
        var utf = Path.Combine(dir,"UTF16.txt");
        File.WriteAllText(utf,fixture.Replace("1.0 ","1.1 "),System.Text.Encoding.Unicode);
        Verify(Snapshot.Read(utf).TempError,"UTF16LE 1.1");
        File.WriteAllText(utf,fixture,System.Text.Encoding.BigEndianUnicode);
        Verify(Snapshot.Read(utf).TempError,"UTF16BE 1.0");
        Verify(Checks.TimedLog(() => { throw new UnauthorizedAccessException(); },2000).Level == State.Unknown,"restricted event log");
        var blocker = new System.Threading.Tasks.TaskCompletionSource<Item>();
        var timed = Checks.TimedLog(() => blocker.Task.Result, 20);
        blocker.SetResult(inaccessible);
        Verify(timed.Level == State.Unknown && timed.Detail.Contains("超时"),"event log timeout");
        var local = Checks.Run(baseline);
        Verify(local.Comparison.Contains("这次未复现") && !local.Comparison.Contains("两次均异常"), "different local temp result");
        var brief = Path.Combine(dir,"参考.txt");
        Program.WriteNew(brief,local,true);
        var data = File.ReadAllText(brief);
        Verify(Snapshot.Read(brief).TempTest == "读写完成" && !data.Contains("Windows 应用日志") && !data.Contains("0x80070005") && !data.Contains("【对比】"),"minimal export strips comparison and events");
        var saved = Path.Combine(dir, "保存.txt");
        Program.WriteNew(saved, local);
        local.CompareTo(saved);
        Verify(local.Comparison.Contains("读写完成 → 读写完成") && !local.Comparison.Contains("0x80070005"), "1.2 ignores embedded old comparison");
        local.CompareTo(null);
        Verify(local.Comparison.Contains("仅检查本机"),"standalone mode");
        var failed = new Result();
        failed.Items.Add(local.Items[0]); failed.Items.Add(missing); failed.Items.Add(Checks.Space(0));
        failed.CompareTo(baseline);
        Verify(failed.Comparison.Contains("0x80070003（不同）") && failed.Comparison.Contains("低于 512 MB（不同）"), "different failure codes and space warning");
        var unknown = new Result();
        unknown.Items.Add(local.Items[0]); unknown.Items.Add(new Item(State.Unknown,"临时目录","未检查"));
        unknown.CompareTo(saved);
        Verify(unknown.Comparison.Contains("无法比较") && unknown.ExitCode == 1, "unknown is not equal");
        string bad = Path.Combine(dir,"无效.txt");
        local.CompareTo(bad);
        Verify(local.Comparison.Contains("未对比") && !local.Comparison.Contains("读写完成"), "missing baseline leaves no stale result");
        File.WriteAllText(bad,"PRIVATE_MARKER");
        local.CompareTo(bad);
        Verify(local.Comparison.Contains("未对比") && !local.Text.Contains("PRIVATE_MARKER"), "bad input hidden");
        File.WriteAllText(bad, File.ReadAllText(saved) + "\n【已检查】系统信息\nPRIVATE_MARKER");
        local.CompareTo(bad);
        Verify(local.Comparison.Contains("未对比"), "duplicate fields rejected");
        File.WriteAllText(bad, File.ReadAllText(saved) + new string('x',66000));
        local.CompareTo(bad);
        Verify(local.Comparison.Contains("未对比"), "oversized reference rejected");
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using (var win = new Window()) using (var tick = new Timer()) {
            win.ShowInTaskbar = false; win.Opacity = 0;
            var deadline = DateTime.UtcNow.AddSeconds(12);
            int cycles = 0;
            tick.Interval = 100;
            tick.Tick += delegate {
                if (DateTime.UtcNow > deadline) { win.Close(); return; }
                var save = Find<Button>(win,"保存"); var again = Find<Button>(win,"重新");
                var body = Find<RichTextBox>(win,"Windows 环境检查");
                if (save == null || !save.Enabled || again == null || !again.Enabled || body == null || !body.Text.Contains("范围之外")) return;
                var select = Find<Button>(win,"选择参考");
                var export = Find<Button>(win,"导出参考");
                if (select == null || !select.Enabled || export == null || !export.Enabled || !body.Text.Contains("仅检查本机")) return;
                if (body.Text.Contains(dir) || body.Text.Contains(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "\\")) { win.Close(); return; }
                cycles++;
                if (cycles == 1) { win.Size = win.MinimumSize; again.PerformClick(); } else win.Close();
            };
            tick.Start(); Application.Run(win); tick.Stop();
            Verify(cycles == 2, "GUI initialization, report privacy, recheck and close");
        }
        Environment.SetEnvironmentVariable("TMP",originalTmp); Environment.SetEnvironmentVariable("TEMP",originalTemp);
        return 0;
    }
}
