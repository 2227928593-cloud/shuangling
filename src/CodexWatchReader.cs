using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Automation;

// Only the window identity, runtime IDs and classification leave the UIA worker.
internal sealed class CodexWatchReader
{
    internal readonly string TaskId;
    internal readonly WatchState State;

    private CodexWatchReader(string taskId, WatchState state)
    {
        TaskId = taskId;
        State = state;
    }

    private static Condition TypeIs(ControlType type)
    {
        return new PropertyCondition(AutomationElement.ControlTypeProperty, type);
    }

    private static Condition Named(params string[] labels)
    {
        return new OrCondition(labels.Select(label => (Condition)new PropertyCondition(
            AutomationElement.NameProperty, label)).ToArray());
    }

    private static string Id(AutomationElement e)
    {
        return String.Join(".", e.GetRuntimeId());
    }

    internal static bool Supported(AppWindow window)
    {
        if (window == null) return false;
        string name = Path.GetFileName(window.Path);
        return String.Equals(name, "ChatGPT.exe", StringComparison.OrdinalIgnoreCase) ||
            String.Equals(name, "Codex.exe", StringComparison.OrdinalIgnoreCase);
    }

    internal static CodexWatchReader Read(WindowSystem windows, AppWindow window, CancellationToken cancel)
    {
        return Inspect(windows, window, cancel, null);
    }

    internal static CodexWatchReader Inspect(WindowSystem windows, AppWindow window, CancellationToken cancel,
        System.Collections.Generic.Dictionary<string, string> trace)
    {
        if (trace != null) trace["phase"] = "window";
        if (!Supported(window) || !window.Matches(windows.Read(window.Handle))) return null;
        if (trace != null) trace["phase"] = "root";
        var root = AutomationElement.FromHandle(window.Handle);
        if (root == null || root.Current.ProcessId != window.ProcessId) return null;
        var walker = TreeWalker.ControlViewWalker;
        var button = TypeIs(ControlType.Button);
        // The last user-message action identifies the turn without reading its text.
        var anchors = root.FindAll(TreeScope.Descendants, new AndCondition(button, Named("复制消息", "Copy message")));
        if (trace != null)
        {
            trace["phase"] = "anchor";
            trace["root"] = Id(root);
            trace["count"] = anchors.Count.ToString();
        }
        cancel.ThrowIfCancellationRequested();
        if (anchors.Count == 0) return null;
        var anchor = anchors[anchors.Count - 1];
        var area = walker.GetParent(anchor);
        if (area == null || !area.Current.ClassName.StartsWith("scrollContainer-", StringComparison.Ordinal)) return null;
        string key = Id(area) + "/" + Id(anchor);
        if (trace != null)
        {
            trace["phase"] = "controls";
            trace["area"] = Id(area);
            trace["anchor"] = Id(anchor);
            trace["buttons"] = String.Join("/", anchors.Cast<AutomationElement>().Select(Id));
            trace["areaAuto"] = area.Current.AutomationId;
            trace["anchorAuto"] = anchor.Current.AutomationId;
            var parent = area;
            for (int depth = 0; depth < 8 && parent != null; depth++)
            {
                cancel.ThrowIfCancellationRequested();
                parent = walker.GetParent(parent);
                if (parent == null) break;
                if (depth == 0) trace["parent"] = Id(parent);
                if (parent.Current.ControlType == ControlType.Document)
                {
                    trace["document"] = Id(parent);
                    break;
                }
            }
        }
        var controls = area.FindAll(TreeScope.Children, new OrCondition(TypeIs(ControlType.StatusBar),
            new AndCondition(button, Named("复制消息", "Copy message", "复制", "Copy", "朗读", "Read aloud")),
            new AndCondition(TypeIs(ControlType.Group), new PropertyCondition(AutomationElement.ClassNameProperty, "contents"))));
        bool current = false, stop = false, copy = false, readAloud = false;
        string status = null;
        foreach (AutomationElement control in controls)
        {
            cancel.ThrowIfCancellationRequested();
            if (control.Current.ControlType == ControlType.Button)
            {
                string name = control.Current.Name;
                if (name == "复制消息" || name == "Copy message")
                {
                    if (current) return null;
                    current = Id(control) == Id(anchor);
                }
                else if (current && !control.Current.IsOffscreen && control.Current.IsEnabled)
                {
                    if (name == "复制" || name == "Copy") copy = true;
                    if (name == "朗读" || name == "Read aloud") readAloud = true;
                }
            }
            else if (current && control.Current.ControlType == ControlType.StatusBar)
            {
                if (control.Current.IsOffscreen || !control.Current.ClassName.StartsWith("line-", StringComparison.Ordinal)) continue;
                if (status != null) return null;
                status = control.Current.Name;
                if (String.IsNullOrEmpty(status))
                {
                    var label = walker.GetFirstChild(control);
                    if (label != null && label.Current.ControlType == ControlType.Text) status = label.Current.Name;
                }
            }
            else if (current && control.Current.ControlType == ControlType.Group)
            {
                var stopButton = control.FindFirst(TreeScope.Descendants, new AndCondition(button,
                    Named("停止", "停止生成", "Stop", "Stop generating")));
                stop |= stopButton != null && stopButton.Current.IsEnabled && !stopButton.Current.IsOffscreen;
            }
        }
        if (!current) return null;
        cancel.ThrowIfCancellationRequested();
        bool approval = ApprovalAfter(area, anchor, button, cancel);
        cancel.ThrowIfCancellationRequested();
        if (!window.Matches(windows.Read(window.Handle))) return null;
        if (trace != null) trace["phase"] = "ok";
        return new CodexWatchReader(key, CodexWatch.Classify(stop, approval, copy, readAloud, status));
    }

    private static bool ApprovalAfter(AutomationElement area, AutomationElement anchor, Condition button, CancellationToken cancel)
    {
        var approve = new AndCondition(button, Named("允许一次", "批准一次", "Allow once", "Approve once"));
        var reject = new AndCondition(button, Named("拒绝", "Deny", "Reject"));
        var actions = area.FindAll(TreeScope.Descendants, new OrCondition(approve,
            new AndCondition(button, Named("复制消息", "Copy message"))));
        bool after = false;
        foreach (AutomationElement action in actions)
        {
            cancel.ThrowIfCancellationRequested();
            if (!after) { after = Id(action) == Id(anchor); continue; }
            if (action.Current.Name == "复制消息" || action.Current.Name == "Copy message") return false;
            if (!action.Current.IsEnabled || action.Current.IsOffscreen) continue;
            var parent = TreeWalker.ControlViewWalker.GetParent(action);
            var deny = parent == null ? null : parent.FindFirst(TreeScope.Children, reject);
            if (deny != null && deny.Current.IsEnabled && !deny.Current.IsOffscreen) return true;
        }
        return false;
    }
}
