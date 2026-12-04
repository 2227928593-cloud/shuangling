using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

internal sealed class LaunchPresets
{
    public const string OpenUrl = "open_url", OpenApp = "open_app";
    public const string UrlIntent = "打开网页", AppIntent = "打开应用";
    private const string RefreshMessage = "启动预设或目标已变化，或者配置不可读，请重新预览。";
    private static readonly Regex DeviceName = new Regex(
        @"\A(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[1-9¹²³]|LPT[1-9¹²³])(?:\.|\z)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private readonly string path;
    private readonly Func<Func<ToolResult>, Task<ToolResult>> dispatch;
    private readonly Action<ProcessStartInfo> start;
    private readonly Func<string, DriveType> driveType;
    private readonly Func<string, FileAttributes> attributes;

    public LaunchPresets(string directory, Func<Func<ToolResult>, Task<ToolResult>> dispatch,
        Action<ProcessStartInfo> start = null, Func<string, DriveType> driveType = null,
        Func<string, FileAttributes> attributes = null)
    {
        path = Path.Combine(directory, "launch-presets.json");
        this.dispatch = dispatch;
        this.start = start ?? StartProcess;
        this.driveType = driveType ?? (root => new DriveInfo(root).DriveType);
        this.attributes = attributes ?? File.GetAttributes;
    }

    public sealed class Preset
    {
        public readonly string Tool, Id, Name, Target, Host;

        public Preset(string tool, string id, string name, string target, string host)
        {
            Tool = tool;
            Id = id;
            Name = name;
            Target = target;
            Host = host;
        }

        public AgentToolCall Preview(string version)
        {
            return new AgentToolCall(Tool, new Dictionary<string, object> {
                { "id", Id }, { "name", Name }, { "target", Target }, { "host", Host }, { "version", version }
            });
        }
    }

    public sealed class Catalog
    {
        public readonly string Version;
        public readonly Preset[] Entries;
        public readonly string[] Notices;

        public Catalog(string version, Preset[] entries, string[] notices)
        {
            Version = version;
            Entries = entries;
            Notices = notices;
        }
    }

    public Task<Catalog> LoadAsync()
    {
        return Task.Run(delegate {
            try { using (var stream = OpenConfig()) return Read(stream); }
            catch (FileNotFoundException) { return Empty("请在桌宠程序目录配置 launch-presets.json。"); }
            catch (IOException) { return Empty("无法读取启动预设配置。"); }
            catch (UnauthorizedAccessException) { return Empty("无法读取启动预设配置。"); }
            catch (FormatException) { return Empty("启动预设配置格式无效。"); }
            catch (XmlException) { return Empty("启动预设配置格式无效。"); }
        });
    }

    public void Register(AgentTools tools)
    {
        tools.RegisterWrite(new ToolMetadata(OpenUrl, "预览并确认打开一条本地网页预设。", ToolAccess.Write, false),
            ValidApproval, (id, approved, begin) => LaunchAsync(OpenUrl, approved, begin));
        tools.RegisterWrite(new ToolMetadata(OpenApp, "预览并确认打开一条本地应用预设。", ToolAccess.Write, false),
            ValidApproval, (id, approved, begin) => LaunchAsync(OpenApp, approved, begin));
    }

    private FileStream OpenConfig()
    {
        return File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
    }

    private static Catalog Empty(string notice)
    {
        return new Catalog("", new Preset[0], new[] { notice });
    }

    private Catalog Read(FileStream stream)
    {
        byte[] bytes;
        using (var buffer = new MemoryStream())
        {
            stream.CopyTo(buffer);
            bytes = buffer.ToArray();
        }
        string version;
        using (var sha = SHA256.Create())
            version = Convert.ToBase64String(sha.ComputeHash(bytes)) + "/" + File.GetLastWriteTimeUtc(path).Ticks;

        XElement root;
        // Decode explicitly so the configuration has one encoding and an optional UTF-8 BOM.
        string content;
        try { content = new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF'); }
        catch (DecoderFallbackException error) { throw new FormatException("Invalid UTF-8.", error); }
        using (var reader = JsonReaderWriterFactory.CreateJsonReader(Encoding.UTF8.GetBytes(content), new XmlDictionaryReaderQuotas()))
            root = XElement.Load(reader);
        var urls = root.Element("urls");
        var apps = root.Element("apps");
        if (!HasType(root, "object") || root.Elements().Count() != 2 || !HasType(urls, "array") || !HasType(apps, "array"))
            throw new FormatException("Invalid launch configuration.");

        var rows = urls.Elements().Select(node => new { Node = node, Tool = OpenUrl })
            .Concat(apps.Elements().Select(node => new { Node = node, Tool = OpenApp })).ToArray();
        var duplicateIds = new HashSet<string>(rows.Select(row => ReadString(row.Node, "id"))
            .Where(ValidId).GroupBy(id => id, StringComparer.OrdinalIgnoreCase).Where(group => group.Count() > 1)
            .Select(group => group.Key), StringComparer.OrdinalIgnoreCase);
        var entries = new List<Preset>();
        var notices = new List<string>();
        int urlIndex = 0, appIndex = 0;
        foreach (var row in rows)
        {
            bool web = row.Tool == OpenUrl;
            string label = web ? "网页第 " + ++urlIndex + " 项" : "应用第 " + ++appIndex + " 项";
            string id = ReadString(row.Node, "id"), name = ReadString(row.Node, "name");
            string rawTarget = ReadString(row.Node, web ? "url" : "path");
            string target = rawTarget, host = "";
            string problem;
            if (duplicateIds.Contains(id)) problem = "预设 ID 重复。";
            else if (!HasType(row.Node, "object") || row.Node.Elements().Count() != 3 || !ValidId(id) || !ValidName(name) || rawTarget == null)
                problem = "预设字段无效。";
            else if (web) problem = TryUrlHost(rawTarget, out host) ? null : "需要合法的绝对 HTTPS 地址。";
            else problem = CheckAppPath(rawTarget, out target);

            if (problem == null) entries.Add(new Preset(row.Tool, id, name, target, host));
            else notices.Add(label + "：" + problem);
        }
        return new Catalog(version, entries.ToArray(), notices.ToArray());
    }

    private Task<ToolResult> LaunchAsync(string tool, IDictionary<string, object> approved, Func<bool> tryBegin)
    {
        return Task.Run(async delegate {
            // Keep the configuration read lease until the dispatched launch returns.
            try
            {
                using (var stream = OpenConfig())
                {
                    var catalog = Read(stream);
                    var preset = catalog.Entries.SingleOrDefault(entry => entry.Tool == tool && entry.Id == (string)approved["id"]);
                    if (preset == null || catalog.Version != (string)approved["version"] ||
                        preset.Name != (string)approved["name"] || preset.Target != (string)approved["target"] ||
                        preset.Host != (string)approved["host"])
                        return Refresh();

                    return await dispatch(delegate {
                        bool web = tool == OpenUrl;
                        if (!web)
                        {
                            string checkedTarget;
                            if (CheckAppPath(preset.Target, out checkedTarget) != null || checkedTarget != preset.Target)
                                return Refresh();
                        }
                        if (!tryBegin()) return AgentTools.Denied();

                        try
                        {
                            start(new ProcessStartInfo(preset.Target) { UseShellExecute = web, Arguments = "", ErrorDialog = false });
                            return new ToolResult(ToolStatus.Success, web ? "已交给默认浏览器。" : "已启动应用。");
                        }
                        catch (Win32Exception) { return LaunchFailed(web); }
                        catch (InvalidOperationException) { return LaunchFailed(web); }
                        catch (IOException) { return LaunchFailed(web); }
                        catch (UnauthorizedAccessException) { return LaunchFailed(web); }
                    }).ConfigureAwait(false);
                }
            }
            catch (IOException) { return Refresh(); }
            catch (UnauthorizedAccessException) { return Refresh(); }
            catch (FormatException) { return Refresh(); }
            catch (XmlException) { return Refresh(); }
        });
    }

    private static ToolResult Refresh()
    {
        return new ToolResult(ToolStatus.Denied, RefreshMessage);
    }

    private static ToolResult LaunchFailed(bool web)
    {
        return new ToolResult(ToolStatus.Failed, web ? "无法交给默认浏览器。" : "应用启动失败。");
    }

    private static void StartProcess(ProcessStartInfo info)
    {
        using (var process = Process.Start(info))
            if (process == null && !info.UseShellExecute) throw new InvalidOperationException("No application process.");
    }

    private static bool HasType(XElement node, string type)
    {
        return node != null && (string)node.Attribute("type") == type;
    }

    private static string ReadString(XElement node, string name)
    {
        var fields = node.Elements(name).Take(2).ToArray();
        return fields.Length == 1 && HasType(fields[0], "string") ? fields[0].Value : null;
    }

    private static bool ValidId(string id)
    {
        return !String.IsNullOrEmpty(id) && id == id.Trim() && !id.Any(Char.IsControl);
    }

    private static bool ValidName(string name)
    {
        return !String.IsNullOrWhiteSpace(name) && name == name.Trim() && !name.Any(Char.IsControl);
    }

    private static bool ValidApproval(IDictionary<string, object> args)
    {
        object id, name, target, host, version;
        return args.Count == 5 && args.TryGetValue("id", out id) && ValidId(id as string) &&
            args.TryGetValue("name", out name) && ValidName(name as string) &&
            args.TryGetValue("target", out target) && !String.IsNullOrEmpty(target as string) &&
            args.TryGetValue("host", out host) && host is string &&
            args.TryGetValue("version", out version) && !String.IsNullOrEmpty(version as string);
    }

    private static bool TryUrlHost(string value, out string host)
    {
        host = "";
        const string prefix = "https://";
        Uri uri;
        if (!value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || value.Contains("\\") ||
            value.Any(ch => Char.IsWhiteSpace(ch) || Char.IsControl(ch)) || !Uri.TryCreate(value, UriKind.Absolute, out uri) ||
            !uri.IsWellFormedOriginalString() || String.IsNullOrEmpty(uri.Host)) return false;
        int end = value.IndexOfAny(new[] { '/', '?', '#' }, prefix.Length);
        string authority = value.Substring(prefix.Length, (end < 0 ? value.Length : end) - prefix.Length);
        if (authority.Contains("@")) return false;
        try { host = uri.IdnHost; }
        catch (UriFormatException) { return false; }
        return host.Length != 0;
    }

    private string CheckAppPath(string raw, out string target)
    {
        target = null;
        if (raw.Length < 4 || !((raw[0] >= 'A' && raw[0] <= 'Z') || (raw[0] >= 'a' && raw[0] <= 'z')) ||
            raw[1] != ':' || raw[2] != '\\' || !raw.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return "需要带盘符的绝对 .exe 路径。";
        var parts = raw.Substring(3).Split('\\');
        char[] invalid = Path.GetInvalidFileNameChars();
        if (parts.Any(part => part.Length == 0 || part.EndsWith(".") || part.EndsWith(" ") ||
            part.IndexOfAny(invalid) >= 0 || DeviceName.IsMatch(part)))
            return "应用路径包含无效或歧义的路径段。";
        try
        {
            var fullPath = Path.GetFullPath(raw);
            var root = Path.GetPathRoot(fullPath);
            if (driveType(root) != DriveType.Fixed || !IsMountedVolumeRoot(root))
                return "应用必须位于本地固定卷。";

            parts = fullPath.Substring(root.Length).Split('\\');
            string component = root;
            for (int index = 0; index <= parts.Length; index++)
            {
                var flags = attributes(component);
                if ((flags & FileAttributes.ReparsePoint) != 0) return "应用路径包含重解析点。";
                bool directory = (flags & FileAttributes.Directory) != 0;
                if (directory != (index < parts.Length)) return "应用路径中的目录或可执行文件无效。";
                if (index < parts.Length) component = Path.Combine(component, parts[index]);
            }
            target = fullPath;
            return null;
        }
        catch (IOException) { return "应用文件不存在或路径不可读。"; }
        catch (UnauthorizedAccessException) { return "应用路径不可读。"; }
        catch (ArgumentException) { return "应用路径无效。"; }
        catch (NotSupportedException) { return "应用路径无效。"; }
    }

    private static bool IsMountedVolumeRoot(string root)
    {
        var volume = new StringBuilder(64);
        if (!GetVolumeNameForVolumeMountPoint(root, volume, volume.Capacity)) return false;
        var names = new char[256];
        uint required;
        if (!GetVolumePathNamesForVolumeName(volume.ToString(), names, (uint)names.Length, out required))
        {
            if (required <= names.Length) return false;
            names = new char[required];
            if (!GetVolumePathNamesForVolumeName(volume.ToString(), names, (uint)names.Length, out required)) return false;
        }
        return new string(names).Split('\0').Contains(root, StringComparer.OrdinalIgnoreCase);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeNameForVolumeMountPoint(string mountPoint, StringBuilder volume, int length);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumePathNamesForVolumeName(string volume, [Out] char[] paths, uint length, out uint required);
}
