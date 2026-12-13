using System;
using System.Linq;
using System.Threading;
using System.Windows.Controls;

internal sealed partial class ShuanglingDesktop
{
    private readonly DesktopPerception desktopPerception = new DesktopPerception();
    private CheckBox desktopScreenshotOption;
    private DesktopSnapshot lastDesktopSnapshot;

    private static readonly string[] DesktopIntentKeywords = {
        "读取桌面", "看看桌面", "看桌面", "看看我的桌面", "看一下桌面",
        "看看屏幕", "看屏幕", "看看我的屏幕", "看一下屏幕", "帮我看看屏幕",
        "桌面上有什么", "我现在在干嘛", "我现在在做什么", "我现在在看什么"
    };

    private static bool MatchesDesktopIntent(string value)
    {
        if (String.IsNullOrWhiteSpace(value)) return false;
        string trimmed = value.Trim();
        return DesktopIntentKeywords.Any(k => trimmed.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0);
    }

    private bool HandleDesktopIntent(string value)
    {
        if (!MatchesDesktopIntent(value)) return false;
        RequestDesktopPerception(value);
        return true;
    }

    private async void RequestDesktopPerception(string question = null, string scheduleName = null)
    {
        if (socialRequest != null) { SocialStatus("她还在处理上一条消息。"); return; }
        string reason = "failed";
        bool includeScreenshot = identities.Data.DesktopScreenshot;
        var request = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        socialRequest = request;
        if (stopAgentButton != null) stopAgentButton.IsEnabled = true;
        var window = personalityWindow;
        int revision = personalityVersion;
        var profile = identities.Active;
        bool useModel = PersonaModel.Configured(identities.Data);

        ShowTaskResult(includeScreenshot ? "正在读取桌面窗口、界面元素并采集截图…" : "正在读取桌面窗口与界面元素…");
        SocialStatus("正在观察桌面…");

        try
        {
            DesktopSnapshot snapshot = await desktopPerception.CaptureAsync(includeScreenshot, true, 1280, request.Token);
            request.Token.ThrowIfCancellationRequested();
            if (revision != personalityVersion || window != personalityWindow) return;

            lastDesktopSnapshot = snapshot;
            ShowTaskResult(snapshot.ToSummaryText());

            if (!useModel)
            {
                string brief = snapshot.Foreground != null
                    ? "看到啦，你现在开着 " + snapshot.Foreground.ProcessName + "，桌面上共有 " + snapshot.VisibleWindows.Length + " 个可见窗口。"
                    : "刚扫了一眼桌面，暂时没有检测到外部可见窗口。";
                SocialRender(new PersonaReply { Text = brief, Emotion = "calm", Action = "inspect", Initiate = true }, false);
                reason = "completed";
                SocialStatus("已完成本地桌面读取。配置支持视觉的模型后，可结合截图直接分析画面。");
                return;
            }

            SocialStatus(snapshot.HasScreenshot ? "桌面与截图已采集，正在发给视觉模型分析…" : "桌面摘要已采集，正在发给模型分析…");
            string userDisplay = String.IsNullOrWhiteSpace(question) ? "[读取桌面]" : question.Trim();
            identities.MemoryFor(profile.Id).AddTurn("user", userDisplay, DateTime.UtcNow);
            SavePersonality();
            RefreshSocialHistory();

            PersonaReply reply = await personaModel.AnalyzeDesktopAsync(identities, snapshot.ToModelContextText(), snapshot.ScreenshotJpegBase64, question, request.Token);
            request.Token.ThrowIfCancellationRequested();
            if (revision != personalityVersion || window != personalityWindow) return;

            if (String.IsNullOrWhiteSpace(reply.Text))
            {
                SocialStatus("视觉模型没有返回有效内容，本地桌面摘要已保留在下方。");
                return;
            }

            identities.MemoryFor(profile.Id).AddTurn("assistant", reply.Text, DateTime.UtcNow);
            SavePersonality();
            RefreshSocialHistory();
            SocialRender(reply, false);
            reason = "completed";
            SocialStatus("桌面分析完成。");
        }
        catch (OperationCanceledException)
        {
            reason = "cancelled";
            if (revision == personalityVersion && window == personalityWindow)
                SocialStatus("桌面读取已取消或超时。");
        }
        catch (OutboundDenied)
        {
            if (revision == personalityVersion && window == personalityWindow)
                SocialStatus("本地数据政策阻止了模型请求，本地桌面摘要已展示。");
        }
        catch (Exception)
        {
            identities.Log("desktop-perception", "request_failed");
            if (revision == personalityVersion && window == personalityWindow)
                SocialStatus("桌面读取或视觉分析失败，请检查模型配置后重试。");
        }
        finally
        {
            RecordRun(scheduleName == null ? "读取桌面" : "定时读屏 · " + scheduleName, reason);
            if (socialRequest == request) socialRequest = null;
            if (stopAgentButton != null) stopAgentButton.IsEnabled = false;
            request.Dispose();
        }
    }
}
