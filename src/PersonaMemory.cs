using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

public sealed class PersonaTurn
{
    public string Role { get; set; }
    public string Text { get; set; }
    public string Source { get; set; }
    public long At { get; set; }
}

public sealed class PersonaMemory
{
    public List<PersonaTurn> Turns { get; set; }
    public List<string> Notes { get; set; }
    public List<string> Topics { get; set; }
    public bool AwaitingReply { get; set; }
    public bool? AskToRecordNextStep { get; set; }
    public PersonaMemory() { Turns = new List<PersonaTurn>(); Notes = new List<string>(); Topics = new List<string>(); }

    public void Normalize()
    {
        Turns = (Turns ?? new List<PersonaTurn>()).Where(t => t != null && (t.Role == "user" || t.Role == "assistant")).ToList();
        foreach (var turn in Turns) turn.Text = PersonalityStore.Limit(turn.Text, 1000);
        Cap(Turns, 48);
        Notes = (Notes ?? new List<string>()).Where(x => !String.IsNullOrWhiteSpace(x)).Select(x => PersonalityStore.Limit(x, 350)).ToList();
        Topics = (Topics ?? new List<string>()).Where(x => !String.IsNullOrWhiteSpace(x)).Select(x => PersonalityStore.Limit(x, 80)).ToList();
        Cap(Notes, 24);
        Cap(Topics, 12);
    }

    public void AddTurn(string role, string text, DateTime utc)
    {
        Turns.Add(new PersonaTurn { Source = "chat", Role = role, Text = PersonalityStore.Limit(text, 1000), At = utc.Ticks });
        Cap(Turns, 48);
        if (role == "user") AwaitingReply = false;
    }

    public void AddNote(string value)
    {
        value = PersonalityStore.Limit((value ?? "").Trim(), 350);
        if (value.Length == 0 || Notes.Contains(value)) return;
        Notes.Add(value);
        Cap(Notes, 24);
    }

    public void MarkProactive(string topic, string text, DateTime utc)
    {
        AddTurn("assistant", text, utc);
        Topics.Add(PersonalityStore.Limit(topic, 80));
        Cap(Topics, 12);
        AwaitingReply = true;
    }

    public bool Repeats(string value)
    {
        string proposed = Key(value);
        return proposed.Length == 0 || Turns.Where(t => t.Role == "assistant").Reverse().Take(8).Any(t => Key(t.Text) == proposed);
    }

    private static string Key(string text) { return Regex.Replace((text ?? "").ToLowerInvariant(), @"[\p{P}\p{Z}\s]+", ""); }
    private static void Cap<T>(List<T> list, int max) { if (list.Count > max) list.RemoveRange(0, list.Count - max); }
}
