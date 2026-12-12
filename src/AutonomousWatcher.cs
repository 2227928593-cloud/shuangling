using System;
using System.Linq;

internal enum AutonomousSignalKind
{
    None,
    ErrorWindowDetected,
    LongSameWindow,
    HighMemoryDetected,
    ContextChanged
}

internal sealed class AutonomousSignal
{
    public readonly AutonomousSignalKind Kind;
    public readonly string Signature;
    public readonly string SuggestedBubble;
    public readonly string SuggestedGoal;

    public AutonomousSignal(AutonomousSignalKind kind, string signature, string suggestedBubble, string suggestedGoal)
    {
        Kind = kind;
        Signature = signature ?? "";
        SuggestedBubble = suggestedBubble ?? "";
        SuggestedGoal = suggestedGoal ?? "";
    }
}

internal sealed class AutonomousWatcher
{
    private static readonly string[] ErrorTitleKeywords = {
        "error", "exception", "failed", "crash", "fatal", "未响应", "报错", "异常", "崩溃", "失败"
    };

    private readonly TimeSpan minCooldown;
    private readonly TimeSpan longStayThreshold;
    private string lastSignature = "";
    private string lastNotifiedSignature = "";
    private DateTime stayStartedUtc = DateTime.MinValue;
    private DateTime lastNotifiedUtc = DateTime.MinValue;
    private bool longStayNotified;

    public AutonomousWatcher(TimeSpan? minCooldown = null, TimeSpan? longStayThreshold = null)
    {
        this.minCooldown = minCooldown ?? TimeSpan.FromSeconds(90);
        this.longStayThreshold = longStayThreshold ?? TimeSpan.FromMinutes(25);
    }

    public void Reset()
    {
        lastSignature = "";
        lastNotifiedSignature = "";
        stayStartedUtc = DateTime.MinValue;
        lastNotifiedUtc = DateTime.MinValue;
        longStayNotified = false;
    }

    public AutonomousSignal Evaluate(DateTime nowUtc, DesktopSnapshot snapshot)
    {
        if (snapshot == null || snapshot.Foreground == null) return null;

        string proc = snapshot.Foreground.ProcessName ?? "";
        string title = snapshot.Foreground.Title ?? "";
        string signature = proc + "|" + title;

        bool changed = !String.Equals(signature, lastSignature, StringComparison.OrdinalIgnoreCase);
        if (changed)
        {
            lastSignature = signature;
            stayStartedUtc = nowUtc;
            longStayNotified = false;
        }

        bool inCooldown = lastNotifiedUtc != DateTime.MinValue && (nowUtc - lastNotifiedUtc) < minCooldown;
        if (inCooldown) return null;

        // 1. 优先检测报错/异常窗口
        if (ContainsErrorKeyword(title) && !String.Equals(signature, lastNotifiedSignature, StringComparison.OrdinalIgnoreCase))
        {
            lastNotifiedUtc = nowUtc;
            lastNotifiedSignature = signature;
            return new AutonomousSignal(
                AutonomousSignalKind.ErrorWindowDetected,
                signature,
                "我注意到「" + proc + "」这边好像出现了报错提示，要我帮你看屏幕排查吗？",
                "查看当前屏幕上的报错信息并给出排查建议");
        }

        // 2. 长时间停留在同一窗口时温和提醒
        if (!longStayNotified && stayStartedUtc != DateTime.MinValue && (nowUtc - stayStartedUtc) >= longStayThreshold)
        {
            longStayNotified = true;
            lastNotifiedUtc = nowUtc;
            lastNotifiedSignature = signature;
            return new AutonomousSignal(
                AutonomousSignalKind.LongSameWindow,
                signature,
                "你已经在「" + proc + "」这边连续忙了挺久啦，要不要起来喝口水或者记一下进度？",
                "");
        }

        return null;
    }

    public AutonomousSignal EvaluateResources(DateTime nowUtc, int memoryLoadPercent, int thresholdPercent = 90)
    {
        if (memoryLoadPercent < thresholdPercent) return null;
        bool inCooldown = lastNotifiedUtc != DateTime.MinValue && (nowUtc - lastNotifiedUtc) < minCooldown;
        if (inCooldown) return null;

        lastNotifiedUtc = nowUtc;
        lastNotifiedSignature = "mem|" + memoryLoadPercent;
        return new AutonomousSignal(
            AutonomousSignalKind.HighMemoryDetected,
            lastNotifiedSignature,
            "提醒一下，电脑内存占用已经达到 " + memoryLoadPercent + "% 了，要我帮你查一下哪些进程占内存最多吗？",
            "检查当前系统资源与内存占用最高的前 10 个进程，并给出可释放内存的建议");
    }

    private static bool ContainsErrorKeyword(string title)
    {
        if (String.IsNullOrWhiteSpace(title)) return false;
        return ErrorTitleKeywords.Any(k => title.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0);
    }
}
