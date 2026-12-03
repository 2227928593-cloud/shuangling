using System;
using System.Collections.Generic;
using System.Linq;

internal sealed class InteractionContext
{
    public string App { get; set; }
    public string Mood { get; set; }
    public string Event { get; set; }
    public int Hour { get; set; }
    public uint Inactive { get; set; }
    public bool Quiet { get; set; }
    public bool Focused { get; set; }
    public bool FullScreen { get; set; }
    public bool Available { get; set; }
}

internal sealed class ProactivePolicy
{
    private readonly HashSet<Guid> consumedEvents = new HashSet<Guid>();
    private DateTime nextRoutine, nextAttempt;
    private string lastEvent;
    private int topicIndex;

    public void Reset(DateTime utc, PersonalityData settings, PetPersona profile, Random rng)
    {
        int scale = Math.Max(40, 145 - profile.Initiative);
        double minutes = Math.Max(1, settings.Frequency * scale / 100.0);
        nextRoutine = utc.AddMinutes(minutes * (0.85 + rng.NextDouble() * 0.35));
        nextAttempt = utc.AddSeconds(30);
        lastEvent = null;
    }

    public bool CanSpeak(DateTime utc, PersonalityData settings, PersonaMemory memory, InteractionContext context)
    {
        if (!settings.Proactive || settings.Quiet || memory.AwaitingReply || context.Quiet || !context.Available ||
            context.Inactive > 90000 || utc < nextAttempt) return false;
        int multiplier = (context.FullScreen ? 3 : 1) * (context.Focused ? 2 : 1);
        return settings.LastProactive <= 0 ||
            utc.Ticks - settings.LastProactive >= TimeSpan.FromMinutes(settings.Cooldown * multiplier).Ticks;
    }

    public bool TryConsumeEvent(SystemEvent occurrence, PersonalityData settings, PetPersona profile,
        PersonaMemory memory, InteractionContext context)
    {
        // Suppressed events are consumed too, so they cannot be replayed later.
        return consumedEvents.Add(occurrence.Id) && settings.Events && profile.Initiative > 0 &&
            !settings.Memory.Values.Any(m => m != null && m.AwaitingReply) &&
            CanSpeak(occurrence.OccurredAtUtc, settings, memory, context);
    }

    public string Pick(DateTime utc, PersonalityData settings, PetPersona profile, PersonaMemory memory, InteractionContext context)
    {
        if (profile.Initiative == 0 || !CanSpeak(utc, settings, memory, context)) return null;
        bool regular = utc >= nextRoutine;
        if (context.FullScreen || context.Focused)
        {
            int multiplier = (context.FullScreen ? 3 : 1) * (context.Focused ? 2 : 1);
            if (utc < nextRoutine.AddMinutes(settings.Frequency * (multiplier - 1))) return null;
            return settings.Timer ? RoutineTopic(memory) : null;
        }
        if (settings.Events && !String.IsNullOrEmpty(context.Event) && context.Event != lastEvent)
        {
            lastEvent = context.Event;
            if (!memory.Topics.Contains(context.Event)) return context.Event;
        }
        if (regular && settings.Smart && context.Inactive < 30000 && memory.Notes.Count > 0 && !memory.Topics.Contains("smart-note"))
            return "smart-note";
        return regular && settings.Timer ? RoutineTopic(memory) : null;
    }

    private string RoutineTopic(PersonaMemory memory)
    {
        var recent = memory.Topics.Where(t => t.StartsWith("timer-")).Reverse().Take(4).ToArray();
        for (int i = 0; i < 6; i++)
        {
            string next = "timer-" + topicIndex++ % 6;
            if (!recent.Contains(next)) return next;
        }
        return null;
    }

    public void NextAttempt(DateTime utc, PersonalityData settings, PetPersona profile, Random rng)
    {
        string usedEvent = lastEvent;
        Reset(utc, settings, profile, rng);
        lastEvent = usedEvent;
        nextAttempt = utc.AddMinutes(Math.Min(3, settings.Cooldown));
    }
}
