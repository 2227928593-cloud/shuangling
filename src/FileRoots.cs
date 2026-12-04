using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

internal sealed class FileRoots
{
    private readonly string path;

    public FileRoots(string directory)
    {
        path = Path.Combine(directory, "file-roots.json");
    }

    public sealed class Root
    {
        public readonly string Id, Name, Path, Version, FinalPath;
        public readonly LocalFileHandles.Identity Identity;

        public Root(string id, string name, string path, string version, LocalFileHandles handles)
        {
            Id = id;
            Name = name;
            Path = path;
            Version = version;
            FinalPath = handles.FinalPath;
            Identity = handles.Id;
        }

        public string Label { get { return Name + "  [" + Id + "]  " + Path; } }
    }

    public sealed class Catalog
    {
        public readonly Root[] Roots;
        public readonly string Notice;

        public Catalog(Root[] roots, string notice)
        {
            Roots = roots;
            Notice = notice;
        }
    }

    public Task<Catalog> LoadAsync()
    {
        return Task.Run(delegate {
            try
            {
                using (var stream = OpenConfig())
                {
                    string version;
                    var rows = Read(stream, out version);
                    var ids = rows.Select(row => Field(row, "id")).Where(ValidLabel)
                        .GroupBy(id => id, StringComparer.OrdinalIgnoreCase)
                        .Where(group => group.Count() > 1).Select(group => group.Key);
                    var duplicates = new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase);
                    var roots = new List<Root>();
                    var notices = new List<string>();
                    for (int i = 0; i < rows.Length; i++)
                    {
                        var row = rows[i];
                        string id = Field(row, "id"), name = Field(row, "name"), folder = Field(row, "path");
                        string problem = null;
                        if (duplicates.Contains(id)) problem = "根目录 ID 重复。";
                        else if ((string)row.Attribute("type") != "object" || row.Elements().Count() != 3 ||
                            !ValidLabel(id) || !ValidLabel(name) || folder == null) problem = "根目录配置项无效。";
                        else
                        {
                            try
                            {
                                using (var handles = LocalFileHandles.OpenRoot(folder, false))
                                    roots.Add(new Root(id, name, folder, version, handles));
                            }
                            catch (Exception error)
                            {
                                if (!IsBoundaryError(error)) throw;
                                problem = "根目录必须是可访问的本地固定卷绝对目录，路径内不能有重解析点。";
                            }
                        }
                        if (problem != null) notices.Add("第 " + (i + 1) + " 项：" + problem);
                    }
                    return new Catalog(roots.ToArray(), String.Join("\n", notices));
                }
            }
            catch (FileNotFoundException) { return new Catalog(new Root[0], "请在桌宠程序目录配置 file-roots.json。"); }
            catch (Exception error)
            {
                if (!IsBoundaryError(error)) throw;
                return new Catalog(new Root[0], "无法读取文件根目录配置，请检查格式和权限。");
            }
        });
    }

    public FileStream OpenCurrentConfig(Root root)
    {
        var stream = OpenConfig();
        try
        {
            string version;
            var rows = Read(stream, out version);
            if (version != root.Version || !rows.Any(row => Field(row, "id") == root.Id && Field(row, "path") == root.Path))
                throw new IOException("The root configuration changed.");
            return stream;
        }
        catch { stream.Dispose(); throw; }
    }

    public static bool IsBoundaryError(Exception error)
    {
        return error is IOException || error is UnauthorizedAccessException || error is Win32Exception ||
            error is ArgumentException || error is FormatException || error is XmlException ||
            error is NotSupportedException || error is System.Runtime.Serialization.SerializationException;
    }

    private FileStream OpenConfig()
    {
        return File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
    }

    private XElement[] Read(FileStream stream, out string version)
    {
        byte[] bytes;
        using (var buffer = new MemoryStream())
        {
            stream.CopyTo(buffer);
            bytes = buffer.ToArray();
        }
        using (var sha = SHA256.Create())
            version = Convert.ToBase64String(sha.ComputeHash(bytes)) + "/" + File.GetLastWriteTimeUtc(path).Ticks;
        var content = new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF');
        using (var reader = JsonReaderWriterFactory.CreateJsonReader(Encoding.UTF8.GetBytes(content), new XmlDictionaryReaderQuotas()))
        {
            var document = XElement.Load(reader);
            var roots = document.Element("roots");
            if ((string)document.Attribute("type") != "object" || document.Elements().Count() != 1 ||
                roots == null || (string)roots.Attribute("type") != "array")
                throw new FormatException("Invalid file roots configuration.");
            return roots.Elements().ToArray();
        }
    }

    private static bool ValidLabel(string value)
    {
        return !String.IsNullOrWhiteSpace(value) && value == value.Trim() && !value.Any(Char.IsControl);
    }

    private static string Field(XElement row, string name)
    {
        var values = row.Elements(name).Take(2).ToArray();
        return values.Length == 1 && (string)values[0].Attribute("type") == "string" ? values[0].Value : null;
    }
}
