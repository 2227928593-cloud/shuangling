using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;

internal static class PinOcrTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static int Main(string[] args)
    {
        bool skipWinOcr = false;
        if (args != null)
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--skip-win-ocr", StringComparison.OrdinalIgnoreCase))
                    skipWinOcr = true;
            }
        }
        try
        {
            if (args != null && args.Length == 1 && args[0] == "--without-python")
            {
                string python, script;
                Check(!RuntimePaths.Current.TryWorker(PythonWorker.Ocr, out python, out script), "Unexpected Python fallback path");
                TestWindowsOcrFallbackAsync(new HybridLocalImageOcr()).GetAwaiter().GetResult();
                return 0;
            }
            TestJoinSelection();
            TestComputeSelection();
            TestPinTextBridgeFormatting();
            TestScreenCaptureCrop();
            TestToBitmapSourceBgr32();
            TestHybridRapidOcrAsync().GetAwaiter().GetResult();
            if (!skipWinOcr)
            {
                TestWindowsOcrFallbackAsync(new WindowsLocalImageOcr()).GetAwaiter().GetResult();
            }
            Console.WriteLine(skipWinOcr
                ? "PASS: Pin/OCR join rules, bridge formatting, Bgr32 lossless bitmap source, and RapidOCR mixed/dark/confusable accuracy (Windows OCR skipped)"
                : "PASS: Pin/OCR join rules, bridge formatting, Bgr32 lossless bitmap source, RapidOCR mixed/dark/confusable accuracy, and Windows OCR fallback");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
        finally
        {
            RapidOcrLocalImageOcr.Shutdown();
        }
    }

    private static void TestJoinSelection()
    {
        var words = new[]
        {
            new OcrWordBox("霜", 0, 0, new Rect(10, 10, 20, 20)),
            new OcrWordBox("铃", 0, 1, new Rect(32, 10, 20, 20)),
            new OcrWordBox("Hello", 0, 2, new Rect(60, 10, 48, 20)),
            new OcrWordBox("2026", 0, 3, new Rect(116, 10, 42, 20)),
            new OcrWordBox("LocalImageOcr", 1, 4, new Rect(10, 40, 120, 20)),
            new OcrWordBox(".", 1, 5, new Rect(130, 40, 6, 20)),
            new OcrWordBox("JoinSelection", 1, 6, new Rect(136, 40, 110, 20)),
            new OcrWordBox("();", 1, 7, new Rect(246, 40, 18, 20))
        };

        Check(LocalImageOcr.JoinSelection(words, new int[0]) == "", "empty selection must return empty string");
        Check(LocalImageOcr.JoinSelection(words, new[] { 3, 1, 0, 2 }) == "霜铃Hello 2026",
            "mixed CJK/English line join failed: " + LocalImageOcr.JoinSelection(words, new[] { 3, 1, 0, 2 }));
        Check(LocalImageOcr.JoinSelection(words, new[] { 4, 5, 6, 7 }) == "LocalImageOcr.JoinSelection();",
            "code punctuation join failed: " + LocalImageOcr.JoinSelection(words, new[] { 4, 5, 6, 7 }));
        Check(LocalImageOcr.JoinSelection(words, new[] { 0, 1, 4, 5, 6, 7 }) == "霜铃" + Environment.NewLine + "LocalImageOcr.JoinSelection();",
            "cross-line join failed");
    }

    private static void TestComputeSelection()
    {
        var words = new[]
        {
            new OcrWordBox("A", 0, 0, new Rect(20, 20, 20, 20)),
            new OcrWordBox("B", 0, 1, new Rect(50, 20, 20, 20)),
            new OcrWordBox("C", 1, 2, new Rect(20, 60, 20, 20)),
            new OcrWordBox("D", 1, 3, new Rect(50, 60, 20, 20))
        };

        var streamForward = LocalImageOcr.ComputeSelection(words, new System.Windows.Point(25, 25), new System.Windows.Point(25, 65));
        Check(streamForward.Count == 3 && streamForward.Contains(0) && streamForward.Contains(1) && streamForward.Contains(2),
            "forward cross-line stream selection failed");

        var streamBackward = LocalImageOcr.ComputeSelection(words, new System.Windows.Point(60, 68), new System.Windows.Point(55, 28));
        Check(streamBackward.Count == 3 && streamBackward.Contains(1) && streamBackward.Contains(2) && streamBackward.Contains(3),
            "backward cross-line stream selection failed");

        var marquee = LocalImageOcr.ComputeSelection(words, new System.Windows.Point(45, 5), new System.Windows.Point(85, 85));
        Check(marquee.Count == 2 && marquee.Contains(1) && marquee.Contains(3) && !marquee.Contains(0),
            "marquee column selection failed");
    }

    private static void TestPinTextBridgeFormatting()
    {
        Check(LocalImageOcr.FormatForChatDraft("已有草稿", "   ") == "已有草稿",
            "blank incoming chat text should keep existing draft");
        Check(LocalImageOcr.FormatForChatDraft("", "  第一行  ") == "第一行",
            "empty existing chat draft should accept trimmed incoming text");
        Check(LocalImageOcr.FormatForChatDraft("已有草稿  ", "新内容") == "已有草稿" + Environment.NewLine + "新内容",
            "existing chat draft should append on a new line");
        string chatTrunc = LocalImageOcr.FormatForChatDraft("ab", "123456", 5);
        Check(chatTrunc.Length == 5 && chatTrunc.StartsWith("ab"),
            "chat draft truncation failed: " + chatTrunc);
        string chatPair = LocalImageOcr.FormatForChatDraft("", "a\uD83D\uDE00b", 2);
        Check(chatPair == "a", "chat draft must not split UTF-16 surrogate pair");

        Check(LocalImageOcr.FormatForTodoTitle("  \r\n\t ") == "", "whitespace-only todo title must be empty");
        Check(LocalImageOcr.FormatForTodoTitle("  复习\r\n\t第一讲   笔记\n重点  ") == "复习 第一讲 笔记 重点",
            "todo title must collapse multiline whitespace into single spaces");
        string longTodo = new string('字', 250);
        Check(LocalImageOcr.FormatForTodoTitle(longTodo, 200).Length == 200,
            "todo title truncation must enforce limit");
        string todoPair = LocalImageOcr.FormatForTodoTitle("x\uD83D\uDE00y", 2);
        Check(todoPair == "x", "todo title must not split UTF-16 surrogate pair");
    }

    private static void TestScreenCaptureCrop()
    {
        using (var src = new Bitmap(100, 80, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        {
            using (var normal = ScreenCapture.Crop(src, new Rectangle(10, 10, 30, 20)))
            {
                Check(normal != null && normal.Width == 30 && normal.Height == 20, "normal crop size mismatch");
            }
            using (var clipped = ScreenCapture.Crop(src, new Rectangle(80, 60, 50, 50)))
            {
                Check(clipped != null && clipped.Width == 20 && clipped.Height == 20, "clipped crop bounds mismatch");
            }
            Check(ScreenCapture.Crop(src, new Rectangle(150, 150, 10, 10)) == null, "out-of-bounds crop must return null");
        }
    }

    private static void TestToBitmapSourceBgr32()
    {
        using (var bmp = new Bitmap(123, 77, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
        {
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(System.Drawing.Color.FromArgb(40, 80, 120));
            }
            var src = ScreenCapture.ToBitmapSource(bmp);
            Check(src.Format == PixelFormats.Bgr32, "Expected opaque Bgr32 format, got: " + src.Format);
            Check(src.PixelWidth == 123 && src.PixelHeight == 77, "BitmapSource pixel dimensions mismatch");
        }
    }

    private static string FindInstalledFont(params string[] preferred)
    {
        using (var installed = new InstalledFontCollection())
        {
            var families = installed.Families;
            for (int p = 0; p < preferred.Length; p++)
            {
                for (int i = 0; i < families.Length; i++)
                {
                    if (string.Equals(families[i].Name, preferred[p], StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(families[i].GetName(1033), preferred[p], StringComparison.OrdinalIgnoreCase))
                        return families[i].Name;
                }
            }
        }
        return null;
    }

    private static async Task TestHybridRapidOcrAsync()
    {
        var hybrid = new HybridLocalImageOcr();
        string cjkFamily = FindInstalledFont("Microsoft YaHei", "微软雅黑", "SimHei", "黑体", "SimSun", "宋体", "DengXian", "等线", "Microsoft JhengHei");
        string enFamily = FindInstalledFont("Segoe UI", "Arial", "Calibri", "Tahoma") ?? "Arial";
        string monoFamily = FindInstalledFont("Consolas", "Courier New", "Lucida Console") ?? "Courier New";
        bool hasCjk = cjkFamily != null;

        // 1. Light background: Chinese (when CJK font installed) + English + confusables
        using (var lightBmp = new Bitmap(760, 220, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(lightBmp))
            {
                g.Clear(System.Drawing.Color.White);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                using (var headerFont = new Font(hasCjk ? cjkFamily : enFamily, 26f, System.Drawing.FontStyle.Regular, GraphicsUnit.Pixel))
                using (var enFont = new Font(enFamily, 24f, System.Drawing.FontStyle.Regular, GraphicsUnit.Pixel))
                {
                    g.DrawString(hasCjk ? "霜铃 Personal Agent" : "Shuangling Personal Agent", headerFont, System.Drawing.Brushes.Black, new PointF(24f, 22f));
                    g.DrawString("Build Bill Ball Bell Illegal Intel", enFont, System.Drawing.Brushes.Black, new PointF(24f, 84f));
                    g.DrawString("B8 O0 HelloWorld_2026", enFont, System.Drawing.Brushes.Black, new PointF(24f, 142f));
                }
            }

            var lightRes = await hybrid.RecognizeAsync(lightBmp);
            if (!string.IsNullOrEmpty(lightRes.ErrorMessage) || !lightRes.LanguageTag.Contains("rapidocr"))
            {
                string pyPath, scPath;
                bool hasWorker = RuntimePaths.Current.TryWorker(PythonWorker.Ocr, out pyPath, out scPath);
                var direct = await new RapidOcrLocalImageOcr().RecognizeAsync(lightBmp);
                Check(false, "RapidOCR/Hybrid failed: hybridTag=" + lightRes.LanguageTag
                    + " hybridErr=" + lightRes.ErrorMessage
                    + " directTag=" + direct.LanguageTag
                    + " directErr=" + direct.ErrorMessage
                    + " hasWorker=" + hasWorker
                    + " root=" + (RuntimePaths.Current.Root ?? "<null>")
                    + " exe=" + RuntimePaths.Current.Executable
                    + " cjk=" + (cjkFamily ?? "<none>"));
            }
            Check(lightRes.Words.Length > 0, "Hybrid OCR returned zero words");

            var all = new List<int>(lightRes.Words.Length);
            for (int i = 0; i < lightRes.Words.Length; i++)
            {
                var r = lightRes.Words[i].Bounds;
                Check(r.X >= -1.0 && r.Y >= -1.0 && r.Right <= lightBmp.Width + 1.0 && r.Bottom <= lightBmp.Height + 1.0,
                    "RapidOCR bounding rect escaped image bounds: " + r);
                all.Add(i);
            }
            string text = LocalImageOcr.JoinSelection(lightRes.Words, all);
            string diag = " [cjk=" + (cjkFamily ?? "<none>") + ", en=" + enFamily + "] text=" + text.Replace(Environment.NewLine, " | ");
            if (hasCjk)
                Check(text.Contains("霜铃") && text.Contains("Personal Agent"), "Missing mixed header:" + diag);
            else
                Check(text.Contains("Shuangling") && text.Contains("Personal Agent"), "Missing English header:" + diag);
            Check(text.Contains("Build Bill Ball Bell") && text.IndexOf("Illegal Intel", StringComparison.OrdinalIgnoreCase) >= 0,
                "Missing spaced English l/I words:" + diag);
            Check(text.Contains("B8 O0 HelloWorld_2026"), "Confusable chars failed:" + diag);
            Console.WriteLine("RAPID_LIGHT: " + text.Replace(Environment.NewLine, " | "));
        }

        // 2. Dark background code snippet
        using (var darkBmp = new Bitmap(760, 170, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(darkBmp))
            {
                g.Clear(System.Drawing.Color.FromArgb(28, 30, 40));
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                using (var monoFont = new Font(monoFamily, 24f, System.Drawing.FontStyle.Regular, GraphicsUnit.Pixel))
                using (var textBrush = new SolidBrush(System.Drawing.Color.FromArgb(235, 240, 248)))
                {
                    g.DrawString("var B8 = InvalidInput + O0;", monoFont, textBrush, new PointF(24f, 24f));
                    g.DrawString("return LocalImageOcr.JoinSelection();", monoFont, textBrush, new PointF(24f, 92f));
                }
            }

            var darkRes = await hybrid.RecognizeAsync(darkBmp);
            Check(string.IsNullOrEmpty(darkRes.ErrorMessage), "Dark Hybrid OCR error: " + darkRes.ErrorMessage);
            var all = new List<int>(darkRes.Words.Length);
            for (int i = 0; i < darkRes.Words.Length; i++) all.Add(i);
            string darkText = LocalImageOcr.JoinSelection(darkRes.Words, all);
            Check(darkText.Contains("var") && darkText.Contains("B8") && darkText.Contains("InvalidInput"),
                "Dark line 0 failed: " + darkText);
            Check(darkText.Contains("LocalImageOcr") && darkText.Contains("JoinSelection"),
                "Dark line 1 failed: " + darkText);
            Console.WriteLine("RAPID_DARK: " + darkText.Replace(Environment.NewLine, " | "));
        }
    }

    private static async Task TestWindowsOcrFallbackAsync(ILocalImageOcr engine)
    {
        using (var bmp = new Bitmap(560, 200, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(System.Drawing.Color.FromArgb(24, 26, 36));
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                using (var zhFont = new Font("Microsoft YaHei", 28f, System.Drawing.FontStyle.Regular, GraphicsUnit.Pixel))
                using (var enFont = new Font("Segoe UI", 28f, System.Drawing.FontStyle.Regular, GraphicsUnit.Pixel))
                using (var brush = new SolidBrush(System.Drawing.Color.FromArgb(240, 242, 248)))
                {
                    g.DrawString("霜铃测试", zhFont, brush, new PointF(32f, 32f));
                    g.DrawString("Test 2026", enFont, brush, new PointF(32f, 104f));
                }
            }

            var result = await engine.RecognizeAsync(bmp);
            Check(string.IsNullOrEmpty(result.ErrorMessage), "Windows OCR returned error: " + result.ErrorMessage);
            Check(result.Words.Length > 0, "Windows OCR returned zero words");

            var all = new List<int>(result.Words.Length);
            for (int i = 0; i < result.Words.Length; i++) all.Add(i);
            string joined = LocalImageOcr.JoinSelection(result.Words, all);
            Check(joined.Contains("霜铃") && joined.Contains("Test") && joined.Contains("2026"),
                "Unexpected Windows OCR fallback text: " + joined);
            Console.WriteLine("WIN_FALLBACK: " + joined.Replace(Environment.NewLine, " | "));
        }
    }
}
