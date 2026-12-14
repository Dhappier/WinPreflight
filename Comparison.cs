using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace WinPreflight {
    // Only carry typed values across machines, never arbitrary text from a report.
    internal sealed class Snapshot {
        internal string SystemBuild, TempTest, DiskBand, Time;
        internal bool TempError;

        static Match Single(string text, string pattern) {
            var hits = Regex.Matches(text, pattern, RegexOptions.Multiline, TimeSpan.FromMilliseconds(250));
            if (hits.Count > 1) throw new InvalidDataException();
            return hits.Count == 1 ? hits[0] : Match.Empty;
        }

        internal static Snapshot Parse(string text) {
            text = text.Replace("\r\n", "\n");
            var header = Single(text, @"^Windows 环境检查 +/ +1\.[012] +([0-9:+\- ]{26})$");
            DateTimeOffset when;
            const string fmt = "yyyy-MM-dd HH:mm:ss zzz";
            if (!header.Success || header.Index != 0 || !DateTimeOffset.TryParseExact(header.Groups[1].Value, fmt,
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out when)) throw new InvalidDataException();
            var s = new Snapshot { Time = when.ToString(fmt, CultureInfo.InvariantCulture) };
            var sys = Single(text, @"^【(已检查|未确认)】系统信息\n([^\n]+)$");
            var tmp = Single(text, @"^【(已检查|异常|注意|未确认)】临时文件读写与清理（请求关闭时自动删除）\n([^\n]+)$");
            var disk = Single(text, @"^【(已检查|注意|未确认)】临时目录所在卷\n([^\n]+)$");
            var skipped = Single(text, @"^【未确认】临时目录\n[^\n]+$");
            if (!sys.Success || (skipped.Success ? (tmp.Success || disk.Success) : (!tmp.Success || !disk.Success)))
                throw new InvalidDataException();
            if (sys.Groups[1].Value == "已检查") {
                var m = Regex.Match(sys.Groups[2].Value, @"^Windows 版本号 ([0-9]{1,8}) +/ +(32|64) 位系统 +/ +检查器 CLR [0-9.]{1,30}$");
                if (!m.Success) throw new InvalidDataException();
                s.SystemBuild = m.Groups[1].Value + " / " + m.Groups[2].Value + " 位";
            }
            if (skipped.Success) return s;
            string detail = tmp.Groups[2].Value;
            switch (tmp.Groups[1].Value) {
                case "已检查":
                    if (!detail.StartsWith("随机 16 字节写入和读回一致，关闭后未发现测试文件。")) throw new InvalidDataException();
                    s.TempTest = "读写完成"; break;
                case "异常":
                    var failure = Regex.Match(detail, @"^(创建|写入|读回|关闭)测试文件失败（(0x[0-9A-F]{8})）。");
                    if (!failure.Success) throw new InvalidDataException();
                    s.TempError = true;
                    s.TempTest = failure.Groups[1].Value + "失败 " + failure.Groups[2].Value;
                    break;
                case "注意": s.TempTest = "清理未确认"; break;
            }
            string status = disk.Groups[1].Value;
            if (status != "未确认") {
                bool low = status == "注意";
                if (!disk.Groups[2].Value.Contains(low ? "低于 512 MB 提醒线" : "512 MB 是提醒线")) throw new InvalidDataException();
                s.DiskBand = low ? "低于 512 MB" : "至少 512 MB";
            }
            return s;
        }

        internal static Snapshot Read(string path) {
            path = Path.GetFullPath(path);
            if (!Checks.Local(path) || path.IndexOf(':', 2) >= 0 || !path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) ||
                (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException();
            using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) {
                if (f.Length > 65536) throw new InvalidDataException();
                var bytes = new byte[(int)f.Length];
                int pos = 0;
                while (pos < bytes.Length) {
                    int count = f.Read(bytes, pos, bytes.Length - pos);
                    if (count == 0) throw new EndOfStreamException();
                    pos += count;
                }
                Encoding encoding = new UTF8Encoding(false, true);
                if (bytes.Length >= 2 && bytes[0] == 0xff && bytes[1] == 0xfe) encoding = new UnicodeEncoding(false, true, true);
                if (bytes.Length >= 2 && bytes[0] == 0xfe && bytes[1] == 0xff) encoding = new UnicodeEncoding(true, true, true);
                return Parse(encoding.GetString(bytes).TrimStart('\uFEFF'));
            }
        }

        static string Row(string key, string reference, string current, bool bothFailed) {
            string label = reference == null || current == null ? "无法比较" : reference != current ? "不同" :
                bothFailed ? "两次均异常" : "相同";
            return key + "：" + (reference ?? "未确认") + " → " + (current ?? "未确认") + "（" + label + "）";
        }

        internal string Compare(Snapshot current) {
            var output = new StringBuilder();
            output.AppendLine("【对比】参考记录 → 当前电脑    参考时间：" + Time);
            output.AppendLine(Row("临时文件", TempTest, current.TempTest, TempError && current.TempError));
            output.AppendLine(Row("系统版本", SystemBuild, current.SystemBuild, false));
            output.AppendLine(Row("可用空间", DiskBand, current.DiskBand, false));
            if (TempError && current.TempError) output.Append("两次临时文件测试都失败，请 IT 核对错误码和权限。不能据此认定原因相同。");
            else if (current.TempError) output.Append("当前电脑临时文件测试失败，请将本报告交 IT 核查。");
            else if (TempError && current.TempTest == "读写完成") output.Append("这次未复现参考记录中的临时文件错误，不代表应用运行库已验证。");
            else output.Append("比较仅涵盖上述项目，不判断加密策略是否相同或应用是否可用。");
            return output.ToString();
        }
    }
}
