using System;

internal sealed class PetEmotion
{
    public string Name { get; private set; }
    private DateTime until;
    public PetEmotion() { Name = "calm"; }
    public static string Clean(string value)
    {
        switch ((value ?? "").Trim().ToLowerInvariant())
        {
            case "happy": case "开心": return "happy";
            case "shy": case "害羞": return "shy";
            case "tsundere": case "傲娇": return "tsundere";
            case "sleepy": case "困倦": return "sleepy";
            case "focused": case "认真": return "focused";
            default: return "calm";
        }
    }
    public void Set(string value, DateTime utc)
    {
        Name = Clean(value);
        until = utc.AddSeconds(Name == "sleepy" ? 60 : Name == "focused" ? 55 : 38);
    }
    public string At(DateTime utc) { if (utc >= until) Name = "calm"; return Name; }
    public string Label(DateTime utc)
    {
        switch (At(utc))
        {
            case "happy": return "开心";
            case "shy": return "害羞";
            case "tsundere": return "傲娇";
            case "sleepy": return "困倦";
            case "focused": return "认真";
            default: return null;
        }
    }
}
