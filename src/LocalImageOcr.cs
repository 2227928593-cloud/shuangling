using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

internal sealed class OcrWordBox
{
    public readonly string Text;
    public readonly int LineIndex;
    public readonly int WordIndex;
    public readonly System.Windows.Rect Bounds;

    public OcrWordBox(string text, int lineIndex, int wordIndex, System.Windows.Rect bounds)
    {
        Text = text;
        LineIndex = lineIndex;
        WordIndex = wordIndex;
        Bounds = bounds;
    }
}

internal sealed class OcrRecognitionResult
{
    public readonly OcrWordBox[] Words;
    public readonly string LanguageTag;
    public readonly string ErrorMessage;

    public OcrRecognitionResult(OcrWordBox[] words, string languageTag, string errorMessage)
    {
        Words = words ?? new OcrWordBox[0];
        LanguageTag = languageTag ?? "";
        ErrorMessage = errorMessage;
    }
}

internal interface ILocalImageOcr
{
    Task<OcrRecognitionResult> RecognizeAsync(Bitmap bitmap);
}

internal static class LocalImageOcr
{
    public static System.Windows.Rect MapRect(System.Windows.Rect imageRect, double scaleX, double scaleY)
    {
        return new System.Windows.Rect(
            imageRect.X * scaleX,
            imageRect.Y * scaleY,
            imageRect.Width * scaleX,
            imageRect.Height * scaleY);
    }

    public static HashSet<int> ComputeSelection(IList<OcrWordBox> words, System.Windows.Point start, System.Windows.Point end)
    {
        var selected = new HashSet<int>();
        if (words == null || words.Count == 0) return selected;

        int startHit = HitWord(words, start, 8.0);
        int endHit = HitWord(words, end, 8.0);
        if (startHit >= 0 && endHit >= 0)
        {
            int min = Math.Min(startHit, endHit);
            int max = Math.Max(startHit, endHit);
            for (int i = min; i <= max; i++) selected.Add(i);
            return selected;
        }

        var box = new System.Windows.Rect(start, end);
        if (box.Width < 2.0 && box.Height < 2.0)
        {
            int single = startHit >= 0 ? startHit : endHit;
            if (single >= 0) selected.Add(single);
            return selected;
        }

        for (int i = 0; i < words.Count; i++)
        {
            if (box.IntersectsWith(words[i].Bounds)) selected.Add(i);
        }
        return selected;
    }

    public static int HitWord(IList<OcrWordBox> words, System.Windows.Point point, double tolerance)
    {
        if (words == null) return -1;
        int best = -1;
        double bestDist = double.MaxValue;
        for (int i = 0; i < words.Count; i++)
        {
            var r = words[i].Bounds;
            var expanded = new System.Windows.Rect(
                r.X - tolerance,
                r.Y - tolerance,
                r.Width + tolerance * 2.0,
                r.Height + tolerance * 2.0);
            if (!expanded.Contains(point)) continue;
            double cx = r.X + r.Width * 0.5;
            double cy = r.Y + r.Height * 0.5;
            double dx = point.X - cx;
            double dy = point.Y - cy;
            double dist = dx * dx + dy * dy;
            if (dist < bestDist)
            {
                bestDist = dist;
                best = i;
            }
        }
        return best;
    }

    public static string JoinSelection(IList<OcrWordBox> words, ICollection<int> selectedIndices)
    {
        if (words == null || words.Count == 0 || selectedIndices == null || selectedIndices.Count == 0) return "";
        var ordered = new List<int>(selectedIndices.Count);
        foreach (int idx in selectedIndices)
        {
            if (idx >= 0 && idx < words.Count) ordered.Add(idx);
        }
        if (ordered.Count == 0) return "";
        ordered.Sort();

        var sb = new StringBuilder();
        int prevLine = -1;
        string prevText = null;
        for (int i = 0; i < ordered.Count; i++)
        {
            var word = words[ordered[i]];
            if (string.IsNullOrEmpty(word.Text)) continue;
            if (prevLine != -1 && word.LineIndex != prevLine)
            {
                sb.Append(Environment.NewLine);
            }
            else if (prevText != null && NeedsSpace(prevText, word.Text))
            {
                sb.Append(' ');
            }
            sb.Append(word.Text);
            prevLine = word.LineIndex;
            prevText = word.Text;
        }
        return sb.ToString();
    }

    private static bool NeedsSpace(string left, string right)
    {
        if (string.IsNullOrEmpty(left) || string.IsNullOrEmpty(right)) return false;
        return !IsCjkOrFullWidth(left[left.Length - 1]) && !IsCjkOrFullWidth(right[0]);
    }

    private static bool IsCjkOrFullWidth(char c)
    {
        return (c >= 0x4E00 && c <= 0x9FFF) ||
               (c >= 0x3400 && c <= 0x4DBF) ||
               (c >= 0x3000 && c <= 0x303F) ||
               (c >= 0xFF00 && c <= 0xFFEF);
    }
}

internal sealed class WindowsLocalImageOcr : ILocalImageOcr
{
    public Task<OcrRecognitionResult> RecognizeAsync(Bitmap bitmap)
    {
        if (bitmap == null || bitmap.Width <= 0 || bitmap.Height <= 0)
            return Task.FromResult(new OcrRecognitionResult(new OcrWordBox[0], "", "图片为空，无法识别。"));

        int width;
        int height;
        double scale;
        byte[] bgra;
        try
        {
            bgra = ExtractWorkPixels(bitmap, out width, out height, out scale);
        }
        catch (Exception)
        {
            return Task.FromResult(new OcrRecognitionResult(new OcrWordBox[0], "", "无法读取图片像素进行识别。"));
        }

        return Task.Run(async delegate {
            try
            {
                var engine = CreateEngine();
                if (engine == null)
                    return new OcrRecognitionResult(new OcrWordBox[0], "", "当前系统未安装可用的 Windows OCR 语言包。");

                using (var softwareBitmap = new SoftwareBitmap(BitmapPixelFormat.Bgra8, width, height, BitmapAlphaMode.Ignore))
                using (var writer = new DataWriter())
                {
                    writer.WriteBytes(bgra);
                    softwareBitmap.CopyFromBuffer(writer.DetachBuffer());
                    var result = await AsTask(engine.RecognizeAsync(softwareBitmap)).ConfigureAwait(false);
                    var boxes = new List<OcrWordBox>();
                    int lineIdx = 0;
                    int wordIdx = 0;
                    if (result != null && result.Lines != null)
                    {
                        foreach (var line in result.Lines)
                        {
                            if (line.Words != null)
                            {
                                foreach (var word in line.Words)
                                {
                                    var r = word.BoundingRect;
                                    var bounds = new System.Windows.Rect(
                                        r.X / scale,
                                        r.Y / scale,
                                        Math.Max(1.0, r.Width / scale),
                                        Math.Max(1.0, r.Height / scale));
                                    boxes.Add(new OcrWordBox(word.Text, lineIdx, wordIdx++, bounds));
                                }
                            }
                            lineIdx++;
                        }
                    }
                    string tag = engine.RecognizerLanguage != null ? engine.RecognizerLanguage.LanguageTag : "";
                    return new OcrRecognitionResult(boxes.ToArray(), tag, null);
                }
            }
            catch (Exception)
            {
                return new OcrRecognitionResult(new OcrWordBox[0], "", "本地文字识别失败，请确认系统 OCR 组件可用。");
            }
        });
    }

    private static Task<T> AsTask<T>(IAsyncOperation<T> operation)
    {
        var tcs = new TaskCompletionSource<T>();
        operation.Completed = delegate(IAsyncOperation<T> op, AsyncStatus status) {
            if (status == AsyncStatus.Completed)
            {
                try { tcs.TrySetResult(op.GetResults()); }
                catch (Exception ex) { tcs.TrySetException(ex); }
            }
            else if (status == AsyncStatus.Canceled)
            {
                tcs.TrySetCanceled();
            }
            else
            {
                tcs.TrySetException(op.ErrorCode ?? new InvalidOperationException("OCR operation failed."));
            }
        };
        return tcs.Task;
    }

    private static OcrEngine CreateEngine()
    {
        var zh = new Language("zh-Hans-CN");
        if (OcrEngine.IsLanguageSupported(zh))
        {
            var engine = OcrEngine.TryCreateFromLanguage(zh);
            if (engine != null) return engine;
        }
        return OcrEngine.TryCreateFromUserProfileLanguages();
    }

    private static byte[] ExtractWorkPixels(Bitmap source, out int width, out int height, out double scale)
    {
        uint maxDim = OcrEngine.MaxImageDimension;
        bool upscale = source.Width < 1200 && source.Height < 900 &&
                       source.Width * 2 <= (int)maxDim && source.Height * 2 <= (int)maxDim;
        scale = upscale ? 2.0 : 1.0;
        width = upscale ? source.Width * 2 : source.Width;
        height = upscale ? source.Height * 2 : source.Height;

        Bitmap work = null;
        bool ownsWork = false;
        try
        {
            if (!upscale && source.PixelFormat == PixelFormat.Format32bppArgb)
            {
                work = source;
            }
            else
            {
                work = new Bitmap(width, height, PixelFormat.Format32bppArgb);
                ownsWork = true;
                using (var g = Graphics.FromImage(work))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    g.DrawImage(source, 0, 0, width, height);
                }
            }

            var rect = new Rectangle(0, 0, width, height);
            var data = work.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                int rowBytes = width * 4;
                var buffer = new byte[rowBytes * height];
                for (int y = 0; y < height; y++)
                {
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), buffer, y * rowBytes, rowBytes);
                }
                return buffer;
            }
            finally
            {
                work.UnlockBits(data);
            }
        }
        finally
        {
            if (ownsWork && work != null) work.Dispose();
        }
    }
}
