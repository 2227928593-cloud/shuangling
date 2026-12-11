using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

internal sealed partial class ShuanglingDesktop
{
    private enum LocalAppState { Preparing, AwaitingConfirmation, Executing, NotExecuted, Cancelled, Executed, Failed, Unknown, NoChange }

    private sealed class LocalAppRun
    {
        public readonly Window Owner;
        public readonly int PersonaVersion;
        public readonly string Name;
        public Window Preview;
        public TextBlock PreviewStatus;
        public LocalAppState State = LocalAppState.Preparing;
        public bool Started;

        public LocalAppRun(Window owner, int personaVersion, string name)
        {
            Owner = owner;
            PersonaVersion = personaVersion;
            Name = name;
        }
    }

    private LocalAppRun activeLocalApp, localAppReceiptOwner;

    private LocalAppRun BeginLocalApp(string name)
    {
        var run = new LocalAppRun(personalityWindow, personalityVersion, name);
        activeLocalApp = run;
        localAppReceiptOwner = run;
        PublishLocalApp(run, LocalAppState.Preparing, "");
        return run;
    }

    private bool IsCurrentLocalApp(LocalAppRun run)
    {
        return run != null && run == activeLocalApp && run.Owner == personalityWindow &&
            run.PersonaVersion == personalityVersion;
    }

    private void PublishLocalApp(LocalAppRun run, LocalAppState state, string detail)
    {
        if (!IsCurrentLocalApp(run)) return;
        run.State = state;
        string label;
        switch (state)
        {
            case LocalAppState.Preparing: label = "正在准备"; break;
            case LocalAppState.AwaitingConfirmation: label = "待确认"; break;
            case LocalAppState.Executing: label = "正在执行"; break;
            case LocalAppState.NotExecuted: label = "未执行"; break;
            case LocalAppState.Cancelled: label = "已取消 · 未执行"; break;
            case LocalAppState.Executed: label = "已执行"; break;
            case LocalAppState.NoChange: label = "无需操作"; break;
            case LocalAppState.Failed: label = "失败"; break;
            default: label = "结果未知"; break;
        }
        string text = run.Name + " · " + label + (String.IsNullOrEmpty(detail) ? "" : "\n" + detail);
        if (run.PreviewStatus != null) run.PreviewStatus.Text = text;
        if (localAppReceiptOwner == run)
        {
            ShowTaskResult(text);
            localAppReceiptOwner = run;
        }
    }

    private void ReleaseLocalApp(LocalAppRun run)
    {
        if (activeLocalApp == run) activeLocalApp = null;
        if (localAppReceiptOwner == run) localAppReceiptOwner = null;
    }

    private void ClearLocalAppReceipt(LocalAppRun run)
    {
        if (localAppReceiptOwner != run) return;
        localAppReceiptOwner = null;
        if (taskQueryResult != null)
        {
            taskQueryResult.Text = "";
            taskQueryResult.Visibility = Visibility.Collapsed;
        }
    }

    private void InvalidateLocalApp()
    {
        var run = activeLocalApp;
        if (run == null) return;
        ClearLocalAppReceipt(run);
        ReleaseLocalApp(run);
        if (run.Preview != null) run.Preview.Close();
    }

    private void BindLocalAppPreview(LocalAppRun run, Window window, Panel panel, ListBox choices, Button confirm,
        ToolApproval approval, Func<int, AgentToolCall> makePreview,
        Func<int, AgentToolCall, ToolApproval.Grant, Task<ToolResult>> execute,
        Action reject = null, Func<Action, bool> present = null)
    {
        run.Preview = window;
        run.PreviewStatus = Label("");
        panel.Children.Add(run.PreviewStatus);
        AgentToolCall preview = null;
        choices.SelectionChanged += delegate {
            int index = choices.SelectedIndex;
            preview = index < 0 ? null : makePreview(index);
            approval.Update(preview);
            confirm.IsEnabled = preview != null && run.State == LocalAppState.AwaitingConfirmation;
        };

        window.Closed += delegate {
            approval.Revoke();
            run.Preview = null;
            run.PreviewStatus = null;
            bool waiting = run.State == LocalAppState.AwaitingConfirmation;
            if (waiting && reject != null) reject();
            if (IsCurrentLocalApp(run))
            {
                if (waiting)
                    PublishLocalApp(run, LocalAppState.Cancelled, "确认前已关闭预览。");
                else if (run.State == LocalAppState.Executing)
                {
                    if (run.Started)
                        PublishLocalApp(run, LocalAppState.Unknown, "确认后已关闭预览，系统调用无法撤销。");
                    else
                        ClearLocalAppReceipt(run);
                }
            }
            ReleaseLocalApp(run);
        };

        confirm.Click += async delegate {
            if (!IsCurrentLocalApp(run) || run.State != LocalAppState.AwaitingConfirmation || preview == null) return;
            var grant = approval.Confirm();
            if (grant == null || grant.Match(approval.RequestId, preview) == null) return;
            int index = choices.SelectedIndex;
            choices.IsEnabled = confirm.IsEnabled = false;
            PublishLocalApp(run, LocalAppState.Executing, "");

            ToolResult result;
            try { result = await execute(index, preview, grant); }
            catch (Exception)
            {
                result = run.Started ? new ToolResult(ToolStatus.ResultUnknown, "无法确认系统调用结果。") :
                    new ToolResult(ToolStatus.Failed, "无法执行本地操作。");
            }
            if (!IsCurrentLocalApp(run)) return;
            Action publish = () => PublishLocalApp(run, LocalResultState(result.Status), result.Text);
            if (present == null) publish();
            else if (!present(publish))
                PublishLocalApp(run, run.Started ? LocalAppState.Unknown : LocalAppState.NotExecuted,
                    "工具权限已变更，请重新预览。");
            window.Close();
        };
        PublishLocalApp(run, LocalAppState.AwaitingConfirmation, "");
        window.Show();
    }

    private static LocalAppState LocalResultState(ToolStatus status)
    {
        switch (status)
        {
            case ToolStatus.Success: return LocalAppState.Executed;
            case ToolStatus.NoChange: return LocalAppState.NoChange;
            case ToolStatus.Failed: return LocalAppState.Failed;
            case ToolStatus.ResultUnknown: return LocalAppState.Unknown;
            default: return LocalAppState.NotExecuted;
        }
    }
}
