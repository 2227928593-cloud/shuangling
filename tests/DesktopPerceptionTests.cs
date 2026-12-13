using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal static class DesktopPerceptionTests
{
    private sealed class FakeWindowSystem : WindowSystem
    {
        public IntPtr ForegroundHandle;
        public readonly List<AppWindow> Windows = new List<AppWindow>();
        public readonly Dictionary<IntPtr, string> Captions = new Dictionary<IntPtr, string>();
        public readonly HashSet<IntPtr> SelfHandles = new HashSet<IntPtr>();
        public readonly HashSet<IntPtr> MaximizedHandles = new HashSet<IntPtr>();

        internal override IntPtr[] TopLevel()
        {
            var result = new IntPtr[Windows.Count];
            for (int i = 0; i < Windows.Count; i++) result[i] = Windows[i].Handle;
            return result;
        }

        internal override AppWindow Read(IntPtr window)
        {
            foreach (var item in Windows)
            {
                if (item.Handle == window) return item;
            }
            return null;
        }

        internal override bool IsExternal(AppWindow window) { return !SelfHandles.Contains(window.Handle); }
        internal override bool Maximized(IntPtr window) { return MaximizedHandles.Contains(window); }
        internal override string Caption(AppWindow window) { string v; return Captions.TryGetValue(window.Handle, out v) ? v : ""; }
        internal override IntPtr Foreground() { return ForegroundHandle; }
    }

    private sealed class FakePerception : DesktopPerception
    {
        public string FakeScreenshotBase64;
        public int FakeWidth = 640, FakeHeight = 360;
        public DesktopUiElementInfo[] FakeElements = new DesktopUiElementInfo[0];

        public FakePerception(WindowSystem windows) : base(windows) { }

        protected override Rectangle ReadWindowBounds(IntPtr handle) { return new Rectangle(0, 0, 1280, 720); }
        protected override Rectangle SelectCaptureRegion(DesktopWindowInfo foreground) { return new Rectangle(0, 0, 1280, 720); }
        protected override DesktopUiElementInfo[] ReadUiElements(IntPtr windowHandle, CancellationToken cancel) { return FakeElements; }
        protected override string CaptureScreenJpegBase64(Rectangle region, int maxWidth, long quality, out int outWidth, out int outHeight)
        {
            outWidth = FakeWidth;
            outHeight = FakeHeight;
            return FakeScreenshotBase64;
        }
    }

    private sealed class CapturingHandler : HttpMessageHandler
    {
        public string LastBody;
        public Uri LastUri;
        public string ResponseContent;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastUri = request.RequestUri;
            LastBody = request.Content != null ? await request.Content.ReadAsStringAsync() : null;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(ResponseContent, Encoding.UTF8, "application/json")
            };
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("ASSERTION FAILED: " + message);
    }

    public static int Main()
    {
        TestWindowFallbackAndSummary();
        TestLiveScreenshotCapture();
        TestMultimodalVisionRequest().GetAwaiter().GetResult();
        Console.WriteLine("PASS: desktop perception window/UI snapshot, live JPEG screenshot resize, and multimodal vision payload");
        return 0;
    }

    private static void TestWindowFallbackAndSummary()
    {
        var ws = new FakeWindowSystem();
        var selfWin = new AppWindow(new IntPtr(10), 100, 1, 1, 1, @"C:\app\Shuangling.exe");
        var codeWin = new AppWindow(new IntPtr(20), 200, 2, 1, 2, @"C:\app\Code.exe");
        var browserWin = new AppWindow(new IntPtr(30), 300, 3, 1, 3, @"C:\app\chrome.exe");
        ws.Windows.Add(selfWin);
        ws.Windows.Add(codeWin);
        ws.Windows.Add(browserWin);
        ws.SelfHandles.Add(selfWin.Handle);
        ws.MaximizedHandles.Add(codeWin.Handle);
        ws.Captions[selfWin.Handle] = "大肥龙 · 人格与对话";
        ws.Captions[codeWin.Handle] = "DesktopPerception.cs - Visual Studio Code";
        ws.Captions[browserWin.Handle] = "GitHub - shuangling";
        ws.ForegroundHandle = selfWin.Handle; // 模拟用户正点在桌宠对话窗里

        var perception = new FakePerception(ws)
        {
            FakeScreenshotBase64 = Convert.ToBase64String(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3 }),
            FakeElements = new[] {
                new DesktopUiElementInfo("Button", "运行", "", new Rectangle(10, 10, 60, 24)),
                new DesktopUiElementInfo("Edit", "搜索", "DesktopPerception", new Rectangle(80, 10, 200, 24))
            }
        };

        var snap = perception.CaptureAsync(true, true, 1280, CancellationToken.None).GetAwaiter().GetResult();
        Assert(snap.Foreground != null && snap.Foreground.ProcessName == "Code", "self foreground should fall back to topmost external window");
        Assert(snap.VisibleWindows.Length == 2, "self window should be excluded from visible external list");
        Assert(snap.ForegroundElements.Length == 2, "UI elements should be preserved");
        Assert(snap.HasScreenshot && snap.ScreenshotWidth == 640 && snap.ScreenshotHeight == 360, "screenshot metadata mismatch");

        string summary = snap.ToSummaryText();
        Assert(summary.Contains("Code — DesktopPerception.cs"), "summary should contain foreground window");
        Assert(summary.Contains("[Button] 运行"), "summary should contain UI element");
        Assert(summary.Contains("640x360"), "summary should contain screenshot dimensions");
    }

    private static void TestLiveScreenshotCapture()
    {
        var perception = new DesktopPerception();
        var snap = perception.CaptureAsync(true, false, 640, CancellationToken.None).GetAwaiter().GetResult();
        Assert(snap.HasScreenshot, "live screenshot capture should produce base64 JPEG data");
        Assert(snap.ScreenshotWidth > 0 && snap.ScreenshotWidth <= 640, "live screenshot width should respect maxWidth");
        byte[] bytes = Convert.FromBase64String(snap.ScreenshotJpegBase64);
        Assert(bytes.Length > 100 && bytes[0] == 0xFF && bytes[1] == 0xD8, "live screenshot should be a valid JPEG header");
    }

    private static async Task TestMultimodalVisionRequest()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "shuangling-vision-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var store = new PersonalityStore(tempDir);
            store.Data.Endpoint = "https://api.example.com/v1/chat/completions";
            store.Data.Model = "vision-test-model";

            var handler = new CapturingHandler
            {
                ResponseContent = "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"{\\\"text\\\":\\\"看到你在写代码啦！\\\",\\\"emotion\\\":\\\"focused\\\",\\\"action\\\":\\\"inspect\\\",\\\"initiate\\\":true}\"}}]}"
            };
            using (var client = new HttpClient(handler))
            {
                var model = new PersonaModel(client);
                string fakeB64 = Convert.ToBase64String(new byte[] { 1, 2, 3, 4 });
                store.Data.DesktopScreenshot = true;
                var reply = await model.AnalyzeDesktopAsync(store, "前台窗口：Code — DesktopPerception.cs", fakeB64, "我在干嘛？", CancellationToken.None);

                Assert(reply.Text == "看到你在写代码啦！", "reply text mismatch");
                Assert(reply.Emotion == "focused" && reply.Action == "inspect", "reply emotion/action mismatch");
                Assert(handler.LastBody != null && handler.LastBody.Contains("\"type\":\"image_url\""), "payload should include image_url block");
                Assert(handler.LastBody.Contains("data:image/jpeg;base64," + fakeB64), "payload should include base64 JPEG data URL");

                // 测试不带截图时发纯文本
                store.Data.DesktopScreenshot = false;
                await model.AnalyzeDesktopAsync(store, "前台窗口：Code — DesktopPerception.cs", fakeB64, "看看窗口", CancellationToken.None);
                Assert(!handler.LastBody.Contains("\"type\":\"image_url\""), "text-only desktop call should not include image_url");

                // 测试空上下文被策略拒绝
                bool denied = false;
                try { await model.AnalyzeDesktopAsync(store, "", null, "test", CancellationToken.None); }
                catch (OutboundDenied) { denied = true; }
                Assert(denied, "empty desktop context must be rejected by OutboundPolicy");
            }
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }
}
