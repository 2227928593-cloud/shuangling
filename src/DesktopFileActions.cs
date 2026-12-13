using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;

internal partial class DesktopActions
{
    private const long MaxReadableTextBytes = 2 * 1024 * 1024;
    private const int MaxReadSnippetChars = 4000;
    private const int MaxListEntries = 80;

    private static readonly HashSet<string> AllowedNoteExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md"
    };

    private static readonly Dictionary<string, string> OrganizeCategoryByExt = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        { ".png", "图片" }, { ".jpg", "图片" }, { ".jpeg", "图片" }, { ".gif", "图片" }, { ".webp", "图片" }, { ".bmp", "图片" }, { ".svg", "图片" },
        { ".pdf", "文档" }, { ".doc", "文档" }, { ".docx", "文档" }, { ".xls", "文档" }, { ".xlsx", "文档" }, { ".ppt", "文档" }, { ".pptx", "文档" }, { ".csv", "文档" },
        { ".txt", "代码与文本" }, { ".md", "代码与文本" }, { ".json", "代码与文本" }, { ".xml", "代码与文本" }, { ".yaml", "代码与文本" }, { ".yml", "代码与文本" },
        { ".cs", "代码与文本" }, { ".py", "代码与文本" }, { ".js", "代码与文本" }, { ".ts", "代码与文本" }, { ".html", "代码与文本" }, { ".css", "代码与文本" }, { ".log", "代码与文本" },
        { ".zip", "压缩包" }, { ".rar", "压缩包" }, { ".7z", "压缩包" }, { ".tar", "压缩包" }, { ".gz", "压缩包" },
        { ".exe", "安装包" }, { ".msi", "安装包" }, { ".msix", "安装包" },
        { ".mp4", "音视频" }, { ".mkv", "音视频" }, { ".mov", "音视频" }, { ".avi", "音视频" }, { ".mp3", "音视频" }, { ".wav", "音视频" }, { ".flac", "音视频" }
    };

    protected virtual string ResolveRootDirectory(string area)
    {
        string key = String.IsNullOrWhiteSpace(area) ? "desktop" : area.Trim().ToLowerInvariant();
        switch (key)
        {
            case "desktop":
            case "桌面":
                return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            case "documents":
            case "文档":
                return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            case "downloads":
            case "下载":
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            default:
                return null;
        }
    }

    private string ResolveSafePath(string area, string relativePath, out string error)
    {
        error = null;
        string root = ResolveRootDirectory(area);
        if (String.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            error = "不支持或不存在的目录区域：" + (area ?? "(空)") + "（仅支持 desktop/documents/downloads）。";
            return null;
        }

        string fullRoot = Path.GetFullPath(root);
        if (String.IsNullOrWhiteSpace(relativePath))
            return fullRoot;

        string cleanRel = relativePath.Trim().Replace('/', '\\').TrimStart('\\');
        string combined;
        try { combined = Path.GetFullPath(Path.Combine(fullRoot, cleanRel)); }
        catch (Exception)
        {
            error = "路径格式无效：" + relativePath;
            return null;
        }

        string rootWithSep = fullRoot.EndsWith("\\", StringComparison.Ordinal) ? fullRoot : fullRoot + "\\";
        if (!String.Equals(combined, fullRoot, StringComparison.OrdinalIgnoreCase) &&
            !combined.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
        {
            error = "安全策略拒绝越界路径：" + relativePath;
            return null;
        }
        return combined;
    }

    private static bool IsSensitiveFileName(string fileName)
    {
        string lower = (fileName ?? "").Trim().ToLowerInvariant();
        if (lower.Length == 0) return true;
        if (lower == ".env" || lower.StartsWith(".env.") || lower == "id_rsa" || lower == "id_ed25519") return true;
        if (lower.EndsWith(".key") || lower.EndsWith(".pem") || lower.EndsWith(".pfx") || lower.EndsWith(".p12")) return true;
        if (lower.Contains("secret") || lower.Contains("credential") || lower.Contains("password")) return true;
        return false;
    }

    protected virtual DesktopActionOutcome ExecuteListDesktopFiles(string area, string subdir)
    {
        string err;
        string dir = ResolveSafePath(area, subdir, out err);
        if (err != null) return new DesktopActionOutcome(false, err);
        if (!Directory.Exists(dir)) return new DesktopActionOutcome(false, "目标文件夹不存在。");

        try
        {
            var di = new DirectoryInfo(dir);
            var dirs = di.GetDirectories().Where(d => (d.Attributes & FileAttributes.Hidden) == 0).OrderBy(d => d.Name).ToArray();
            var files = di.GetFiles().Where(f => (f.Attributes & FileAttributes.Hidden) == 0).OrderByDescending(f => f.LastWriteTimeUtc).ToArray();

            var sb = new StringBuilder();
            sb.Append("目录「").Append(String.IsNullOrWhiteSpace(area) ? "desktop" : area.Trim())
              .Append(String.IsNullOrWhiteSpace(subdir) ? "" : "\\" + subdir.Trim())
              .Append("」共 ").Append(dirs.Length).Append(" 个文件夹、").Append(files.Length).AppendLine(" 个文件：");

            int shown = 0;
            foreach (var d in dirs)
            {
                if (shown >= MaxListEntries) break;
                sb.Append("  [文件夹] ").AppendLine(d.Name);
                shown++;
            }
            foreach (var f in files)
            {
                if (shown >= MaxListEntries) break;
                sb.Append("  [文件] ").Append(f.Name)
                  .Append(" (").Append(FormatFileSize(f.Length)).Append(", ")
                  .Append(f.LastWriteTime.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture)).AppendLine(")");
                shown++;
            }
            if (dirs.Length + files.Length > shown)
                sb.Append("  … 其余 ").Append(dirs.Length + files.Length - shown).AppendLine(" 项已省略");

            return new DesktopActionOutcome(true, sb.ToString().Trim());
        }
        catch (Exception error)
        {
            return new DesktopActionOutcome(false, "读取目录失败：" + error.Message);
        }
    }

    protected virtual DesktopActionOutcome ExecuteReadTextSnippet(string area, string relativePath)
    {
        if (String.IsNullOrWhiteSpace(relativePath))
            return new DesktopActionOutcome(false, "read_text_snippet 缺少相对文件路径 path。");

        string err;
        string fullPath = ResolveSafePath(area, relativePath, out err);
        if (err != null) return new DesktopActionOutcome(false, err);
        if (!File.Exists(fullPath)) return new DesktopActionOutcome(false, "文件不存在：" + relativePath);

        string fileName = Path.GetFileName(fullPath);
        if (IsSensitiveFileName(fileName))
            return new DesktopActionOutcome(false, "安全策略拒绝读取疑似密钥或凭证文件：" + fileName);

        try
        {
            var info = new FileInfo(fullPath);
            if (info.Length > MaxReadableTextBytes)
                return new DesktopActionOutcome(false, "文件体积超过 2 MB 上限，拒绝直接全文读取。");

            byte[] bytes = File.ReadAllBytes(fullPath);
            int checkLen = Math.Min(bytes.Length, 1024);
            for (int i = 0; i < checkLen; i++)
            {
                if (bytes[i] == 0)
                    return new DesktopActionOutcome(false, "检测到二进制文件，仅支持读取纯文本文件：" + fileName);
            }

            string text = Encoding.UTF8.GetString(bytes);
            bool truncated = text.Length > MaxReadSnippetChars;
            string body = truncated ? text.Substring(0, MaxReadSnippetChars) + "\n…（已截断，共 " + text.Length + " 字符）" : text;
            return new DesktopActionOutcome(true, "文件「" + fileName + "」内容：\n" + body);
        }
        catch (Exception error)
        {
            return new DesktopActionOutcome(false, "读取文件失败：" + error.Message);
        }
    }

    protected virtual DesktopActionOutcome ExecuteWriteTextNote(string area, string relativePath, string content, bool append)
    {
        if (String.IsNullOrWhiteSpace(relativePath))
            return new DesktopActionOutcome(false, "write_text_note 缺少文件名 path（仅支持 .txt / .md）。");

        string areaKey = String.IsNullOrWhiteSpace(area) ? "desktop" : area.Trim().ToLowerInvariant();
        if (areaKey != "desktop" && areaKey != "桌面" && areaKey != "documents" && areaKey != "文档")
            return new DesktopActionOutcome(false, "write_text_note 仅允许写入 desktop 或 documents 目录。");

        string err;
        string fullPath = ResolveSafePath(areaKey, relativePath, out err);
        if (err != null) return new DesktopActionOutcome(false, err);

        string ext = Path.GetExtension(fullPath);
        if (!AllowedNoteExtensions.Contains(ext))
            return new DesktopActionOutcome(false, "安全限制：仅允许创建或追加 .txt / .md 笔记文件。");

        string body = content ?? "";
        if (body.Length > 20000)
            return new DesktopActionOutcome(false, "单次写入笔记内容超过 20000 字符上限。");

        try
        {
            string parent = Path.GetDirectoryName(fullPath);
            if (!String.IsNullOrEmpty(parent) && !Directory.Exists(parent))
                Directory.CreateDirectory(parent);

            var utf8 = new UTF8Encoding(false);
            bool extending = append && File.Exists(fullPath);
            long offset = extending ? new FileInfo(fullPath).Length : 0;
            byte[] expected = utf8.GetBytes(extending ? Environment.NewLine + body : body);
            using (var file = new FileStream(fullPath, extending ? FileMode.Open : FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                if (file.Length != offset) return new DesktopActionOutcome(false, "笔记已变化，未追加。");
                file.Position = offset;
                file.Write(expected, 0, expected.Length);
                file.Flush();
                file.Position = offset;
                using (var reader = new BinaryReader(file))
                    if (file.Length != offset + expected.Length || !reader.ReadBytes(expected.Length).SequenceEqual(expected))
                        return new DesktopActionOutcome(false, "笔记写入后校验不一致。", reason: "unknown");
            }

            return new DesktopActionOutcome(true, (append ? "已追加到笔记：" : "已保存笔记：") + Path.GetFileName(fullPath) + "（" + body.Length + " 字符）。");
        }
        catch (Exception error)
        {
            return new DesktopActionOutcome(false, "写入笔记失败：" + error.Message);
        }
    }

    protected virtual DesktopActionOutcome ExecuteOrganizeFiles(string area, bool dryRun, CancellationToken cancel)
    {
        string err;
        string dir = ResolveSafePath(area, "", out err);
        if (err != null) return new DesktopActionOutcome(false, err);
        if (!Directory.Exists(dir)) return new DesktopActionOutcome(false, "目标目录不存在。");

        try
        {
            var files = new DirectoryInfo(dir).GetFiles()
                .Where(f => (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0)
                .ToArray();

            var plan = new List<Tuple<FileInfo, string>>();
            foreach (var f in files)
            {
                string ext = f.Extension ?? "";
                if (ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase) || ext.Equals(".url", StringComparison.OrdinalIgnoreCase) ||
                    ext.Equals(".ini", StringComparison.OrdinalIgnoreCase))
                    continue;

                string category;
                if (OrganizeCategoryByExt.TryGetValue(ext, out category))
                    plan.Add(Tuple.Create(f, category));
            }

            if (plan.Count == 0)
                return new DesktopActionOutcome(true, "当前目录顶层没有需要按类型归类的散落文件（已自动跳过快捷方式与系统文件）。");

            var counts = new Dictionary<string, int>();
            int moved = 0;
            foreach (var item in plan)
            {
                string category = item.Item2;
                int c;
                counts.TryGetValue(category, out c);
                counts[category] = c + 1;

                cancel.ThrowIfCancellationRequested();
                if (dryRun) continue;

                string targetDir = Path.Combine(dir, category);
                if (!Directory.Exists(targetDir)) Directory.CreateDirectory(targetDir);
                string targetPath = UniqueDestination(targetDir, item.Item1.Name);
                cancel.ThrowIfCancellationRequested();
                File.Move(item.Item1.FullName, targetPath);
                if (!File.Exists(targetPath) || File.Exists(item.Item1.FullName))
                    return new DesktopActionOutcome(false, "无法核实文件移动结果，请检查目录。", reason: "unknown");
                moved++;
            }

            string breakdown = String.Join("、", counts.Select(kv => kv.Key + " " + kv.Value + " 个"));
            return new DesktopActionOutcome(true, dryRun
                ? "整理预览（未实际移动）：共 " + plan.Count + " 个文件可归类（" + breakdown + "），快捷方式已保留。"
                : "已完成文件归类整理：共移动 " + moved + " 个文件（" + breakdown + "），快捷方式均已保留。");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error)
        {
            return new DesktopActionOutcome(false, "整理文件失败：" + error.Message);
        }
    }

    private static string UniqueDestination(string targetDir, string fileName)
    {
        string candidate = Path.Combine(targetDir, fileName);
        if (!File.Exists(candidate)) return candidate;
        string stem = Path.GetFileNameWithoutExtension(fileName);
        string ext = Path.GetExtension(fileName);
        for (int i = 1; i <= 999; i++)
        {
            string next = Path.Combine(targetDir, stem + " (" + i + ")" + ext);
            if (!File.Exists(next)) return next;
        }
        return Path.Combine(targetDir, stem + "_" + Guid.NewGuid().ToString("N").Substring(0, 6) + ext);
    }

    private static string FormatFileSize(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " KB";
        return (bytes / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
    }

    protected virtual DesktopActionOutcome ExecuteSaveScreenshot(string area, string label)
    {
        string areaKey = String.IsNullOrWhiteSpace(area) ? "desktop" : area.Trim().ToLowerInvariant();
        if (areaKey != "desktop" && areaKey != "桌面" && areaKey != "documents" && areaKey != "文档")
            return new DesktopActionOutcome(false, "save_screenshot 仅允许保存到 desktop 或 documents 目录下的「霜铃截图」文件夹。");

        string err;
        string folder = ResolveSafePath(areaKey, "霜铃截图", out err);
        if (err != null) return new DesktopActionOutcome(false, err);

        try
        {
            if (!Directory.Exists(folder)) Directory.CreateDirectory(folder);
            string safeLabel = new string((label ?? "").Trim().Where(ch => Char.IsLetterOrDigit(ch) || ch == '-' || ch == '_').Take(24).ToArray());
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            string fileName = (safeLabel.Length > 0 ? safeLabel + "_" : "shot_") + stamp + ".png";
            string filePath = UniqueDestination(folder, fileName);

            Rectangle bounds = Screen.PrimaryScreen != null ? Screen.PrimaryScreen.Bounds : new Rectangle(0, 0, 1280, 720);
            using (var bmp = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
                }
                bmp.Save(filePath, ImageFormat.Png);
            }
            using (var saved = Image.FromFile(filePath))
                if (saved.Width != bounds.Width || saved.Height != bounds.Height || saved.RawFormat.Guid != ImageFormat.Png.Guid)
                    return new DesktopActionOutcome(false, "截图保存后无法核实图像。", reason: "unknown");
            return new DesktopActionOutcome(true, "已保存高清截图（" + bounds.Width + "x" + bounds.Height + "）：" + filePath);
        }
        catch (Exception error)
        {
            return new DesktopActionOutcome(false, "保存截图失败：" + error.Message);
        }
    }
}
