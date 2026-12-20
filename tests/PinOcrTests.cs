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

        var jsonWords = new[]
        {
            new OcrWordBox("{", 0, 0, new Rect(20, 10, 10, 18), false),
            new OcrWordBox("\"port\":", 1, 1, new Rect(52, 34, 56, 18), false),
            new OcrWordBox("8080,", 1, 2, new Rect(116, 34, 40, 18), true),
            new OcrWordBox("\"nested\":", 2, 3, new Rect(53, 58, 72, 18), false),
            new OcrWordBox("{", 2, 4, new Rect(133, 58, 10, 18), true),
            new OcrWordBox("\"ok\":", 3, 5, new Rect(84, 82, 40, 18), false),
            new OcrWordBox("true", 3, 6, new Rect(132, 82, 32, 18), true),
            new OcrWordBox("},", 4, 7, new Rect(51, 106, 16, 18), false),
            new OcrWordBox("\"afterBlank\":", 5, 8, new Rect(52, 154, 104, 18), false),
            new OcrWordBox("1", 5, 9, new Rect(164, 154, 8, 18), true),
            new OcrWordBox("}", 6, 10, new Rect(19, 178, 10, 18), false)
        };
        string formattedJson = LocalImageOcr.JoinAll(jsonWords);
        string[] jsonLines = formattedJson.Split(new[] { Environment.NewLine }, StringSplitOptions.None);
        Check(jsonLines.Length == 8, "expected blank line preserved in 8 lines, got " + jsonLines.Length + ": " + formattedJson);
        Check(jsonLines[0] == "{" && jsonLines[7] == "}", "outer braces should stay unindented: " + formattedJson);
        int indent1 = jsonLines[1].Length - jsonLines[1].TrimStart(' ').Length;
        int indent2 = jsonLines[2].Length - jsonLines[2].TrimStart(' ').Length;
        int indent3 = jsonLines[3].Length - jsonLines[3].TrimStart(' ').Length;
        int indent4 = jsonLines[4].Length - jsonLines[4].TrimStart(' ').Length;
        Check(indent1 > 0 && indent1 == indent2 && indent1 == indent4, "same-level keys should snap to identical indent: " + formattedJson);
        Check(indent3 > indent1, "nested key should have deeper indent: " + formattedJson);
        Check(jsonLines[5] == "", "expected preserved blank line at index 5, got: " + jsonLines[5]);
        Check(jsonLines[1].TrimStart(' ') == "\"port\": 8080," && jsonLines[2].TrimStart(' ') == "\"nested\": {",
            "intra-line object spacing failed: " + formattedJson);

        var tableWords = new[]
        {
            new OcrWordBox("Name", 0, 0, new Rect(20, 10, 36, 18), false),
            new OcrWordBox("Type", 0, 1, new Rect(160, 10, 36, 18), true),
            new OcrWordBox("maxRetries", 1, 2, new Rect(20, 36, 84, 18), false),
            new OcrWordBox("number", 1, 3, new Rect(160, 36, 52, 18), true)
        };
        string[] tableLines = LocalImageOcr.JoinAll(tableWords).Split(new[] { Environment.NewLine }, StringSplitOptions.None);
        Check(tableLines.Length == 2 && tableLines[0].IndexOf("Type") == tableLines[1].IndexOf("number") && tableLines[0].IndexOf("Type") >= 12,
            "wide table columns should align vertically: " + string.Join(" | ", tableLines));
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
        Check(LocalImageOcr.FormatForChatDraft("", "    \"key\": 1" + Environment.NewLine + "}") == "    \"key\": 1" + Environment.NewLine + "}",
            "multiline chat draft should preserve leading indentation on first line");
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

        // 3. Dark background indented JSON object with standalone braces, trailing '],', and blank line
        using (var jsonBmp = new Bitmap(520, 220, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(jsonBmp))
            {
                g.Clear(System.Drawing.Color.FromArgb(30, 30, 30));
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                using (var codeFont = new Font(monoFamily, 15f, System.Drawing.FontStyle.Regular, GraphicsUnit.Pixel))
                using (var textBrush = new SolidBrush(System.Drawing.Color.FromArgb(216, 220, 228)))
                {
                    string[] sample = new[]
                    {
                        "{",
                        "    \"items\": [",
                        "        { \"id\": 1, \"ok\": true }",
                        "    ],",
                        "",
                        "    \"port\": 8080",
                        "}"
                    };
                    for (int i = 0; i < sample.Length; i++)
                    {
                        if (sample[i].Length > 0)
                            g.DrawString(sample[i], codeFont, textBrush, new PointF(20f, 14f + i * 24f));
                    }
                }
            }

            var jsonRes = await hybrid.RecognizeAsync(jsonBmp);
            Check(string.IsNullOrEmpty(jsonRes.ErrorMessage), "JSON Hybrid OCR error: " + jsonRes.ErrorMessage);
            string jsonText = LocalImageOcr.JoinAll(jsonRes.Words);
            string[] outLines = jsonText.Split(new[] { Environment.NewLine }, StringSplitOptions.None);
            Check(outLines.Length == 7, "Expected 7 formatted JSON lines (including blank line), got " + outLines.Length + ": " + jsonText);
            Check(outLines[0] == "{" && outLines[6] == "}", "Standalone braces failed: " + jsonText);
            Check(outLines[3].Trim() == "],", "Trailing comma on bracket failed: " + outLines[3]);
            Check(outLines[4] == "", "Blank line inside JSON object was not preserved: " + jsonText);
            int lv1 = outLines[1].Length - outLines[1].TrimStart(' ').Length;
            int lv2 = outLines[2].Length - outLines[2].TrimStart(' ').Length;
            Check(lv1 >= 2 && lv2 > lv1, "Indentation hierarchy not preserved: " + jsonText);
            Console.WriteLine("RAPID_JSON_LAYOUT: " + jsonText.Replace(Environment.NewLine, " \\n "));
        }

        // 4. Em-dash, clipped top/bottom edge stubs, and tight ClearType uppercase strips
        using (var emBmp = new Bitmap(680, 96, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(emBmp))
            {
                g.Clear(System.Drawing.Color.White);
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                using (var f = new Font(hasCjk ? cjkFamily : enFamily, 16f, System.Drawing.FontStyle.Regular, GraphicsUnit.Pixel))
                {
                    g.DrawString(hasCjk ? "中文破折号——测试连接效果" : "Alpha——Beta", f, System.Drawing.Brushes.Black, new PointF(20f, 16f));
                    g.DrawString(hasCjk ? "计划——审核——落地" : "Plan——Review——Ship", f, System.Drawing.Brushes.Black, new PointF(20f, 48f));
                }
            }
            var emRes = await hybrid.RecognizeAsync(emBmp);
            Check(string.IsNullOrEmpty(emRes.ErrorMessage), "Em-dash OCR error: " + emRes.ErrorMessage);
            string emText = LocalImageOcr.JoinAll(emRes.Words);
            string[] emLines = emText.Split(new[] { Environment.NewLine }, StringSplitOptions.None);
            Check(emLines.Length == 2 && emLines[0].Contains("——") && emLines[1].Contains("——"),
                "Em-dash should be preserved rather than replaced by spaces: " + emText.Replace(Environment.NewLine, " | "));
            Console.WriteLine("RAPID_EMDASH: " + emText.Replace(Environment.NewLine, " | "));
        }

        using (var clipSrc = new Bitmap(680, 120, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(clipSrc))
            {
                g.Clear(System.Drawing.Color.FromArgb(24, 24, 28));
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                using (var f = new Font(hasCjk ? cjkFamily : enFamily, 15f, System.Drawing.FontStyle.Regular, GraphicsUnit.Pixel))
                using (var b = new SolidBrush(System.Drawing.Color.FromArgb(230, 232, 238)))
                {
                    g.DrawString(hasCjk ? "顶部被裁切的残行文字示例" : "TopClippedStubLineTextSample", f, b, new PointF(16f, 12f));
                    g.DrawString(hasCjk ? "中间完整正文必须完整保留" : "MiddleCompleteBodyMustSurvive", f, b, new PointF(16f, 38f));
                    g.DrawString(hasCjk ? "底部被裁切的残行文字示例" : "BottomClippedStubLineTextSample", f, b, new PointF(16f, 64f));
                }
            }
            // Slice through both top and bottom lines so only the middle line is complete
            using (var clipped = ScreenCapture.Crop(clipSrc, new Rectangle(0, 20, 680, 52)))
            {
                var clipRes = await hybrid.RecognizeAsync(clipped);
                Check(string.IsNullOrEmpty(clipRes.ErrorMessage), "Clipped edge OCR error: " + clipRes.ErrorMessage);
                string clipText = LocalImageOcr.JoinAll(clipRes.Words);
                string[] clipLines = clipText.Split(new[] { Environment.NewLine }, StringSplitOptions.None);
                Check(clipLines.Length == 1 && clipLines[0].Contains(hasCjk ? "中间完整正文" : "MiddleCompleteBody"),
                    "Clipped top/bottom edge lines should be filtered: " + clipText.Replace(Environment.NewLine, " | "));
                Console.WriteLine("RAPID_EDGE_FILTER: " + clipText);
            }
        }

        foreach (string upper in new[] { "ABCDEFGHIJKLMNOPQRSTUVWXYZ", "HTTP_STATUS_CODE", "USER_AGENT", "OUTBOUND_POLICY" })
        {
            using (var upBmp = new Bitmap(320, 26, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(upBmp))
                {
                    g.Clear(System.Drawing.Color.FromArgb(24, 24, 28));
                    g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                    using (var f = new Font(enFamily, 14f, System.Drawing.FontStyle.Regular, GraphicsUnit.Pixel))
                    using (var b = new SolidBrush(System.Drawing.Color.FromArgb(230, 232, 238)))
                    {
                        g.DrawString(upper, f, b, new PointF(8f, 4f));
                    }
                }
                var upRes = await hybrid.RecognizeAsync(upBmp);
                Check(string.IsNullOrEmpty(upRes.ErrorMessage), "Tight uppercase OCR error: " + upRes.ErrorMessage);
                string upText = LocalImageOcr.JoinAll(upRes.Words).Trim();
                Check(upText == upper, "Tight ClearType uppercase mismatch for " + upper + ": got " + upText);
            }
        }
        Console.WriteLine("RAPID_UPPER_CLEARTYPE: PASS");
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
