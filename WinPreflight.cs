// Offline Windows environment observations. Build with the .NET Framework compiler.
using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle("Windows 环境检查 · 离线版")]
[assembly: System.Reflection.AssemblyVersion("1.2.0.0")]

namespace WinPreflight {
    internal enum State { Observed, Warning, Error, Unknown }

    internal sealed class Item {
        public readonly State Level;
        public readonly string Name, Detail;
        public Item(State level, string name, string detail) {
            Level = level; Name = name; Detail = detail;
        }
        public override string ToString() {
            string[] labels = { "已检查", "注意", "异常", "未确认" };
            return "【" + labels[(int)Level] + "】" + Name + Environment.NewLine + Detail;
        }
    }

    internal sealed class Result {
        public readonly List<Item> Items = new List<Item>();
        readonly DateTime when = DateTime.Now;
        string Header { get { return "Windows 环境检查   /   1.2     " + when.ToString("yyyy-MM-dd HH:mm:ss zzz", System.Globalization.CultureInfo.InvariantCulture); } }
        internal string ReferenceText {
            get {
                var text = new StringBuilder().AppendLine(Header).AppendLine("仅供对比：不含应用日志和旧参考记录。不是通过标准。");
                foreach (var x in Items) {
                    if (x.Name == "系统信息" || x.Name == "临时目录" || x.Name == "临时目录所在卷" || x.Name.StartsWith("临时文件读写与清理"))
                        text.AppendLine().AppendLine(x.ToString());
                }
                string record = text.ToString();
                Snapshot.Parse(record);
                return record;
            }
        }
        public string Comparison { get; private set; }
        public void CompareTo(string file) {
            Comparison = null;
            if (file == null) {
                Comparison = "【仅检查本机】需要对比时，点“选择参考”打开另一台电脑的检查报告。";
                return;
            }
            try {
                var original = Snapshot.Read(file);
                Comparison = original.Compare(Snapshot.Parse(ReferenceText));
            } catch (FileNotFoundException) {
                Comparison = "【未对比】未找到参考报告。请点“选择参考”重新选择。";
            } catch (Exception) {
                Comparison = "【未对比】报告不完整、格式不符或无法读取。请选择本地的原始文本报告。";
            }
        }
        public int Count(State level) { return Items.FindAll(x => x.Level == level).Count; }
        public int ExitCode {
            get { return Count(State.Error) > 0 ? 2 : Count(State.Warning) + Count(State.Unknown) > 0 ? 1 : 0; }
        }
        public string Summary {
            get { return string.Format("异常 {0}    注意 {1}    未确认 {2}    已检查 {3}", Count(State.Error),
                Count(State.Warning), Count(State.Unknown), Count(State.Observed)); }
        }
        public string Text {
            get {
                var text = new StringBuilder();
                text.AppendLine(Header);
                text.AppendLine(Summary);
                text.AppendLine(ExitCode == 2 ? "当前检查发现异常，请先保存报告交 IT 核实。" :
                    ExitCode == 1 ? "存在提醒或未确认项目，请先核实。" : "本次检查未见异常。尚未验证应用启动、运行库或业务结果。");
                if (Comparison != null) text.AppendLine().AppendLine(Comparison);
                text.AppendLine();
                foreach (var item in Items) text.AppendLine(item.ToString()).AppendLine();
                text.AppendLine("【范围之外】应用自身的运行库和业务结果未验证");
                text.AppendLine("本检查不启动其他软件、不加载第三方 DLL，不判断任何文件处理任务是否完成。");
                text.AppendLine("即使当前没有异常，也不能排除之前的短暂故障。遇到“找不到指定的模块”时，目标 DLL 或它的依赖项都可能缺失。");
                text.Append("如有弹窗，请记录发生时间、操作步骤和原文，交给 IT 或软件维护人员。不要自行下载散装 DLL 或更改安全策略。");
                return text.ToString();
            }
        }
    }

    internal static class Checks {
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        static extern bool GetDiskFreeSpaceEx(string path, out ulong free, out ulong total, out ulong available);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode)]
        static extern uint GetDriveType(string root);

        static string Code(Exception ex) { return "0x" + ex.HResult.ToString("X8"); }
        internal static Item Probe(string name, Func<Item> check) {
            try { return check(); }
            catch (Exception ex) { return new Item(State.Unknown, name, "本项无法检查（" + Code(ex) + "），不能据此判断正常。请交 IT 核实。"); }
        }
        static Item SystemInfo() {
            using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion")) {
                var build = key == null ? null : key.GetValue("CurrentBuildNumber") as string;
                int number;
                if (!int.TryParse(build, out number)) return new Item(State.Unknown, "系统信息", "未能读取 Windows 内部版本号。");
                return new Item(State.Observed, "系统信息", "Windows 版本号 " + number + "   /   " +
                    (Environment.Is64BitOperatingSystem ? "64 位系统" : "32 位系统") + "   /   检查器 CLR " + Environment.Version);
            }
        }
        internal static Item Space(ulong bytes) {
            bool low = bytes < 512UL * 1024 * 1024;
            return new Item(low ? State.Warning : State.Observed, "临时目录所在卷", string.Format("当前可用 {0:0.0} MB。", bytes/1048576.0) +
                (low ? "低于 512 MB 提醒线，请联系 IT 核实可用空间。" : "512 MB 是提醒线，不是应用所需空间。"));
        }
        static Item Disk(string folder) {
            ulong free, total, available;
            if (!GetDiskFreeSpaceEx(folder, out free, out total, out available))
                return new Item(State.Unknown, "临时目录所在卷", "无法获取可用空间，Windows 错误码 " + Marshal.GetLastWin32Error() + "。");
            return Space(free);
        }
        internal static Item Temp(string folder) {
            const string label = "临时文件读写与清理（请求关闭时自动删除）";
            string step = "创建";
            try {
                string path = Path.Combine(folder, "WinPreflight-" + Guid.NewGuid().ToString("N") + ".tmp");
                byte[] data = Guid.NewGuid().ToByteArray();
                using (var f = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.DeleteOnClose)) {
                    step = "写入";
                    f.Write(data, 0, data.Length);
                    f.Flush(true);
                    step = "读回";
                    f.Position = 0;
                    foreach (byte b in data) if (f.ReadByte() != b) throw new InvalidDataException();
                    step = "关闭";
                }
                if (File.Exists(path)) return new Item(State.Warning, label, "读写正常，但未确认系统已清理测试文件。");
                return new Item(State.Observed, label, "随机 16 字节写入和读回一致，关闭后未发现测试文件。仅代表当前用户此刻的普通文件读写能力。");
            } catch (Exception e) {
                string why;
                switch (Code(e)) {
                    case "0x80070005": why = "访问被拒绝。创建时同时请求了读、写和自动删除，无法区分是哪项权限受限。请 IT 核实，不代表所有程序都不能写入。"; break;
                    case "0x80070003": why = "找不到路径。请 IT 核实本机为当前用户配置的临时目录是否存在。"; break;
                    case "0x80070070": case "0x80070027": why = "卷或个人配额已满。请 IT 核对存储空间。"; break;
                    case "0x800700CE": why = "测试路径过长。请 IT 核实系统路径配置。"; break;
                    default: why = "请将此错误码提供给 IT 核查。"; break;
                }
                return new Item(State.Error, label, step + "测试文件失败（" + Code(e) + "）。" + why);
            }
        }
        internal static Item History() {
            const string label = "Windows 应用日志 · 最近 24 小时";
            const string query = "*[System[TimeCreated[timediff(@SystemTime) <= 86400000] and " +
                "((Provider[@Name='SideBySide'] and (Level=1 or Level=2)) or " +
                "(Provider[@Name='Application Error'] and EventID=1000) or " +
                "(Provider[@Name='.NET Runtime'] and EventID=1026))]]";
            var q = new EventLogQuery("Application", PathType.LogName, query) { ReverseDirection = true };
            var matches = new List<string>();
            using (var reader = new EventLogReader(q)) {
                while (matches.Count < 3) {
                    using (var ev = reader.ReadEvent()) {
                        if (ev == null) break;
                        matches.Add((ev.TimeCreated.HasValue ? ev.TimeCreated.Value.ToLocalTime().ToString("MM-dd HH:mm:ss") : "时间未知") +
                            "   " + ev.ProviderName + " / " + ev.Id);
                    }
                }
            }
            if (matches.Count == 0) return new Item(State.Observed, label, "未查到所筛选的应用崩溃、.NET 或 SideBySide 事件。普通弹窗可能不留记录。");
            return new Item(State.Observed, label, "全机近期事件（最多 3 条），可能来自其他程序，不记为检查失败。请按时间核对。\r\n" + string.Join("\r\n", matches));
        }
        internal static bool Local(string path) {
            return !string.IsNullOrWhiteSpace(path) && path.Length >= 3 && path[1] == ':' && path[2] == '\\' &&
                GetDriveType(path.Substring(0,3)) == 3;
        }
        internal static string DefaultReference {
            get {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "参考环境.txt");
                return Local(path) && File.Exists(path) ? path : null;
            }
        }
        internal static Item TimedLog(Func<Item> read, int timeoutMs) {
            const string label = "Windows 应用日志";
            var task = Task.Run(() => Probe(label, read));
            return task.Wait(timeoutMs) ? task.Result : new Item(State.Unknown, label, "日志查询超时。本项未确认，其他检查结果仍可查看。");
        }
        internal static Result Run(string reference = null) {
            var r = new Result();
            r.Items.Add(Probe("系统信息", SystemInfo));
            try {
                string folder = Path.GetTempPath();
                if (!Local(folder)) r.Items.Add(new Item(State.Unknown, "临时目录", "无法确认是本地固定磁盘。已跳过读写和空间检查。"));
                else {
                    r.Items.Add(Temp(folder));
                    r.Items.Add(Probe("临时目录所在卷", () => Disk(folder)));
                }
            } catch (Exception e) { r.Items.Add(new Item(State.Unknown, "临时目录", "无法获取临时目录（" + Code(e) + "）。")); }
            r.Items.Add(TimedLog(History, 4000));
            r.CompareTo(reference ?? DefaultReference);
            return r;
        }
    }

    internal sealed class Window : Form {
        readonly Label heading = new Label();
        readonly RichTextBox body = new RichTextBox();
        readonly Button save = new Button(), again = new Button(), select = new Button(), export = new Button();
        string reference = Checks.DefaultReference;
        Result result;
        public Window() {
            Text = "Windows 环境检查 1.2  ·  离线对比";
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font(SystemFonts.MessageBoxFont.FontFamily, 10);
            BackColor = Color.White;
            var area = Screen.FromPoint(Cursor.Position).WorkingArea;
            ClientSize = new Size(Math.Min(800, Math.Max(480, area.Width-48)), Math.Min(650, Math.Max(320, area.Height-90)));
            MinimumSize = new Size(480, 320);
            heading.Dock = DockStyle.Top; heading.Height = 64;
            heading.Padding = new Padding(18,0,0,0); heading.TextAlign = ContentAlignment.MiddleLeft;
            heading.BackColor = Color.FromArgb(22,48,79); heading.ForeColor = Color.White;
            heading.Font = new Font(Font.FontFamily, 14, FontStyle.Bold);
            body.Dock = DockStyle.Fill; body.ReadOnly = true; body.DetectUrls = false;
            body.BorderStyle = BorderStyle.None; body.BackColor = Color.White;
            body.ForeColor = Color.FromArgb(36,54,74);
            var content = new Panel { Dock=DockStyle.Fill, Padding=new Padding(18,14,12,5) };
            content.Controls.Add(body);
            var bar = new FlowLayoutPanel { Dock=DockStyle.Bottom, FlowDirection=FlowDirection.RightToLeft,
                BackColor=Color.FromArgb(241,245,249), Padding=new Padding(8), AutoSize=true, WrapContents=true };
            save.Text = "保存报告…"; again.Text = "重新检查"; select.Text = "选择参考…"; export.Text = "导出参考…";
            foreach (var button in new[] {save, again, select, export}) {
                button.MinimumSize = new Size(102,36); button.AutoSize = true;
                bar.Controls.Add(button);
            }
            Controls.Add(content); Controls.Add(heading); Controls.Add(bar);
            Shown += (s,e) => RunChecks(); again.Click += (s,e) => RunChecks(); save.Click += (s,e) => Save(false);
            export.Click += (s,e) => Save(true);
            select.Click += (s,e) => {
                using (var d = new OpenFileDialog { Title="选择检查器 1.0–1.2 的本地报告", Filter="文本报告 (*.txt)|*.txt" }) {
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                    reference = d.FileName;
                    RunChecks();
                }
            };
        }
        internal void Display(Result r) {
            result = r;
            heading.Text = r.Summary;
            heading.BackColor = r.ExitCode == 2 ? Color.FromArgb(145,45,39) :
                r.ExitCode == 1 ? Color.FromArgb(130,77,11) : Color.FromArgb(22,48,79);
            body.Text = r.Text;
            body.Select(0,0); body.ScrollToCaret();
            save.Enabled = export.Enabled = true;
        }
        async void RunChecks() {
            save.Enabled = again.Enabled = select.Enabled = export.Enabled = false;
            heading.Text = "正在检查 Windows 环境…";
            body.Text = "仅检查本机，不会启动其他应用或更改系统配置。";
            try {
                var r = await Task.Run(() => Checks.Run(reference));
                if (!IsDisposed) Display(r);
            } catch (Exception ex) {
                if (!IsDisposed) { heading.Text = "检查未完成"; body.Text = "请将错误码交给 IT：0x" + ex.HResult.ToString("X8"); }
            } finally { if (!IsDisposed) again.Enabled = select.Enabled = true; }
        }
        void Save(bool referenceOnly) {
            string title = referenceOnly ? "仅导出三项参考数据（不含应用日志）" : "保存到本地新文件（不覆盖已有报告）";
            using (var d = new SaveFileDialog { Title=title, OverwritePrompt=false, Filter="文本报告 (*.txt)|*.txt", FileName=(referenceOnly ? "参考环境-" : "Windows检查-") + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt" }) {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try { Program.WriteNew(d.FileName, result, referenceOnly); }
                catch (Exception e) { MessageBox.Show(this, "未保存。请选择未使用的本地文件名（0x" + e.HResult.ToString("X8") + "）。", "保存报告"); }
            }
        }
    }

    internal static class Program {
        internal static void WriteNew(string path, Result result, bool referenceOnly = false) {
            path = Path.GetFullPath(path);
            if (!Checks.Local(path) || !path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) || path.IndexOf(':', 2)>=0)
                throw new ArgumentException();
            string content = referenceOnly ? result.ReferenceText : result.Text;
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var w = new StreamWriter(stream, new UTF8Encoding(true))) w.WriteLine(content);
        }
        [STAThread] static int Main(string[] args) {
            if (args.Length != 0) {
                bool brief = args[0] == "--export";
                if (args.Length != 2 || (!brief && args[0] != "--report")) return 3;
                try { var result = Checks.Run(); WriteNew(args[1], result, brief); return result.ExitCode; }
                catch { return 3; }
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new Window());
            return 0;
        }
    }
}
