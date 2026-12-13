using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Forms;

internal partial class DesktopActions
{
    private static readonly string[] KnownBrowserProcesses = {
        "msedge", "chrome", "firefox", "brave", "opera", "vivaldi", "arc", "browser", "360chrome", "qqbrowser"
    };

    public static bool TryBuildSearchUrl(string query, string engine, out string url, out string engineLabel)
    {
        url = null;
        engineLabel = "Bing";
        if (String.IsNullOrWhiteSpace(query)) return false;

        string cleanQuery = query.Trim();
        if (cleanQuery.Length > 300) cleanQuery = cleanQuery.Substring(0, 300);
        string encoded = Uri.EscapeDataString(cleanQuery);
        string key = String.IsNullOrWhiteSpace(engine) ? "bing" : engine.Trim().ToLowerInvariant();

        switch (key)
        {
            case "bing":
                engineLabel = "Bing";
                url = "https://www.bing.com/search?q=" + encoded;
                return true;
            case "google":
                engineLabel = "Google";
                url = "https://www.google.com/search?q=" + encoded;
                return true;
            case "baidu":
                engineLabel = "百度";
                url = "https://www.baidu.com/s?wd=" + encoded;
                return true;
            case "github":
                engineLabel = "GitHub";
                url = "https://github.com/search?q=" + encoded;
                return true;
            case "bilibili":
            case "b站":
                engineLabel = "Bilibili";
                url = "https://search.bilibili.com/all?keyword=" + encoded;
                return true;
            case "zhihu":
            case "知乎":
                engineLabel = "知乎";
                url = "https://www.zhihu.com/search?type=content&q=" + encoded;
                return true;
            default:
                return false;
        }
    }

    public static bool TryValidateWebUrl(string raw, out string normalized)
    {
        normalized = null;
        if (String.IsNullOrWhiteSpace(raw)) return false;
        string candidate = raw.Trim();
        if (candidate.Length > 2000) return false;
        if (!candidate.Contains("://") && candidate.Contains(".") && !candidate.Contains(" "))
            candidate = "https://" + candidate;

        Uri uri;
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;
        if (!String.IsNullOrEmpty(uri.UserInfo)) return false;
        if (String.IsNullOrWhiteSpace(uri.Host)) return false;

        normalized = uri.AbsoluteUri;
        return true;
    }

    protected virtual bool LaunchUrlInBrowser(string url)
    {
        var psi = new ProcessStartInfo(url) { UseShellExecute = true };
        Process.Start(psi);
        return true;
    }

    protected virtual DesktopActionOutcome ExecuteWebSearch(string query, string engine)
    {
        string url, label;
        if (!TryBuildSearchUrl(query, engine, out url, out label))
            return new DesktopActionOutcome(false, "搜索参数无效：请提供关键词 query，engine 支持 bing/google/baidu/github/bilibili/zhihu。");

        try
        {
            LaunchUrlInBrowser(url);
            return new DesktopActionOutcome(true, "已在浏览器使用 " + label + " 搜索：「" + query.Trim() + "」。");
        }
        catch (Exception error)
        {
            return new DesktopActionOutcome(false, "打开浏览器搜索失败：" + error.Message);
        }
    }

    protected virtual DesktopActionOutcome ExecuteOpenUrl(string rawUrl, object urlsObj, CancellationToken cancel)
    {
        var targets = new List<string>();
        if (!String.IsNullOrWhiteSpace(rawUrl))
        {
            string normalized;
            if (!TryValidateWebUrl(rawUrl, out normalized))
                return new DesktopActionOutcome(false, "网址无效或协议不受允许（仅支持 http/https）：" + rawUrl);
            targets.Add(normalized);
        }

        var list = urlsObj as System.Collections.IEnumerable;
        if (list != null && !(urlsObj is string))
        {
            foreach (object item in list)
            {
                if (targets.Count >= 5) break;
                string s = item == null ? "" : Convert.ToString(item);
                string normalized;
                if (!TryValidateWebUrl(s, out normalized))
                    return new DesktopActionOutcome(false, "批量网址中包含无效或不受允许的地址：" + s);
                targets.Add(normalized);
            }
        }

        if (targets.Count == 0)
            return new DesktopActionOutcome(false, "open_url 缺少有效网址 url（或 urls 数组，最多 5 个）。");

        try
        {
            foreach (string url in targets)
            {
                cancel.ThrowIfCancellationRequested();
                LaunchUrlInBrowser(url);
                if (targets.Count > 1) Thread.Sleep(150);
            }
            return new DesktopActionOutcome(true, targets.Count == 1
                ? "已在浏览器打开网页：" + targets[0]
                : "已在浏览器批量打开 " + targets.Count + " 个网页。");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error)
        {
            return new DesktopActionOutcome(false, "打开网页失败：" + error.Message);
        }
    }

    protected virtual DesktopActionOutcome ExecuteReadBrowserUrl(string browserQuery)
    {
        var browserWin = FindBrowserWindow(browserQuery);
        if (browserWin == null)
            return new DesktopActionOutcome(false, "未找到正在运行的可见浏览器窗口。");

        string title = DesktopPerception.CleanText(windows.Caption(browserWin), 120);
        string proc = System.IO.Path.GetFileNameWithoutExtension(browserWin.Path ?? "") ?? "browser";
        string addressUrl = TryReadAddressBarUrl(browserWin.Handle);

        var sb = new StringBuilder();
        sb.Append("浏览器：").Append(proc).AppendLine();
        sb.Append("页面标题：").AppendLine(String.IsNullOrEmpty(title) ? "（无标题）" : title);
        sb.Append("地址栏 URL：").Append(String.IsNullOrEmpty(addressUrl) ? "（当前浏览器未暴露地址栏文本）" : addressUrl);
        return new DesktopActionOutcome(true, sb.ToString());
    }

    protected virtual DesktopActionOutcome ExecuteBrowserAction(string action, string browserQuery, string text)
    {
        string cmd = (action ?? "").Trim().ToLowerInvariant();
        if (cmd.Length == 0)
            return new DesktopActionOutcome(false, "browser_action 缺少 action 参数。");

        var browserWin = FindBrowserWindow(browserQuery);
        if (browserWin == null)
            return new DesktopActionOutcome(false, "未找到正在运行的可见浏览器窗口，请先打开浏览器。");

        if (windows.Foreground() != browserWin.Handle)
        {
            if (!windows.RequestForeground(browserWin.Handle))
                return new DesktopActionOutcome(false, "无法将浏览器窗口切到前台。");
            Thread.Sleep(120);
        }

        switch (cmd)
        {
            case "new_tab":
                SendKeys.SendWait("^t");
                return new DesktopActionOutcome(true, "已在浏览器新建标签页。");
            case "close_tab":
                SendKeys.SendWait("^w");
                return new DesktopActionOutcome(true, "已关闭当前浏览器标签页。");
            case "reopen_tab":
                SendKeys.SendWait("^+t");
                return new DesktopActionOutcome(true, "已恢复最近关闭的标签页。");
            case "next_tab":
                SendKeys.SendWait("^{TAB}");
                return new DesktopActionOutcome(true, "已切换到下一个标签页。");
            case "prev_tab":
                SendKeys.SendWait("^+{TAB}");
                return new DesktopActionOutcome(true, "已切换到上一个标签页。");
            case "refresh":
                SendKeys.SendWait("{F5}");
                return new DesktopActionOutcome(true, "已刷新当前网页。");
            case "back":
                SendKeys.SendWait("%{LEFT}");
                return new DesktopActionOutcome(true, "已后退到上一页。");
            case "forward":
                SendKeys.SendWait("%{RIGHT}");
                return new DesktopActionOutcome(true, "已前进到下一页。");
            case "focus_address":
                SendKeys.SendWait("^l");
                return new DesktopActionOutcome(true, "已聚焦浏览器地址栏。");
            case "find":
            {
                SendKeys.SendWait("^f");
                if (!String.IsNullOrWhiteSpace(text))
                {
                    Thread.Sleep(100);
                    SendUnicodeText(PersonalityStore.Limit(text.Trim(), 120));
                    Thread.Sleep(50);
                    SendKeys.SendWait("{ENTER}");
                    return new DesktopActionOutcome(true, "已在当前网页查找：「" + text.Trim() + "」。");
                }
                return new DesktopActionOutcome(true, "已打开页面内查找栏。");
            }
            case "navigate":
            {
                string normalized;
                if (!TryValidateWebUrl(text, out normalized))
                    return new DesktopActionOutcome(false, "navigate 需要有效的 http/https 网址：" + (text ?? ""));
                SendKeys.SendWait("^l");
                Thread.Sleep(100);
                SendUnicodeText(normalized);
                Thread.Sleep(50);
                SendKeys.SendWait("{ENTER}");
                return new DesktopActionOutcome(true, "已在当前标签页导航至：" + normalized);
            }
            default:
                return new DesktopActionOutcome(false, "不支持的浏览器动作：" + action + "（支持 new_tab/close_tab/reopen_tab/next_tab/prev_tab/refresh/back/forward/focus_address/find/navigate）。");
        }
    }

    private AppWindow FindBrowserWindow(string browserQuery)
    {
        if (!String.IsNullOrWhiteSpace(browserQuery))
            return FindExternalWindow(browserQuery);

        IntPtr fg = windows.Foreground();
        if (fg != IntPtr.Zero)
        {
            var fgWin = windows.Read(fg);
            if (fgWin != null && windows.IsExternal(fgWin) && IsBrowserProcess(fgWin.Path))
                return fgWin;
        }

        foreach (IntPtr handle in windows.TopLevel())
        {
            var win = windows.Read(handle);
            if (win == null || !windows.IsExternal(win)) continue;
            if (IsBrowserProcess(win.Path)) return win;
        }
        return null;
    }

    internal static bool IsBrowserProcess(string path)
    {
        if (String.IsNullOrWhiteSpace(path)) return false;
        string name = System.IO.Path.GetFileNameWithoutExtension(path) ?? "";
        return KnownBrowserProcesses.Any(b => String.Equals(name, b, StringComparison.OrdinalIgnoreCase));
    }

    private static string TryReadAddressBarUrl(IntPtr browserHandle)
    {
        try
        {
            var root = AutomationElement.FromHandle(browserHandle);
            if (root == null) return "";

            var walker = TreeWalker.ControlViewWalker;
            var queue = new Queue<Tuple<AutomationElement, int>>();
            queue.Enqueue(Tuple.Create(root, 0));
            int visited = 0;

            while (queue.Count > 0 && visited < 220)
            {
                var item = queue.Dequeue();
                var el = item.Item1;
                int depth = item.Item2;
                visited++;

                try
                {
                    var info = el.Current;
                    if (info.IsOffscreen || info.IsPassword) continue;
                    if (info.ControlType == ControlType.Edit)
                    {
                        string name = (info.Name ?? "").ToLowerInvariant();
                        bool looksLikeAddress = name.Contains("address") || name.Contains("地址") || name.Contains("搜索") || name.Contains("search") || name.Contains("url");
                        if (looksLikeAddress)
                        {
                            object vpObj;
                            if (el.TryGetCurrentPattern(ValuePattern.Pattern, out vpObj))
                            {
                                string val = ((ValuePattern)vpObj).Current.Value ?? "";
                                if (!String.IsNullOrWhiteSpace(val))
                                    return DesktopPerception.CleanText(val, 400);
                            }
                        }
                    }

                    if (depth < 6)
                    {
                        var child = walker.GetFirstChild(el);
                        int siblings = 0;
                        while (child != null && siblings < 30)
                        {
                            queue.Enqueue(Tuple.Create(child, depth + 1));
                            child = walker.GetNextSibling(child);
                            siblings++;
                        }
                    }
                }
                catch (Exception) { }
            }
        }
        catch (Exception) { }
        return "";
    }
}
