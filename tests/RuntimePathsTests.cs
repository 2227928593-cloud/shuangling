using System;
using System.IO;

internal static class RuntimePathsTests
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    public static void Main()
    {
        string root = Path.Combine(RuntimePaths.Current.DataDirectory, "独立 环境 " + Guid.NewGuid().ToString("N"));
        string python = Path.Combine(root, @".venv\Scripts\python.exe");
        string planner = Path.Combine(root, @"python\planner.py");
        string ocr = Path.Combine(root, @"python\local_ocr.py");
        string probe = Path.Combine(root, @"tools\codex_turn_probe.py");
        foreach (string file in new[] { python, planner, ocr, probe })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, "");
        }

        string exe, script;
        foreach (string folder in new[] { "dist", "artifacts", "artifacts-msbuild-Debug",
            "artifacts-msbuild-Release", @"artifacts\tests\隔离 A", @"artifacts\tests\隔离 B" })
        {
            string dir = Path.Combine(root, folder);
            Directory.CreateDirectory(dir);
            var paths = new RuntimePaths(Path.Combine(dir, "大肥龙桌宠.exe"));
            Check(paths.Root == root && paths.DataDirectory == dir, folder);
            Check(paths.TryWorker(PythonWorker.Planner, out exe, out script) && exe == python && script == planner, "planner");
            Check(paths.TryWorker(PythonWorker.Ocr, out exe, out script) && exe == python && script == ocr, "ocr");
            Check(paths.TryWorker(PythonWorker.CodexTurn, out exe, out script) && exe == python && script == probe, "probe");
        }

        var unknown = new RuntimePaths(Path.Combine(root, @"downloads\pet.exe"));
        Check(!unknown.TryWorker(PythonWorker.Ocr, out exe, out script), "unrecognized layout");
        var isolated = new RuntimePaths(Path.Combine(root, @"nested\dist\pet.exe"));
        Check(!isolated.TryWorker(PythonWorker.Ocr, out exe, out script), "ancestor search");
        var daily = new RuntimePaths(Path.Combine(root, @"dist\pet.exe"));
        File.Delete(probe);
        Check(!daily.TryWorker(PythonWorker.CodexTurn, out exe, out script) && exe == null && script == null, "missing probe");
        File.Delete(ocr);
        Check(!daily.TryWorker(PythonWorker.Ocr, out exe, out script), "missing OCR script");
        Check(daily.TryWorker(PythonWorker.Planner, out exe, out script), "independent components");
        File.Delete(python);
        Check(!daily.TryWorker(PythonWorker.Planner, out exe, out script), "missing Python");
        Console.WriteLine("PASS runtime layouts, data isolation, missing workers and no ancestor search");
    }
}
