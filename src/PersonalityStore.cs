using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal sealed class PersonalityStore
{
    private const int MaxFileBytes = 33554432;
    private readonly string path, logPath;
    private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = MaxFileBytes };
    private readonly object saveLock = new object();
    private long saveRevision, writtenRevision;
    private volatile bool allowChatNotes, allowPythonNotes;
    internal bool AllowChatNotes { get { return allowChatNotes; } set { allowChatNotes = value; } }
    internal bool AllowPythonNotes { get { return allowPythonNotes; } set { allowPythonNotes = value; } }
    public PersonalityData Data { get; private set; }

    public PersonalityStore(string directory)
    {
        path = Path.Combine(directory, "personality.json");
        logPath = Path.Combine(directory, "personality.log");
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length <= MaxFileBytes)
                Data = json.Deserialize<PersonalityData>(File.ReadAllText(path));
        }
        catch (Exception ex) { Log("load", ex.GetType().Name); }
        if (Data == null) Data = new PersonalityData();
        Data.Normalize();
    }

    public IEnumerable<PetPersona> Profiles { get { return Presets().Concat(Data.Custom); } }
    public PetPersona Active { get { return Profiles.FirstOrDefault(p => p.Id == Data.Active) ?? Presets()[0]; } }

    public PetPersona SaveProfile(PetPersona draft, string existingId)
    {
        var previous = Data.Custom.FirstOrDefault(p => p.Id == existingId);
        draft.Normalize();
        if (previous == null && Data.Custom.Count >= 100) throw new InvalidOperationException("最多保存 100 个自定义人格。");
        draft.Id = previous == null ? Guid.NewGuid().ToString("N") : previous.Id;
        if (previous != null) Data.Custom[Data.Custom.IndexOf(previous)] = draft;
        else Data.Custom.Add(draft);
        return draft;
    }

    public bool Delete(string id)
    {
        if (Data.Custom.RemoveAll(p => p.Id == id) == 0) return false;
        Data.Memory.Remove(id);
        if (Data.Active == id) Data.Active = Presets()[0].Id;
        return true;
    }

    public PersonaMemory MemoryFor(string id)
    {
        PersonaMemory value;
        if (!Data.Memory.TryGetValue(id, out value) || value == null) Data.Memory[id] = value = new PersonaMemory();
        return value;
    }

    public void Save()
    {
        SaveSnapshot(json.Serialize(Data), ++saveRevision);
    }

    public Task SaveProactiveCooldownAsync(DateTime utc)
    {
        Data.LastProactive = utc.Ticks;
        string snapshot;
        try { snapshot = json.Serialize(Data); }
        catch (Exception error) { return Task.Run(() => Log("save", error.GetType().Name)); }
        long revision = ++saveRevision;
        return Task.Run(delegate {
            try { SaveSnapshot(snapshot, revision); }
            catch (Exception error) { Log("save", error.GetType().Name); }
        });
    }

    private void SaveSnapshot(string snapshot, long revision)
    {
        lock (saveLock)
        {
            // A newer save already contains the cooldown and any later settings changes.
            if (revision <= writtenRevision) return;
            string stage = path + ".pending";
            File.WriteAllText(stage, snapshot, new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(stage, path, null);
            else File.Move(stage, path);
            writtenRevision = revision;
        }
    }

    public PetPersona Import(string file)
    {
        if (new FileInfo(file).Length > 65536) throw new InvalidDataException("人格 JSON 过大。");
        var profile = json.Deserialize<PetPersona>(File.ReadAllText(file));
        if (profile == null || String.IsNullOrWhiteSpace(profile.Prompt)) throw new InvalidDataException("JSON 缺少人格提示词。");
        return SaveProfile(profile, null);
    }

    public void Export(string file, PetPersona profile)
    {
        File.WriteAllText(file, json.Serialize(new {
            profile.Name, profile.Description, profile.Prompt, profile.Initiative, profile.Closeness, profile.Humor
        }), new UTF8Encoding(false));
    }

    public void Log(string operation, string code)
    {
        try
        {
            if (File.Exists(logPath) && new FileInfo(logPath).Length > 131072)
            {
                File.Copy(logPath, logPath + ".old", true);
                File.Delete(logPath);
            }
            File.AppendAllText(logPath, DateTimeOffset.Now.ToString("o") + " " + operation + " " + code + Environment.NewLine);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static PetPersona[] Presets()
    {
        return new[] {
            Preset("cute", "可爱", "俏皮又贴心，爱用短句，偶尔活泼地撒娇。", 55, 65, 55),
            Preset("tsundere", "傲娇", "嘴上有点别扭，行动很贴心。偶尔轻轻反驳，保持善意。", 45, 40, 70),
            Preset("aloof", "高冷", "冷静内敛，一两句就够了。表达关心时含蓄、有分寸。", 25, 15, 20),
            Preset("sister", "温柔姐姐", "耐心、温暖、成熟。倾听后给出具体的小建议，尊重用户节奏。", 35, 55, 25),
            Preset("sarcastic", "毒舌", "用机智的吐槽逗人笑，吐槽事情和自己，保持尊重。", 45, 25, 85),
            Preset("energy", "元气", "快节奏、充满干劲，分享小小的庆祝和有趣挑战。", 70, 45, 70)
        };
    }

    private static PetPersona Preset(string id, string name, string text, int initiative, int closeness, int humor)
    {
        return new PetPersona { Id = "preset-" + id, Name = name, Description = text, Prompt = text, Initiative = initiative, Closeness = closeness, Humor = humor };
    }

    internal static string Limit(string value, int max) { return String.IsNullOrEmpty(value) ? "" : value.Length > max ? value.Substring(0, max) : value; }
    internal static int Bound(int value, int min, int max) { return Math.Max(min, Math.Min(max, value)); }
}

public sealed class PetPersona
{
    public string Id { get; set; }
    public string Name { get; set; }
    public string Description { get; set; }
    public string Prompt { get; set; }
    public int Initiative { get; set; }
    public int Closeness { get; set; }
    public int Humor { get; set; }
    public PetPersona() { Initiative = Closeness = Humor = 50; }
    public void Normalize()
    {
        Name = PersonalityStore.Limit((Name ?? "").Trim(), 40);
        if (Name.Length == 0) Name = "自定义人格";
        Description = PersonalityStore.Limit((Description ?? "").Trim(), 500);
        Prompt = PersonalityStore.Limit((Prompt ?? "").Trim(), 5000);
        Initiative = PersonalityStore.Bound(Initiative, 0, 100);
        Closeness = PersonalityStore.Bound(Closeness, 0, 100);
        Humor = PersonalityStore.Bound(Humor, 0, 100);
    }
}

public sealed class PersonalityData
{
    public const int MinimumFrequency = 2, MinimumCooldown = 1;
    public string Active { get; set; }
    public List<PetPersona> Custom { get; set; }
    public Dictionary<string, PersonaMemory> Memory { get; set; }
    public bool Proactive { get; set; }
    public bool Quiet { get; set; }
    public bool Timer { get; set; }
    public bool Events { get; set; }
    public bool Smart { get; set; }
    public int Frequency { get; set; }
    public int Cooldown { get; set; }
    public string Endpoint { get; set; }
    public string Model { get; set; }
    public long LastProactive { get; set; }
    public bool DesktopScreenshot { get; set; }
    public bool AutoControl { get; set; }
    public bool AutonomousWatch { get; set; }
    public PersonalityData()
    {
        Active = "preset-cute"; Custom = new List<PetPersona>(); Memory = new Dictionary<string, PersonaMemory>();
        Timer = Events = Smart = true; Frequency = 45; Cooldown = 15;
        DesktopScreenshot = false; AutoControl = false; AutonomousWatch = false;
    }
    public void Normalize()
    {
        Custom = (Custom ?? new List<PetPersona>()).Where(p => p != null && !String.IsNullOrEmpty(p.Id) && !p.Id.StartsWith("preset-"))
            .GroupBy(p => p.Id).Select(group => group.First()).Take(100).ToList();
        foreach (var profile in Custom) profile.Normalize();
        Memory = Memory ?? new Dictionary<string, PersonaMemory>();
        foreach (var entry in Memory.Values) if (entry != null) entry.Normalize();
        Frequency = PersonalityStore.Bound(Frequency, MinimumFrequency, 180);
        Cooldown = PersonalityStore.Bound(Cooldown, MinimumCooldown, 180);
        LastProactive = Math.Max(0, Math.Min(DateTime.UtcNow.Ticks, LastProactive));
    }
}
