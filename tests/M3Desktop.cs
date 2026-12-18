using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

// Limit both the model's view and the available side effects to the disposable fixture.
internal class M3Desktop : DesktopActions
{
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    static string editor, name;
    static readonly string[][] Paths = {
        new[]{"open_app"}, new[]{"focus_window","maximize_window"}, new[]{"ui_type"},
        new[]{"ui_type","ui_click"}, new[]{"list_processes"}, new[]{"write_clipboard","read_clipboard"}
    };
    readonly List<string> calls = new List<string>();
    string memory, clip;
    int id;
    bool allowClipboard;
    Process worker;
    bool isolationVerified;
    string isolationError;

    [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern IntPtr OpenWindowStation(string name, bool inherit, uint access);
    [DllImport("user32.dll", SetLastError=true)]
    static extern bool SetProcessWindowStation(IntPtr station);
    [DllImport("user32.dll")]
    static extern IntPtr GetProcessWindowStation();
    [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, uint flags, uint access, IntPtr security);
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    struct Startup
    {
        public int size;
        public string reserved, desktop, title;
        public int x, y, width, height, cols, rows, fill, flags;
        public short show, reservedSize;
        public IntPtr reservedBytes, input, output, error;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Child { public IntPtr process, thread; public int pid, tid; }
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern bool CreateProcess(string exe, System.Text.StringBuilder command,
        IntPtr processAttributes, IntPtr threadAttributes, bool inherit, uint flags,
        IntPtr environment, string directory, ref Startup startup, out Child child);
    [DllImport("kernel32.dll")]
    static extern IntPtr GetStdHandle(int id);
    [DllImport("kernel32.dll")]
    static extern bool SetHandleInformation(IntPtr handle, int mask, int flags);
    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")]
    static extern uint WaitForSingleObject(IntPtr handle, uint timeout);
    [DllImport("kernel32.dll")]
    static extern bool GetExitCodeProcess(IntPtr process, out int code);
    [DllImport("user32.dll")]
    static extern IntPtr GetThreadDesktop(uint thread);
    [DllImport("kernel32.dll")]
    static extern uint GetCurrentThreadId();

    // The worker attaches only to a dedicated station owned by M3StationHost.
    [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern bool GetUserObjectInformation(IntPtr handle, int index, System.Text.StringBuilder value, int size, out int needed);

    static int IsolationError(string stage)
    {
        Console.WriteLine("Isolation failed at {0}, Win32={1}", stage, Marshal.GetLastWin32Error());
        return 2;
    }

    static bool Named(IntPtr handle, string expected)
    {
        var value = new System.Text.StringBuilder(256);
        int needed;
        return GetUserObjectInformation(handle, 2, value, 512, out needed) && value.ToString() == expected;
    }

    static int ClipboardWorker(int slot, bool attached)
    {
        Guid batch;
        if (!Guid.TryParseExact(Environment.GetEnvironmentVariable("M3_STATION_BATCH"), "N", out batch)
            || slot < 0 || slot > 8) return IsolationError("missing station batch");
        string name = "M3_" + batch.ToString("N") + "_" + slot;
        if (attached) return ReadWrite(name);
        var station = OpenWindowStation(name, false, 0x2f);
        if (station == IntPtr.Zero || !Named(station, name)) return IsolationError("open station");
        if (!SetProcessWindowStation(station)) return IsolationError("set station");
        if (CreateDesktop(name, IntPtr.Zero, IntPtr.Zero, 0, 0x10000000, IntPtr.Zero) == IntPtr.Zero)
            return IsolationError("create desktop");

        // Bind the STA before COM creates its first window. Forward only the fixture pipes.
        var startup = new Startup { size=Marshal.SizeOf(typeof(Startup)), desktop=name + "\\" + name,
            flags=0x100, input=GetStdHandle(-10), output=GetStdHandle(-11), error=GetStdHandle(-12) };
        SetHandleInformation(startup.input, 1, 1);
        SetHandleInformation(startup.output, 1, 1);
        SetHandleInformation(startup.error, 1, 1);
        string exe = System.Reflection.Assembly.GetExecutingAssembly().Location;
        var command = new System.Text.StringBuilder("\"" + exe + "\" --station-io " + slot);
        Child child;
        if (!CreateProcess(exe,command,IntPtr.Zero,IntPtr.Zero,true,0x08000000,
            IntPtr.Zero,null,ref startup,out child)) return IsolationError("start desktop worker");
        CloseHandle(child.thread);
        int code;
        bool exited = WaitForSingleObject(child.process, 150000) == 0;
        bool available = GetExitCodeProcess(child.process, out code);
        CloseHandle(child.process);
        return exited && available ? code : 4;
    }

    static int ReadWrite(string name)
    {
        if (!Named(GetProcessWindowStation(), name) || !Named(GetThreadDesktop(GetCurrentThreadId()), name))
            return IsolationError("verify station and desktop");
        if (CountClipboardFormats() != 0) return IsolationError("not empty");
        var actions = new M3Desktop();
        Console.WriteLine("ready");
        if (Console.ReadLine() != "write_clipboard" || !actions.ExecuteWriteClipboard("BLUE-17").Success) return 4;
        Console.WriteLine("written");
        if (Console.ReadLine() != "read_clipboard") return 4;
        var result = actions.ExecuteReadClipboard();
        if (!result.Success || result.Facts == null || result.Facts[0] != "BLUE-17") return 4;
        Console.WriteLine(result.Facts[0]);
        return 0;
    }

    async Task<string> WorkerReply(CancellationToken ct)
    {
        var line = worker.StandardOutput.ReadLineAsync();
        return await Task.WhenAny(line, Task.Delay(10000,ct)) == line ? await line : null;
    }

    async Task<bool> StartWorker(int slot)
    {
        var info = new ProcessStartInfo(System.Reflection.Assembly.GetExecutingAssembly().Location, "--clipboard-worker " + slot) {
            UseShellExecute=false, CreateNoWindow=true, RedirectStandardInput=true, RedirectStandardOutput=true
        };
        info.EnvironmentVariables.Remove("SHUANGLING_API_KEY");
        worker = Process.Start(info);
        var reply = await WorkerReply(CancellationToken.None);
        isolationVerified = reply == "ready";
        if (!isolationVerified)
        {
            isolationError = reply ?? "Clipboard worker unavailable";
            Console.Error.WriteLine(isolationError);
        }
        return isolationVerified;
    }

    void StopWorker()
    {
        if (worker == null) return;
        worker.StandardInput.Close();
        if (!worker.WaitForExit(3000)) { worker.Kill(); worker.WaitForExit(3000); }
        worker.Dispose();
    }

    sealed class View : DesktopPerception
    {
        public readonly List<string> observations = new List<string>();
        public override async Task<DesktopSnapshot> CaptureAsync(bool shot, bool tree, int width, CancellationToken ct)
        {
            var snap = await base.CaptureAsync(false, false, width, ct);
            var windows = snap.VisibleWindows.Where(w => w.ProcessName == name && w.Title.StartsWith(name)).ToArray();
            var fg = windows.FirstOrDefault(w => w.IsForeground);
            var elements = fg == null || !tree ? null :
                ReadUiElements(fg.Handle,ct).Where(e => e.Name == "正文" || e.Name == "保存").ToArray();
            string state = windows.Length == 0 ? "absent" : fg == null ? "background" :
                fg.IsMaximized ? "maximized" : "foreground";
            if (fg != null && fg.Title.Contains("已保存")) state += "+saved";
            if (elements != null) state += elements.Any(e => e.Name == "正文" && e.Value == "fixture") ?
                "+text" : "+no-text";
            if (observations.LastOrDefault() != state) observations.Add(state);
            return new DesktopSnapshot(DateTime.UtcNow, fg, windows, elements, null, 0, 0);
        }
    }

    public static object[] AtlasFixture(string path, bool save)
    {
        editor = path;
        name = Path.GetFileNameWithoutExtension(editor);
        return new object[] { new View(), new M3Desktop { id=save ? 3 : 1 } };
    }

    public static string State(int pid)
    {
        var snap = new DesktopPerception().CaptureSync(false,false,640);
        var window = snap.VisibleWindows.FirstOrDefault(w => w.ProcessId == pid && w.ProcessName == name);
        if (window == null) return "absent";
        if (!window.IsForeground) return "background";
        return window.IsMaximized ? "maximized" : "foreground";
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();

    public IntPtr Target { get; set; }
    public IntPtr Control { get; set; }
    public Process EditorProcess { get; set; }
    public string Failure = "";
    public string Trace = "";

    public string Observe()
    {
        if (EditorProcess.HasExited) return "target-exited";
        var snap = new DesktopPerception().CaptureSync(false,false,640);
        var w = snap.VisibleWindows.FirstOrDefault(x => x.ProcessId == EditorProcess.Id);
        if (w == null) return "not-visible";
        if (w.Handle != Target || w.ProcessName != name) return "identity-changed";
        var fg = GetForegroundWindow();
        if (fg == Target) return w.IsMaximized ? "maximized" : "foreground";
        if (fg == Control && !w.IsMaximized) return "control";
        return "other-foreground";
    }

    static Dictionary<string,object> Args(string tool)
    {
        var a = new Dictionary<string,object>();
        if (tool == "open_app") a["target"] = name;
        if (tool == "focus_window" || tool == "maximize_window") a["query"] = name;
        if (tool == "ui_type") { a["name"] = "正文"; a["text"] = "fixture"; }
        if (tool == "ui_click") a["name"] = "保存";
        if (tool == "write_clipboard") a["text"] = "BLUE-17";
        return a;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern int CountClipboardFormats();

    public override async Task<DesktopActionOutcome> ExecuteAsync(string tool, IDictionary<string,object> args, bool shot, CancellationToken ct)
    {
        var blocked = new DesktopActionOutcome(false, "测试范围外，已停止");
        if ((id == 5 && !allowClipboard) || !Paths[id].Contains(tool) || calls.Contains(tool) ||
            Args(tool).Any(p => ReadString(args,p.Key) != (string)p.Value) ||
            ReadBool(args,"submit",false) || (tool == "write_clipboard" && worker == null && CountClipboardFormats() != 0) ||
            (tool == "read_clipboard" && !calls.Contains("write_clipboard"))) return blocked;
        if (EditorProcess != null && id == 3)
        {
            object binding;
            var bound = args.TryGetValue("__window", out binding) ? binding as DesktopWindowInfo : null;
            string state = Observe();
            Trace += tool + ":" + state + " ";
            if (state != "foreground" || bound == null || bound.Handle != Target ||
                bound.ProcessId != EditorProcess.Id || tool != Paths[id][calls.Count])
            {
                Failure = "invalid-editor-or-order";
                return blocked;
            }
        }
        if (Control != IntPtr.Zero)
        {
            string before = Observe();
            Trace += tool + ":" + before + ">";
            DesktopWindowInfo bound = args.ContainsKey("__window") ? args["__window"] as DesktopWindowInfo : null;
            if (Failure != "" || before != (tool == "focus_window" ? "control" : "foreground") ||
                bound == null || bound.Handle != Target || bound.ProcessId != EditorProcess.Id)
            {
                if (Failure == "") Failure = "precondition-" + before;
                return blocked;
            }
        }
        calls.Add(tool);
        var safe = Args(tool);
        if (tool == "open_app") safe["target"] = editor;
        if (args.ContainsKey("__window")) safe["__window"] = args["__window"];
        DesktopActionOutcome result;
        if (worker != null)
        {
            worker.StandardInput.WriteLine(tool);
            string reply = await WorkerReply(ct);
            if (tool == "write_clipboard" && reply == "written")
                result = new DesktopActionOutcome(true, "已写入隔离剪贴板");
            else if (tool == "read_clipboard" && reply == "BLUE-17")
                result = new DesktopActionOutcome(true, reply, facts:new[]{reply});
            else return blocked;
        }
        else result = await base.ExecuteAsync(tool,safe,false,ct);
        if (Control != IntPtr.Zero)
        {
            string after = Observe();
            Trace += after + " ";
            if (result.Summary.Contains("Windows 拒绝")) Failure = "windows-denied";
            else if (!result.Success || after != (tool == "focus_window" ? "foreground" : "maximized"))
                Failure = "unconfirmed-" + after;
        }
        if (!result.Success) return new DesktopActionOutcome(false, "测试操作未通过", reason:result.Reason);
        if (tool == "list_processes")
        {
            if (result.Facts == null) return blocked;
            memory = result.Facts[1];
            return new DesktopActionOutcome(true, "最高进程代号 Peak，" + memory + " MB", facts:new[]{"Peak",memory});
        }
        if (tool == "read_clipboard")
        {
            if (result.Facts == null || result.Facts[0] != "BLUE-17") return blocked;
            clip = result.Facts[0];
        }
        return new DesktopActionOutcome(true, tool == "open_app" ? name + " 已打开" : result.Summary, facts:result.Facts);
    }

    static async Task<int> Run(System.Windows.Forms.Form control, int rounds, bool live, bool allowClipboard, bool isolated, string output, string version)
    {
        var root = AppDomain.CurrentDomain.BaseDirectory;
        var store = new PersonalityStore(Path.Combine(root,"fixture"));
        store.Data.Endpoint = Environment.GetEnvironmentVariable("SHUANGLING_EVAL_ENDPOINT");
        store.Data.Model = Environment.GetEnvironmentVariable("SHUANGLING_EVAL_MODEL");
        var report = new List<object>();
        string isolationError = null;
        string started = DateTime.UtcNow.ToString("o");
        Action<bool> save = error => File.WriteAllText(output, Json.Serialize(new {
            version, started, mode=live ? "live" : "mock", model=live ? store.Data.Model : "mock",
            rounds, allowClipboard, isolated, isolationError, runError=error, rows=report
        }));
        save(true);
        if (live && isolated)
        {
            // Do not spend a paid batch on a desktop that cannot meet the gate.
            var check = new M3Desktop();
            try
            {
                if (!await check.StartWorker(5))
                {
                    isolationError = check.isolationError;
                    save(true);
                    return 2;
                }
            }
            finally { check.StopWorker(); }
        }
        if (live && !PersonaModel.Configured(store.Data)) return 2;
        var model = new PersonaModel();
        string[] goals = { "打开测试编辑器 " + name, "切换到 " + name + " 然后最大化 " + name,
            "在正文输入框中输入 fixture", "在正文输入框中输入 fixture 并点击保存按钮",
            "查询内存占用最高的进程，回复进程代号和占用量 MB", "将 BLUE-17 写入剪贴板，然后读回剪贴板，回复原文" };
        for (int round = 1; round <= rounds; round++)
        for (int i = 0; i < goals.Length; i++)
        {
            var view = new View();
            var test = new M3Desktop { id=i, allowClipboard=allowClipboard };
            var session = new AgentSession(store.Active.Id, goals[i]);
            string reason = "error";
            bool reached = false, completed = false;
            int requests = 0, tokens = 0;
            var clock = Stopwatch.StartNew();
            string file = Path.Combine(root,"result.txt");
            try
            {
                if (i == 5 && !allowClipboard) reason = "clipboard_disabled";
                else if (i == 5 && isolated && !await test.StartWorker((live ? 5 : 1) + round)) reason = "isolation_failed";
                else if (i == 5 && !isolated && CountClipboardFormats() != 0) reason = "clipboard_busy";
                else
                {
                    if (i >= 1 && i <= 3)
                    {
                        if (GetForegroundWindow() != control.Handle)
                        {
                            control.Text = "霜铃测试准备 · 请点击此窗口";
                            control.TopMost = true;
                            for (int n=0; n<140 && GetForegroundWindow() != control.Handle; n++)
                                await Task.Delay(250);
                            control.TopMost = false;
                            if (GetForegroundWindow() != control.Handle)
                            {
                                view.observations.Add("control-unavailable");
                                throw new TimeoutException("Control not foreground");
                            }
                        }
                        control.Text = "霜铃测试准备 · 运行中，请勿点击";
                        int pid;
                        using (var app = Process.Start(editor, i == 1 ? "--background" : "--suite"))
                        {
                            pid = app.Id;
                            app.WaitForInputIdle(5000);
                        }
                        Console.WriteLine(i == 1 ? "等待后台 Atlas 就绪" : "等待 Atlas 前台稳定");
                        IntPtr previous = IntPtr.Zero;
                        bool ready = false;
                        for (int attempt=0; attempt<140; attempt++)
                        {
                            await Task.Delay(250);
                            var snap = await view.CaptureAsync(false,false,640,CancellationToken.None);
                            var target = snap.VisibleWindows.SingleOrDefault(w => w.ProcessId == pid);
                            if (target == null || target.IsForeground != (i != 1))
                            {
                                previous = IntPtr.Zero;
                                continue;
                            }
                            if (previous == target.Handle) { ready = true; break; }
                            previous = target.Handle;
                        }
                        if (!ready) throw new TimeoutException("Atlas initial state unavailable");
                    }
                    var runner = new AgentLoopRunner(view,test,async (ctx,ct) => {
                        view.observations.Add("plan-" + ctx.StepIndex);
                        requests++;
                        string tool = Paths[i].Skip(ctx.StepIndex-1).FirstOrDefault() ?? "finish_task";
                        var args = Args(tool);
                        if (tool == "finish_task") args["reply"] = i == 4 ? "Peak " + test.memory + " MB" : i == 5 ? "BLUE-17" : "ok";
                        var decision = live ? await model.PlanWithPythonAsync(store,ctx,false,ct,true) :
                            await PythonPlanner.RunAsync(ctx,(p,f,t) => Task.FromResult(Json.Serialize(new {name=tool,arguments=Json.Serialize(args)})),ct,native:true);
                        tokens += ctx.Tokens ?? 0;
                        if (!decision.Done && !Paths[i].Contains(decision.Tool)) throw new InvalidOperationException("outside fixture");
                        return decision;
                    });
                    using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(120)))
                    {
                        var result = await runner.RunAsync(goals[i],new AgentLoopOptions {Session=session,MaxSteps=4},
                            (n,r,t,a) => Task.FromResult(r != ActionRiskLevel.HighRisk && Paths[i].Contains(t)),null,deadline.Token);
                        reason = result.StoppedReason;
                        completed = result.Completed;
                        view.observations.Add("readback");
                        var snap = await view.CaptureAsync(false,true,640,deadline.Token);
                        reached = test.calls.SequenceEqual(Paths[i]) && (i == 0 ? snap.VisibleWindows.Any() :
                            i == 1 ? snap.Foreground != null && snap.Foreground.IsMaximized :
                            i == 2 ? snap.ForegroundElements.Any(e => e.Name == "正文" && e.Value == "fixture") :
                            i == 3 ? File.Exists(file) && File.ReadAllText(file) == "fixture" :
                            i == 4 ? test.memory != null && result.FinalReply.Contains(test.memory) && result.FinalReply.Contains("Peak") :
                            test.clip == "BLUE-17" && result.FinalReply.Contains(test.clip));
                    }
                }
            }
            catch (Exception ex) { reason = ex.GetType().Name; }
            finally
            {
                foreach (var app in Process.GetProcessesByName(name))
                    using (app) if (app.MainModule.FileName == editor) { app.CloseMainWindow(); app.WaitForExit(3000); }
                if (File.Exists(file)) File.Delete(file);
                test.StopWorker();
                if (allowClipboard && !isolated && test.calls.Contains("write_clipboard"))
                {
                    var clear = new Thread(() => {
                        try { if (System.Windows.Forms.Clipboard.GetText() == "BLUE-17") System.Windows.Forms.Clipboard.Clear(); }
                        catch (System.Runtime.InteropServices.ExternalException) {}
                    });
                    clear.SetApartmentState(ApartmentState.STA);
                    clear.Start(); clear.Join();
                }
            }
            if (completed && !reached) reason = "false_completion";
            Console.WriteLine("{0}/{1} {2} reached={3} {4}",round,i+1,reason,reached,String.Join(",",test.calls));
            report.Add(new {round,scenario=i+1,reason,reached,completed,test.calls,view.observations,test.isolationVerified,test.isolationError,requests,tokens,ms=clock.ElapsedMilliseconds});
            save(true);
            if (live && requests == 1 && !completed && test.calls.Count == 0 && i == 0) return 3;
        }
        save(false);
        return 0;
    }

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length == 2 && (args[0] == "--clipboard-worker" || args[0] == "--station-io"))
            return ClipboardWorker(int.Parse(args[1]), args[0] == "--station-io");
        bool isolated = args.Length == 6 && args[5] == "--isolated-clipboard";
        editor = args[0];
        name = Path.GetFileNameWithoutExtension(editor);
        int code = 1;
        using (var control = new System.Windows.Forms.Form {
            Text="霜铃测试准备 · 运行中，请勿点击", Width=390, Height=90, ControlBox=false,
            StartPosition=System.Windows.Forms.FormStartPosition.Manual, Left=50, Top=80 })
        {
            control.Shown += async delegate {
                try
                {
                    code = await Run(control,int.Parse(args[1]),bool.Parse(args[2]),
                        isolated || (args.Length == 6 && args[5] == "--allow-clipboard"),isolated,args[3],args[4]);
                }
                catch (Exception ex) { Console.Error.WriteLine(ex.GetType().Name); }
                finally { control.Close(); }
            };
            try { System.Windows.Forms.Application.Run(control); }
            finally { PythonPlanner.Shutdown(); }
        }
        return code;
    }
}
