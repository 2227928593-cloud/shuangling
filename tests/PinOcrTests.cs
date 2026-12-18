using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Threading.Tasks;
using System.Windows;

internal static class PinOcrTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static int Main()
    {
        try
        {
            TestJoinSelection();
            TestComputeSelection();
            TestScreenCaptureCrop();
            TestWindowsOcrAsync().GetAwaiter().GetResult();
            Console.WriteLine("PASS: Pin/OCR join rules, selection geometry, crop bounds, and real offline Windows OCR");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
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
            new OcrWordBox("第", 1, 4, new Rect(10, 40, 20, 20)),
            new OcrWordBox("二", 1, 5, new Rect(32, 40, 20, 20)),
            new OcrWordBox("行", 1, 6, new Rect(54, 40, 20, 20))
        };

        Check(LocalImageOcr.JoinSelection(words, new int[0]) == "", "empty selection must return empty string");
        Check(LocalImageOcr.JoinSelection(words, new[] { 3, 1, 0, 2 }) == "霜铃Hello 2026",
            "mixed CJK/English line join failed: " + LocalImageOcr.JoinSelection(words, new[] { 3, 1, 0, 2 }));
        Check(LocalImageOcr.JoinSelection(words, new[] { 0, 1, 4, 5, 6 }) == "霜铃" + Environment.NewLine + "第二行",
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

    private static void TestScreenCaptureCrop()
    {
        using (var src = new Bitmap(100, 80, PixelFormat.Format32bppArgb))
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

    private static async Task TestWindowsOcrAsync()
    {
        using (var bmp = new Bitmap(560, 200, PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.White);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                using (var zhFont = new Font("Microsoft YaHei", 28f, System.Drawing.FontStyle.Regular, GraphicsUnit.Pixel))
                using (var enFont = new Font("Segoe UI", 28f, System.Drawing.FontStyle.Regular, GraphicsUnit.Pixel))
                {
                    g.DrawString("霜铃测试", zhFont, Brushes.Black, new PointF(32f, 32f));
                    g.DrawString("Test 2026", enFont, Brushes.Black, new PointF(32f, 104f));
                }
            }

            var engine = new WindowsLocalImageOcr();
            var result = await engine.RecognizeAsync(bmp);
            Check(string.IsNullOrEmpty(result.ErrorMessage), "Windows OCR returned error: " + result.ErrorMessage);
            Check(result.Words.Length > 0, "Windows OCR returned zero words");

            var all = new List<int>(result.Words.Length);
            for (int i = 0; i < result.Words.Length; i++)
            {
                var r = result.Words[i].Bounds;
                Check(r.X >= -1.0 && r.Y >= -1.0 && r.Right <= bmp.Width + 1.0 && r.Bottom <= bmp.Height + 1.0,
                    "OCR bounding rect escaped image bounds: " + r);
                all.Add(i);
            }
            string joined = LocalImageOcr.JoinSelection(result.Words, all);
            Check(joined.Contains("霜铃") && joined.Contains("Test") && joined.Contains("2026"),
                "Unexpected OCR text: " + joined);
            Console.WriteLine("OCR_TEXT: " + joined.Replace(Environment.NewLine, " | "));
        }
    }
}
