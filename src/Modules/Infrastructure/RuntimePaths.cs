using System;
using System.IO;

internal enum PythonWorker { Planner, Ocr, CodexTurn }

internal sealed class RuntimePaths
{
    internal static readonly RuntimePaths Current = new RuntimePaths(typeof(RuntimePaths).Assembly.Location);
    internal readonly string Executable;
    internal readonly string DataDirectory;
    internal readonly string Root;

    internal RuntimePaths(string executable)
    {
        Executable = executable;
        DataDirectory = Path.GetDirectoryName(executable);
        var directory = new DirectoryInfo(DataDirectory);
        var parent = directory.Parent;
        if (parent == null) return;

        // A test run shares only the package's workers, never its personal data.
        if (parent.Name.Equals("tests", StringComparison.OrdinalIgnoreCase) &&
            parent.Parent != null && parent.Parent.Name.Equals("artifacts", StringComparison.OrdinalIgnoreCase))
        {
            if (parent.Parent.Parent != null) Root = parent.Parent.Parent.FullName;
        }
        else if (directory.Name.Equals("dist", StringComparison.OrdinalIgnoreCase) ||
                 directory.Name.Equals("artifacts", StringComparison.OrdinalIgnoreCase) ||
                 directory.Name.Equals("artifacts-msbuild-Debug", StringComparison.OrdinalIgnoreCase) ||
                 directory.Name.Equals("artifacts-msbuild-Release", StringComparison.OrdinalIgnoreCase))
            Root = parent.FullName;
    }

    internal bool TryWorker(PythonWorker worker, out string python, out string script)
    {
        python = script = null;
        if (Root == null) return false;
        string relative;
        switch (worker)
        {
            case PythonWorker.Planner: relative = @"python\planner.py"; break;
            case PythonWorker.Ocr: relative = @"python\local_ocr.py"; break;
            case PythonWorker.CodexTurn: relative = @"tools\codex_turn_probe.py"; break;
            default: return false;
        }
        string interpreter = Path.Combine(Root, @".venv\Scripts\python.exe");
        string entry = Path.Combine(Root, relative);
        if (!IsLocalFile(interpreter) || !IsLocalFile(entry)) return false;
        python = interpreter;
        script = entry;
        return true;
    }

    private bool IsLocalFile(string file)
    {
        if (!File.Exists(file)) return false;
        try
        {
            for (string path = file; path != Root; path = Path.GetDirectoryName(path))
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return false;
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
}
