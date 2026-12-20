using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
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
    public readonly bool? HasLeadingSpace;

    public OcrWordBox(string text, int lineIndex, int wordIndex, System.Windows.Rect bounds)
        : this(text, lineIndex, wordIndex, bounds, null)
    {
    }

    public OcrWordBox(string text, int lineIndex, int wordIndex, System.Windows.Rect bounds, bool? hasLeadingSpace)
    {
        Text = text;
        LineIndex = lineIndex;
        WordIndex = wordIndex;
        Bounds = bounds;
        HasLeadingSpace = hasLeadingSpace;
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

    public static string JoinAll(IList<OcrWordBox> words)
    {
        if (words == null || words.Count == 0) return "";
        var all = new List<int>(words.Count);
        for (int i = 0; i < words.Count; i++) all.Add(i);
        return JoinSelection(words, all);
    }

    private sealed class LineGroup
    {
        public int LineIndex;
        public double MinTop = double.MaxValue;
        public double MaxBottom = double.MinValue;
        public double CenterY;
        public readonly List<OcrWordBox> Words = new List<OcrWordBox>();
    }

    private sealed class XCluster
    {
        public readonly List<double> Values = new List<double>();
        public double Mean;
    }

    public static string JoinSelection(IList<OcrWordBox> words, ICollection<int> selectedIndices)
    {
        if (words == null || words.Count == 0 || selectedIndices == null || selectedIndices.Count == 0) return "";
        var ordered = new List<int>(selectedIndices.Count);
        foreach (int idx in selectedIndices)
        {
            if (idx >= 0 && idx < words.Count && !string.IsNullOrEmpty(words[idx].Text))
                ordered.Add(idx);
        }
        if (ordered.Count == 0) return "";
        ordered.Sort();

        var selectedLines = BuildLineGroups(words, ordered);
        if (selectedLines.Count == 0) return "";

        var allIndices = new List<int>(words.Count);
        for (int i = 0; i < words.Count; i++)
        {
            if (!string.IsNullOrEmpty(words[i].Text)) allIndices.Add(i);
        }
        var docLines = BuildLineGroups(words, allIndices);

        var heights = new List<double>(allIndices.Count);
        var asciiCharWidths = new List<double>();
        for (int i = 0; i < allIndices.Count; i++)
        {
            var w = words[allIndices[i]];
            if (w.Bounds.Height > 0.0) heights.Add(w.Bounds.Height);
            if (w.Text.Length >= 2 && IsPureVisibleAscii(w.Text) && w.Bounds.Width > 0.0)
                asciiCharWidths.Add(w.Bounds.Width / w.Text.Length);
        }

        double medH = Percentile(heights, 0.5, 18.0);
        double asciiW = Percentile(asciiCharWidths, 0.5, medH * 0.48);

        var spGaps = new List<double>();
        var lineSteps = new List<double>();
        for (int l = 0; l < docLines.Count; l++)
        {
            var lw = docLines[l].Words;
            for (int i = 1; i < lw.Count; i++)
            {
                var prev = lw[i - 1];
                var cur = lw[i];
                bool expectsSpace = cur.HasLeadingSpace.HasValue
                    ? cur.HasLeadingSpace.Value
                    : NeedsSpace(prev.Text, cur.Text);
                if (!expectsSpace) continue;
                double gap = cur.Bounds.Left - prev.Bounds.Right;
                if (gap >= 1.0 && gap <= medH * 1.1) spGaps.Add(gap);
            }
            if (l > 0)
            {
                double step = docLines[l].CenterY - docLines[l - 1].CenterY;
                if (step > 0.0) lineSteps.Add(step);
            }
        }

        double rawSp = spGaps.Count > 0 ? Percentile(spGaps, 0.5, asciiW * 0.75) + 0.6 : asciiW * 0.75;
        double spaceW = Math.Max(2.5, Math.Min(medH * 0.8, Math.Max(rawSp, asciiW * 0.52)));
        double colW = Math.Max(3.0, asciiW * 0.85);
        double baseStep = Math.Max(medH * 1.05, Percentile(lineSteps, 0.35, medH * 1.3));

        var firstXs = new List<double>(selectedLines.Count);
        for (int l = 0; l < selectedLines.Count; l++)
            firstXs.Add(selectedLines[l].Words[0].Bounds.Left);
        firstXs.Sort();

        var clusters = new List<XCluster>();
        double clusterTol = Math.Max(spaceW * 0.85, medH * 0.22);
        for (int i = 0; i < firstXs.Count; i++)
        {
            double x = firstXs[i];
            if (clusters.Count > 0 && Math.Abs(x - clusters[clusters.Count - 1].Mean) <= clusterTol)
            {
                var last = clusters[clusters.Count - 1];
                last.Values.Add(x);
                double sum = 0.0;
                for (int k = 0; k < last.Values.Count; k++) sum += last.Values[k];
                last.Mean = sum / last.Values.Count;
            }
            else
            {
                var c = new XCluster { Mean = x };
                c.Values.Add(x);
                clusters.Add(c);
            }
        }

        double minLeft = clusters[0].Mean;
        bool multiLine = selectedLines.Count > 1;
        double wideGapThresh = Math.Max(spaceW * 2.4, medH * 0.75);

        var sb = new StringBuilder();
        for (int l = 0; l < selectedLines.Count; l++)
        {
            var line = selectedLines[l];
            if (l > 0)
            {
                sb.Append(Environment.NewLine);
                var prevLine = selectedLines[l - 1];
                double dy = line.CenterY - prevLine.CenterY;
                double vGap = line.MinTop - prevLine.MaxBottom;
                if (dy >= baseStep * 1.65 && vGap >= medH * 0.55)
                {
                    int extraBlanks = Math.Min(2, Math.Max(1, (int)Math.Round(dy / baseStep) - 1));
                    for (int b = 0; b < extraBlanks; b++) sb.Append(Environment.NewLine);
                }
            }

            int curCols = 0;
            var lw = line.Words;
            if (multiLine)
            {
                double snappedX = SnapToCluster(lw[0].Bounds.Left, clusters);
                double dx = snappedX - minLeft;
                if (dx >= Math.Max(spaceW * 1.4, medH * 0.25))
                {
                    int indent = Math.Min(32, (int)Math.Round(dx / spaceW));
                    if (indent > 0)
                    {
                        sb.Append(' ', indent);
                        curCols += indent;
                    }
                }
            }

            for (int i = 0; i < lw.Count; i++)
            {
                var word = lw[i];
                if (i > 0)
                {
                    var prev = lw[i - 1];
                    double gap = word.Bounds.Left - prev.Bounds.Right;
                    bool allowWideGap = !word.HasLeadingSpace.HasValue || word.HasLeadingSpace.Value;
                    if (allowWideGap && gap >= wideGapThresh)
                    {
                        int targetCol = (int)Math.Round((word.Bounds.Left - minLeft) / colW);
                        int padSpaces = Math.Max(2, Math.Min(24, targetCol - curCols));
                        sb.Append(' ', padSpaces);
                        curCols += padSpaces;
                    }
                    else if (word.HasLeadingSpace.HasValue)
                    {
                        if (word.HasLeadingSpace.Value)
                        {
                            sb.Append(' ');
                            curCols += 1;
                        }
                    }
                    else
                    {
                        bool asciiGapSpace = gap >= medH * 0.18
                            && !IsCjkOrFullWidth(prev.Text[prev.Text.Length - 1])
                            && !IsCjkOrFullWidth(word.Text[0]);
                        if (NeedsSpace(prev.Text, word.Text) || asciiGapSpace)
                        {
                            sb.Append(' ');
                            curCols += 1;
                        }
                    }
                }
                sb.Append(word.Text);
                curCols += GetDisplayWidth(word.Text);
            }
        }
        return sb.ToString();
    }

    private static List<LineGroup> BuildLineGroups(IList<OcrWordBox> words, List<int> sortedIndices)
    {
        var map = new Dictionary<int, LineGroup>();
        var order = new List<int>();
        for (int i = 0; i < sortedIndices.Count; i++)
        {
            var w = words[sortedIndices[i]];
            LineGroup grp;
            if (!map.TryGetValue(w.LineIndex, out grp))
            {
                grp = new LineGroup { LineIndex = w.LineIndex };
                map[w.LineIndex] = grp;
                order.Add(w.LineIndex);
            }
            grp.Words.Add(w);
            if (w.Bounds.Top < grp.MinTop) grp.MinTop = w.Bounds.Top;
            if (w.Bounds.Bottom > grp.MaxBottom) grp.MaxBottom = w.Bounds.Bottom;
        }
        order.Sort();
        var result = new List<LineGroup>(order.Count);
        for (int i = 0; i < order.Count; i++)
        {
            var grp = map[order[i]];
            grp.CenterY = (grp.MinTop + grp.MaxBottom) * 0.5;
            grp.Words.Sort(delegate(OcrWordBox a, OcrWordBox b) {
                int cmp = a.Bounds.Left.CompareTo(b.Bounds.Left);
                return cmp != 0 ? cmp : a.WordIndex.CompareTo(b.WordIndex);
            });
            result.Add(grp);
        }
        return result;
    }

    private static double SnapToCluster(double x, List<XCluster> clusters)
    {
        double best = clusters[0].Mean;
        double bestDist = Math.Abs(x - best);
        for (int i = 1; i < clusters.Count; i++)
        {
            double d = Math.Abs(x - clusters[i].Mean);
            if (d < bestDist)
            {
                bestDist = d;
                best = clusters[i].Mean;
            }
        }
        return best;
    }

    private static double Percentile(List<double> values, double p, double fallback)
    {
        if (values == null || values.Count == 0) return fallback;
        values.Sort();
        double pos = (values.Count - 1) * Math.Max(0.0, Math.Min(1.0, p));
        int lo = (int)Math.Floor(pos);
        int hi = (int)Math.Ceiling(pos);
        if (lo == hi) return values[lo];
        double frac = pos - lo;
        return values[lo] * (1.0 - frac) + values[hi] * frac;
    }

    private static bool IsPureVisibleAscii(string s)
    {
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c <= 0x20 || c >= 0x7F) return false;
        }
        return true;
    }

    private static int GetDisplayWidth(string s)
    {
        int cols = 0;
        for (int i = 0; i < s.Length; i++)
            cols += IsCjkOrFullWidth(s[i]) ? 2 : 1;
        return cols;
    }

    private static bool NeedsSpace(string left, string right)
    {
        if (string.IsNullOrEmpty(left) || string.IsNullOrEmpty(right)) return false;
        char lc = left[left.Length - 1];
        char rc = right[0];
        if (IsCjkOrFullWidth(lc) || IsCjkOrFullWidth(rc)) return false;
        if (IsLeftNoSpacePunct(lc) || IsRightNoSpacePunct(rc)) return false;
        if (lc == '.' && IsAsciiIdentifierChar(rc)) return false;
        if (rc == '(' && (IsAsciiIdentifierChar(lc) || lc == ')')) return false;
        return true;
    }

    private static bool IsAsciiIdentifierChar(char c)
    {
        return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_';
    }

    private static bool IsLeftNoSpacePunct(char c)
    {
        return c == '(' || c == '[' || c == '{' || c == '/' || c == '\\' || c == '_' || c == '\'' || c == '"' || c == '\u2014';
    }

    private static bool IsRightNoSpacePunct(char c)
    {
        return c == '.' || c == ',' || c == ':' || c == ';' || c == ')' || c == ']' || c == '}'
            || c == '/' || c == '\\' || c == '_' || c == '?' || c == '!' || c == '%' || c == '\'' || c == '"' || c == '\u2014';
    }

    internal static string FormatForChatDraft(string existing, string incoming, int maxLength = 1000)
    {
        if (string.IsNullOrWhiteSpace(incoming)) return existing ?? "";
        bool hasNewLine = incoming.IndexOf('\n') >= 0 || incoming.IndexOf('\r') >= 0;
        string cleaned = hasNewLine
            ? incoming.TrimStart('\r', '\n').TrimEnd()
            : incoming.Trim();
        if (cleaned.Length == 0) return existing ?? "";
        string combined = string.IsNullOrWhiteSpace(existing)
            ? cleaned
            : existing.TrimEnd() + Environment.NewLine + cleaned;
        return SafeTruncate(combined, maxLength);
    }

    internal static string FormatForTodoTitle(string incoming, int maxLength = 200)
    {
        if (string.IsNullOrWhiteSpace(incoming)) return "";
        var sb = new StringBuilder(incoming.Length);
        bool pendingSpace = false;
        for (int i = 0; i < incoming.Length; i++)
        {
            char c = incoming[i];
            if (char.IsWhiteSpace(c))
            {
                if (sb.Length > 0) pendingSpace = true;
            }
            else
            {
                if (pendingSpace)
                {
                    sb.Append(' ');
                    pendingSpace = false;
                }
                sb.Append(c);
            }
        }
        return SafeTruncate(sb.ToString().Trim(), maxLength);
    }

    private static string SafeTruncate(string text, int maxLength)
    {
        if (maxLength <= 0 || text.Length <= maxLength) return text;
        int length = maxLength;
        if (char.IsHighSurrogate(text[length - 1])) length--;
        return text.Substring(0, length);
    }

    private static bool IsCjkOrFullWidth(char c)
    {
        return (c >= 0x4E00 && c <= 0x9FFF) ||
               (c >= 0x3400 && c <= 0x4DBF) ||
               (c >= 0x3000 && c <= 0x303F) ||
               (c >= 0xFF00 && c <= 0xFFEF);
    }
}

internal sealed class RapidOcrLocalImageOcr : ILocalImageOcr
{
    private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
    private static readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);
    private static Process worker;
    private static bool warmedUp;

    public static void Shutdown()
    {
        var old = Interlocked.Exchange(ref worker, null);
        warmedUp = false;
        if (old == null) return;
        try
        {
            byte[] quitBytes = Utf8.GetBytes("{\"cmd\":\"quit\"}\n");
            old.StandardInput.BaseStream.Write(quitBytes, 0, quitBytes.Length);
            old.StandardInput.BaseStream.Flush();
            old.StandardInput.Close();
            if (!old.WaitForExit(600)) KillProcess(old);
        }
        catch (Exception)
        {
            KillProcess(old);
        }
        finally
        {
            old.Dispose();
        }
    }

    public async Task<OcrRecognitionResult> RecognizeAsync(Bitmap bitmap)
    {
        if (bitmap == null || bitmap.Width <= 0 || bitmap.Height <= 0)
            return new OcrRecognitionResult(new OcrWordBox[0], "", "图片为空，无法识别。");

        string pythonExe;
        string scriptPath;
        if (!RuntimePaths.Current.TryWorker(PythonWorker.Ocr, out pythonExe, out scriptPath))
            return new OcrRecognitionResult(new OcrWordBox[0], "", "本地 RapidOCR 环境未就绪。");

        string pngBase64;
        try
        {
            using (var ms = new MemoryStream())
            {
                bitmap.Save(ms, ImageFormat.Png);
                pngBase64 = Convert.ToBase64String(ms.ToArray());
            }
        }
        catch (Exception)
        {
            return new OcrRecognitionResult(new OcrWordBox[0], "", "无法编码图片用于识别。");
        }

        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            Process proc = EnsureWorker(pythonExe, scriptPath);
            int timeoutMs = warmedUp ? 15000 : 25000;
            string requestLine = "{\"png_base64\":\"" + pngBase64 + "\"}\n";
            byte[] requestBytes = Utf8.GetBytes(requestLine);

            await proc.StandardInput.BaseStream.WriteAsync(requestBytes, 0, requestBytes.Length).ConfigureAwait(false);
            await proc.StandardInput.BaseStream.FlushAsync().ConfigureAwait(false);

            var readTask = proc.StandardOutput.ReadLineAsync();
            if (await Task.WhenAny(readTask, Task.Delay(timeoutMs)).ConfigureAwait(false) != readTask)
            {
                ResetWorker(proc);
                return new OcrRecognitionResult(new OcrWordBox[0], "", "本地 RapidOCR 识别超时。");
            }

            string responseLine = await readTask.ConfigureAwait(false);
            if (string.IsNullOrEmpty(responseLine))
            {
                ResetWorker(proc);
                return new OcrRecognitionResult(new OcrWordBox[0], "", "本地 RapidOCR 进程未返回结果。");
            }

            warmedUp = true;
            return ParseWorkerResponse(responseLine);
        }
        catch (Exception ex)
        {
            ResetWorker(worker);
            return new OcrRecognitionResult(new OcrWordBox[0], "", "本地 RapidOCR 调用失败：" + ex.Message);
        }
        finally
        {
            Gate.Release();
        }
    }

    private static OcrRecognitionResult ParseWorkerResponse(string jsonLine)
    {
        var serializer = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 };
        var root = serializer.Deserialize<Dictionary<string, object>>(jsonLine);
        if (root == null)
            return new OcrRecognitionResult(new OcrWordBox[0], "", "本地 RapidOCR 返回格式无效。");

        object okObj;
        bool ok = root.TryGetValue("ok", out okObj) && okObj is bool && (bool)okObj;
        if (!ok)
        {
            object errObj;
            string err = root.TryGetValue("error", out errObj) && errObj != null
                ? errObj.ToString()
                : "本地 RapidOCR 识别失败。";
            return new OcrRecognitionResult(new OcrWordBox[0], "", err);
        }

        object engineObj;
        string engineTag = root.TryGetValue("engine", out engineObj) && engineObj != null
            ? engineObj.ToString()
            : "rapidocr";

        var boxes = new List<OcrWordBox>();
        object wordsObj;
        var rawWords = root.TryGetValue("words", out wordsObj) ? wordsObj as System.Collections.IList : null;
        if (rawWords != null)
        {
            int idx = 0;
            for (int i = 0; i < rawWords.Count; i++)
            {
                var item = rawWords[i] as Dictionary<string, object>;
                if (item == null) continue;
                string text = GetString(item, "text");
                if (string.IsNullOrEmpty(text)) continue;
                int line = GetInt(item, "line");
                double x = GetDouble(item, "x");
                double y = GetDouble(item, "y");
                double w = Math.Max(1.0, GetDouble(item, "w"));
                double h = Math.Max(1.0, GetDouble(item, "h"));
                bool? sp = GetNullableBool(item, "sp");
                boxes.Add(new OcrWordBox(text, line, idx++, new System.Windows.Rect(x, y, w, h), sp));
            }
        }
        return new OcrRecognitionResult(boxes.ToArray(), engineTag, null);
    }

    private static Process EnsureWorker(string pythonExe, string scriptPath)
    {
        if (worker != null && !worker.HasExited) return worker;
        ResetWorker(worker);

        var start = new ProcessStartInfo(pythonExe, "-I -B -X utf8 \"" + scriptPath + "\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = RuntimePaths.Current.Root,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Utf8,
            StandardErrorEncoding = Utf8
        };
        CopyEnvIfPresent(start, "SystemRoot");
        CopyEnvIfPresent(start, "PATH");
        CopyEnvIfPresent(start, "TEMP");
        CopyEnvIfPresent(start, "TMP");
        start.EnvironmentVariables["OMP_NUM_THREADS"] = "2";
        start.EnvironmentVariables["OPENBLAS_NUM_THREADS"] = "2";
        start.EnvironmentVariables["MKL_NUM_THREADS"] = "2";

        var proc = new Process { StartInfo = start };
        proc.ErrorDataReceived += delegate { };
        proc.Start();
        proc.BeginErrorReadLine();
        worker = proc;
        warmedUp = false;
        return proc;
    }

    private static void CopyEnvIfPresent(ProcessStartInfo start, string key)
    {
        string value = Environment.GetEnvironmentVariable(key);
        if (!string.IsNullOrEmpty(value))
            start.EnvironmentVariables[key] = value;
    }

    private static void ResetWorker(Process target)
    {
        if (target == null) return;
        if (ReferenceEquals(worker, target))
        {
            worker = null;
            warmedUp = false;
        }
        KillProcess(target);
        target.Dispose();
    }

    private static void KillProcess(Process proc)
    {
        try
        {
            if (!proc.HasExited) proc.Kill();
        }
        catch (Exception) { }
    }

    private static string GetString(Dictionary<string, object> dict, string key)
    {
        object val;
        return dict.TryGetValue(key, out val) && val != null ? val.ToString() : "";
    }

    private static int GetInt(Dictionary<string, object> dict, string key)
    {
        object val;
        if (!dict.TryGetValue(key, out val) || val == null) return 0;
        return Convert.ToInt32(val);
    }

    private static double GetDouble(Dictionary<string, object> dict, string key)
    {
        object val;
        if (!dict.TryGetValue(key, out val) || val == null) return 0.0;
        return Convert.ToDouble(val);
    }

    private static bool? GetNullableBool(Dictionary<string, object> dict, string key)
    {
        object val;
        if (!dict.TryGetValue(key, out val) || val == null) return null;
        if (val is bool) return (bool)val;
        return Convert.ToBoolean(val);
    }
}

internal sealed class WindowsLocalImageOcr : ILocalImageOcr
{
    private const int PaddingPx = 24;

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

        int origW = bitmap.Width;
        int origH = bitmap.Height;
        return Task.Run(async delegate {
            try
            {
                var zhEngine = CreateChineseEngine();
                var enEngine = CreateEnglishEngine();
                var primaryEngine = zhEngine ?? enEngine ?? OcrEngine.TryCreateFromUserProfileLanguages();
                if (primaryEngine == null)
                    return new OcrRecognitionResult(new OcrWordBox[0], "", "当前系统未安装可用的 Windows OCR 语言包。");

                using (var softwareBitmap = new SoftwareBitmap(BitmapPixelFormat.Bgra8, width, height, BitmapAlphaMode.Ignore))
                using (var writer = new DataWriter())
                {
                    writer.WriteBytes(bgra);
                    softwareBitmap.CopyFromBuffer(writer.DetachBuffer());

                    var zhLines = await RecognizeLinesAsync(primaryEngine, softwareBitmap, scale, origW, origH).ConfigureAwait(false);
                    if (zhEngine != null && enEngine != null && !string.Equals(primaryEngine.RecognizerLanguage.LanguageTag, enEngine.RecognizerLanguage.LanguageTag, StringComparison.OrdinalIgnoreCase))
                    {
                        var enLines = await RecognizeLinesAsync(enEngine, softwareBitmap, scale, origW, origH).ConfigureAwait(false);
                        zhLines = MergeEnglishFallbackLines(zhLines, enLines);
                    }

                    var boxes = FlattenLines(zhLines);
                    string tag = primaryEngine.RecognizerLanguage != null
                        ? "windows-" + primaryEngine.RecognizerLanguage.LanguageTag
                        : "windows-ocr";
                    return new OcrRecognitionResult(boxes, tag, null);
                }
            }
            catch (Exception)
            {
                return new OcrRecognitionResult(new OcrWordBox[0], "", "本地文字识别失败，请确认系统 OCR 组件可用。");
            }
        });
    }

    private sealed class TempLine
    {
        public double MinY;
        public double MaxY;
        public double CenterY;
        public readonly List<OcrWordBox> Words = new List<OcrWordBox>();
        public string JoinedText;
    }

    private static async Task<List<TempLine>> RecognizeLinesAsync(OcrEngine engine, SoftwareBitmap bmp, double scale, int origW, int origH)
    {
        var result = await AsTask(engine.RecognizeAsync(bmp)).ConfigureAwait(false);
        var lines = new List<TempLine>();
        if (result == null || result.Lines == null) return lines;

        int lineIdx = 0;
        int wordIdx = 0;
        foreach (var line in result.Lines)
        {
            if (line.Words == null || line.Words.Count == 0) continue;
            var tl = new TempLine { MinY = double.MaxValue, MaxY = double.MinValue };
            foreach (var word in line.Words)
            {
                var r = word.BoundingRect;
                double x = Math.Max(0.0, Math.Min((double)origW, (r.X - PaddingPx) / scale));
                double y = Math.Max(0.0, Math.Min((double)origH, (r.Y - PaddingPx) / scale));
                double right = Math.Max(x + 1.0, Math.Min((double)origW, (r.X + r.Width - PaddingPx) / scale));
                double bottom = Math.Max(y + 1.0, Math.Min((double)origH, (r.Y + r.Height - PaddingPx) / scale));
                var bounds = new System.Windows.Rect(x, y, Math.Max(1.0, right - x), Math.Max(1.0, bottom - y));
                tl.MinY = Math.Min(tl.MinY, bounds.Top);
                tl.MaxY = Math.Max(tl.MaxY, bounds.Bottom);
                tl.Words.Add(new OcrWordBox(word.Text, lineIdx, wordIdx++, bounds));
            }
            if (tl.Words.Count > 0)
            {
                tl.CenterY = (tl.MinY + tl.MaxY) * 0.5;
                tl.JoinedText = LocalImageOcr.JoinAll(tl.Words);
                lines.Add(tl);
                lineIdx++;
            }
        }
        return MergeSameRowLines(lines);
    }

    private static List<TempLine> MergeSameRowLines(List<TempLine> rawLines)
    {
        if (rawLines.Count <= 1) return rawLines;
        rawLines.Sort(delegate(TempLine a, TempLine b) {
            int cmp = a.CenterY.CompareTo(b.CenterY);
            if (cmp != 0) return cmp;
            return a.Words[0].Bounds.Left.CompareTo(b.Words[0].Bounds.Left);
        });

        var grouped = new List<TempLine>();
        for (int i = 0; i < rawLines.Count; i++)
        {
            var item = rawLines[i];
            double itemH = Math.Max(1.0, item.MaxY - item.MinY);
            bool placed = false;
            for (int j = 0; j < grouped.Count; j++)
            {
                var row = grouped[j];
                double rowH = Math.Max(1.0, row.MaxY - row.MinY);
                double maxH = Math.Max(rowH, itemH);
                double overlap = Math.Min(row.MaxY, item.MaxY) - Math.Max(row.MinY, item.MinY);
                if (Math.Abs(item.CenterY - row.CenterY) <= Math.Max(6.0, 0.50 * maxH) ||
                    (overlap >= 0.55 * Math.Min(rowH, itemH) && Math.Abs(item.CenterY - row.CenterY) <= 0.68 * maxH))
                {
                    row.Words.AddRange(item.Words);
                    row.MinY = Math.Min(row.MinY, item.MinY);
                    row.MaxY = Math.Max(row.MaxY, item.MaxY);
                    row.CenterY = (row.MinY + row.MaxY) * 0.5;
                    placed = true;
                    break;
                }
            }
            if (!placed) grouped.Add(item);
        }

        grouped.Sort(delegate(TempLine a, TempLine b) { return a.CenterY.CompareTo(b.CenterY); });
        int wordIdx = 0;
        for (int lineIdx = 0; lineIdx < grouped.Count; lineIdx++)
        {
            var row = grouped[lineIdx];
            row.Words.Sort(delegate(OcrWordBox a, OcrWordBox b) { return a.Bounds.Left.CompareTo(b.Bounds.Left); });
            for (int k = 0; k < row.Words.Count; k++)
            {
                var w = row.Words[k];
                row.Words[k] = new OcrWordBox(w.Text, lineIdx, wordIdx++, w.Bounds, w.HasLeadingSpace);
            }
            row.JoinedText = LocalImageOcr.JoinAll(row.Words);
        }
        return grouped;
    }

    private static List<TempLine> MergeEnglishFallbackLines(List<TempLine> zhLines, List<TempLine> enLines)
    {
        if (enLines.Count == 0) return zhLines;
        if (zhLines.Count == 0) return enLines;

        var merged = new List<TempLine>(zhLines.Count);
        for (int i = 0; i < zhLines.Count; i++)
        {
            var zh = zhLines[i];
            TempLine match = null;
            double bestOverlap = 0.0;
            for (int j = 0; j < enLines.Count; j++)
            {
                var en = enLines[j];
                double top = Math.Max(zh.MinY, en.MinY);
                double bottom = Math.Min(zh.MaxY, en.MaxY);
                double overlap = bottom - top;
                if (overlap > bestOverlap)
                {
                    bestOverlap = overlap;
                    match = en;
                }
            }

            if (match != null && ShouldPreferEnglishLine(zh.JoinedText, match.JoinedText))
                merged.Add(match);
            else
                merged.Add(zh);
        }
        return merged;
    }

    private static bool ShouldPreferEnglishLine(string zhText, string enText)
    {
        if (string.IsNullOrWhiteSpace(enText)) return false;
        int asciiLetters = 0;
        int cjkCount = 0;
        for (int i = 0; i < zhText.Length; i++)
        {
            char c = zhText[i];
            if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z')) asciiLetters++;
            else if (c >= 0x4E00 && c <= 0x9FFF) cjkCount++;
        }
        if (asciiLetters == 0 || cjkCount > 2) return false;

        int enAlnum = 0;
        for (int i = 0; i < enText.Length; i++)
        {
            char c = enText[i];
            if (c > 0x7F) return false;
            if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')) enAlnum++;
        }
        return enAlnum >= Math.Max(3, asciiLetters);
    }

    private static OcrWordBox[] FlattenLines(List<TempLine> lines)
    {
        var list = new List<OcrWordBox>();
        int wordIdx = 0;
        for (int lineIdx = 0; lineIdx < lines.Count; lineIdx++)
        {
            var lineWords = lines[lineIdx].Words;
            for (int j = 0; j < lineWords.Count; j++)
            {
                var w = lineWords[j];
                list.Add(new OcrWordBox(w.Text, lineIdx, wordIdx++, w.Bounds));
            }
        }
        return list.ToArray();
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

    private static OcrEngine CreateChineseEngine()
    {
        var zh = new Language("zh-Hans-CN");
        if (OcrEngine.IsLanguageSupported(zh))
        {
            var engine = OcrEngine.TryCreateFromLanguage(zh);
            if (engine != null) return engine;
        }
        return null;
    }

    private static OcrEngine CreateEnglishEngine()
    {
        foreach (var tag in new[] { "en-US", "en-GB" })
        {
            var lang = new Language(tag);
            if (OcrEngine.IsLanguageSupported(lang))
            {
                var engine = OcrEngine.TryCreateFromLanguage(lang);
                if (engine != null) return engine;
            }
        }
        return null;
    }

    private static byte[] ExtractWorkPixels(Bitmap source, out int width, out int height, out double scale)
    {
        uint maxDim = OcrEngine.MaxImageDimension;
        int availMax = (int)maxDim - PaddingPx * 2;
        bool upscale = (source.Width < 1200 || source.Height < 900) &&
                       source.Width * 2 <= availMax && source.Height * 2 <= availMax;
        scale = upscale ? 2.0 : 1.0;
        int scaledW = upscale ? source.Width * 2 : source.Width;
        int scaledH = upscale ? source.Height * 2 : source.Height;
        width = scaledW + PaddingPx * 2;
        height = scaledH + PaddingPx * 2;

        using (var work = new Bitmap(width, height, PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(work))
            {
                g.Clear(Color.White);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.DrawImage(source, PaddingPx, PaddingPx, scaledW, scaledH);
            }

            var rect = new Rectangle(0, 0, width, height);
            var data = work.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            try
            {
                int rowBytes = width * 4;
                var buffer = new byte[rowBytes * height];
                for (int y = 0; y < height; y++)
                {
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), buffer, y * rowBytes, rowBytes);
                }

                // Sample inner area brightness; invert dark-theme captures to black-on-white for Windows OCR.
                long sumLuma = 0;
                long sampleCount = 0;
                for (int y = PaddingPx; y < height - PaddingPx; y += 4)
                {
                    int rowOffset = y * rowBytes;
                    for (int x = PaddingPx; x < width - PaddingPx; x += 4)
                    {
                        int p = rowOffset + x * 4;
                        sumLuma += (buffer[p + 2] * 299 + buffer[p + 1] * 587 + buffer[p] * 114) / 1000;
                        sampleCount++;
                    }
                }

                bool darkBackground = sampleCount > 0 && (sumLuma / sampleCount) < 110;
                if (darkBackground)
                {
                    for (int y = 0; y < height; y++)
                    {
                        bool inPadY = y < PaddingPx || y >= height - PaddingPx;
                        int rowOffset = y * rowBytes;
                        for (int x = 0; x < width; x++)
                        {
                            int p = rowOffset + x * 4;
                            if (inPadY || x < PaddingPx || x >= width - PaddingPx)
                            {
                                buffer[p] = 255;
                                buffer[p + 1] = 255;
                                buffer[p + 2] = 255;
                                buffer[p + 3] = 255;
                            }
                            else
                            {
                                buffer[p] = (byte)(255 - buffer[p]);
                                buffer[p + 1] = (byte)(255 - buffer[p + 1]);
                                buffer[p + 2] = (byte)(255 - buffer[p + 2]);
                                buffer[p + 3] = 255;
                            }
                        }
                    }
                }
                return buffer;
            }
            finally
            {
                work.UnlockBits(data);
            }
        }
    }
}

internal sealed class HybridLocalImageOcr : ILocalImageOcr
{
    private readonly ILocalImageOcr primary;
    private readonly ILocalImageOcr fallback;

    public HybridLocalImageOcr()
        : this(new RapidOcrLocalImageOcr(), new WindowsLocalImageOcr())
    {
    }

    internal HybridLocalImageOcr(ILocalImageOcr primaryEngine, ILocalImageOcr fallbackEngine)
    {
        primary = primaryEngine ?? new RapidOcrLocalImageOcr();
        fallback = fallbackEngine ?? new WindowsLocalImageOcr();
    }

    public async Task<OcrRecognitionResult> RecognizeAsync(Bitmap bitmap)
    {
        try
        {
            var result = await primary.RecognizeAsync(bitmap).ConfigureAwait(false);
            if (result != null && string.IsNullOrEmpty(result.ErrorMessage))
                return result;
        }
        catch (Exception) { }

        return await fallback.RecognizeAsync(bitmap).ConfigureAwait(false);
    }
}
