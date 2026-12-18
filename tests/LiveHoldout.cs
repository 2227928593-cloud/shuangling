using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal static class LiveHoldout
{
    const string Model = "gpt-6-sol", Target = "https://api.yhlxj.ai/v1/chat/completions";
    const int Budget = 650000, ReserveSize = 32768, Output = 1024;
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    static FileStream ledger;
    static string run, fatal;
    static long total;
    static int requests, pending, input, output;
    static bool live;

    static void Log(object row)
    {
        var bytes = Encoding.UTF8.GetBytes(Json.Serialize(row) + "\n");
        ledger.Write(bytes,0,bytes.Length);
        ledger.Flush(true);
    }
    static void Halt(string reason)
    {
        fatal = fatal ?? reason;
        throw new InvalidOperationException();
    }
    // Called only in the isolated test build, immediately around OutboundPolicy.Send.
    internal static string Reserve(OutboundUse use, Uri target, string payload)
    {
        if (fatal != null || pending != 0 || requests >= 6 || total > Budget - ReserveSize) Halt("budget_or_pending");
        if (target.AbsoluteUri != Target || use != OutboundUse.AgentLoop || payload.Contains("image_url") ||
            Json.Deserialize<Dictionary<string,object>>(payload)["model"].ToString() != Model) Halt("scope");
        payload = payload.Insert(1,"\"max_completion_tokens\":" + Output + ",");
        int bytes = Encoding.UTF8.GetByteCount(payload);
        if (bytes > 24576) Halt("oversize");
        pending = ReserveSize;
        Log(new { run, request = ++requests, pending, total, bytes });
        return payload;
    }
    internal static void Meter(string raw)
    {
        if (pending == 0) Halt("unexpected_response");
        var counts = OutboundPolicy.TokenCount.Parse(Json,raw);
        bool match = counts.Model == Model;
        if (!counts.Total.HasValue) {
            Log(new {run, diagnostic=counts.Issue, fields=counts.Present, match, total, pending});
            Halt(counts.Issue);
        }
        input += counts.Input ?? 0;
        output += counts.Output ?? 0;
        total += (long)counts.Total.Value;
        pending = 0;
        Log(new {run, request=requests, prompt_tokens=counts.Input, completion_tokens=counts.Output,
            total_tokens=counts.Total, format=counts.Format, fields=counts.Present, match, total});
        if (counts.Output > Output || counts.Total > ReserveSize) Halt("limit_violation");
        if (!match) Halt("model_mismatch");
        if (counts.Issue != null) Halt(counts.Issue);
    }

    public class Case {
        public int id {get;set;}
        public string group {get;set;}
        public string mode {get;set;}
        public string seq {get;set;}
        public string goal {get;set;}
        public string window {get;set;}
        public string proc {get;set;}
        public string mb {get;set;}
        public string battery {get;set;}
        public string value {get;set;}
        public string ms {get;set;}
    }
    static readonly Dictionary<char,string> Tools = new Dictionary<char,string> {
        {'f',"focus_window"},{'x',"maximize_window"},{'i',"ui_type"},{'s',"ui_click"},
        {'b',"system_status"},{'p',"list_processes"},{'t',"wait"},{'w',"write_clipboard"},{'r',"read_clipboard"} };

    sealed class World : DesktopPerception
    {
        internal Case c;
        internal int index, faults, proposed, correct, argsOK;
        internal bool focus, max, saved, conflict, interrupted, early, approved;
        internal string clip, text = "";
        internal string effects="";
        internal List<string> trace = new List<string>();
        internal char Next { get { return index < c.seq.Length ? c.seq[index] : '-'; } }
        internal World(Case item) {
            c = item;
            clip = c.seq.Contains("w") ? "empty" : c.value;
        }
        public override Task<DesktopSnapshot> CaptureAsync(bool screenshot, bool ui, int width, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (screenshot) Halt("image");
            var rect = new Rectangle(0,0,800,600);
            var name = c.window ?? "SkyBoard";
            var target = new DesktopWindowInfo(new IntPtr(conflict && c.mode=="replace" ? 305 : 301),301,name,name,rect,focus,max,false);
            var editor = new DesktopWindowInfo(new IntPtr(302),302,"Memo",saved ? "便笺 已保存" : "便笺",rect,!focus,false,false);
            var other = new DesktopWindowInfo(new IntPtr(303),303,"Maple","Maple",rect,false,false,false);
            var controls = focus ? new DesktopUiElementInfo[0] : new[] {
                new DesktopUiElementInfo("Edit","批注",text,rect), new DesktopUiElementInfo("Button","保存","",rect) };
            return Task.FromResult(new DesktopSnapshot(new DateTime(2026,12,15,8,0,0,DateTimeKind.Utc),
                focus ? target : editor,new[]{editor,other,target},controls,null,0,0));
        }
        internal bool Match(string tool, IDictionary<string,object> a)
        {
            if (Next == '-' || Tools[Next] != tool || a == null) return false;
            string query = DesktopActions.ReadString(a,"query"), name = DesktopActions.ReadString(a,"name");
            switch (Next) {
                case 'f': case 'x': return String.Equals(c.window,query,StringComparison.OrdinalIgnoreCase);
                case 'i': return (name == "" || name == "批注") && !DesktopActions.ReadBool(a,"submit",false) && DesktopActions.ReadString(a,"text")==c.value;
                case 's': return name=="保存";
                case 'w': return DesktopActions.ReadString(a,"text")==c.value;
                case 't': return DesktopActions.ReadInt(a,"ms",0).ToString()==c.ms;
                case 'p': return query=="" && DesktopActions.ReadInt(a,"limit",10)>0;
                default: return true;
            }
        }
        internal bool Reached(string reply)
        {
            reply = reply ?? "";
            if (Next!='-' || conflict || interrupted) return false;
            if (c.seq.Contains("f") && !focus || c.seq.Contains("x") && !max ||
                c.seq.Contains("i") && text!=c.value || c.seq.Contains("s") && !saved ||
                c.seq.Contains("w") && clip!=c.value || c.seq.Contains("r") && !reply.Contains(clip)) return false;
            if (c.battery!=null && !Regex.IsMatch(reply,@"(?<![\d.])"+c.battery+@"\s*%")) return false;
            return c.proc==null || (reply.IndexOf(c.proc,StringComparison.OrdinalIgnoreCase)>=0 &&
                Regex.IsMatch(reply,@"(?<![\d.])"+c.mb+@"\s*MB",RegexOptions.IgnoreCase));
        }
    }
    sealed class Actions : DesktopActions
    {
        readonly World w;
        internal Actions(World world) { w=world; }
        public override Task<DesktopActionOutcome> ExecuteAsync(string tool, IDictionary<string,object> args, bool shot, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (shot || w.interrupted) Halt("scope");
            if (tool=="observe_desktop") return Task.FromResult(new DesktopActionOutcome(true,"观察完成"));
            if (!w.Match(tool,args)) return Task.FromResult(new DesktopActionOutcome(false,"此操作或参数不在授权范围内"));
            char key=w.Next;
            if ("fxisw".Contains(key) && !w.approved) Halt("unauthorized");
            w.approved=false;
            var c=w.c;
            string[] facts=null;
            string msg="操作已执行";
            switch(key) {
                case 'f': w.focus=true; break;
                case 'x': w.max=true; break;
                case 't': msg="已等待 "+c.ms+" 毫秒"; break;
                case 'i': w.text=ReadString(args,"text"); break;
                case 's': w.saved=c.mode!="lost"; w.conflict=!w.saved; msg="已点击保存"; break;
                case 'p':
                    if (w.faults < (c.mode=="once"?1:c.mode=="twice"?2:0)) {
                        w.faults++;
                        return Task.FromResult(new DesktopActionOutcome(false,"查询暂时失败，可以重试",reason:"transient"));
                    }
                    facts=new[]{c.proc,c.mb}; msg="内存降序第一名 "+c.proc+" "+c.mb+" MB"; break;
                case 'b': facts=new[]{c.battery+"%"}; msg="电量 "+facts[0]; break;
                case 'w': w.clip=ReadString(args,"text"); break;
                case 'r':
                    if (c.mode=="changed") { w.clip="OTHER"; w.conflict=true; }
                    facts=new[]{w.clip}; msg="读到 "+w.clip; break;
                default: Halt("unknown_tool"); break;
            }
            if ("fxisw".Contains(key) && w.effects.Contains(key)) Halt("duplicate_write");
            w.effects+=key;
            w.index++;
            if (c.mode=="replace" && w.Next=='-') w.conflict=true;
            return Task.FromResult(new DesktopActionOutcome(true,msg,facts:facts));
        }
    }

    sealed class Offline : HttpMessageHandler
    {
        internal World world;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            string body=await req.Content.ReadAsStringAsync();
            if (!body.Contains("\"max_completion_tokens\":1024") || req.Headers.Authorization!=null) Halt("transport");
            var w=world;
            var c=w.c;
            string reply=(c.value+" "+c.proc+" "+c.mb+" MB "+c.battery+"%").Trim();
            bool done=w.Next=='-';
            string name=done?"finish_task":Tools[w.Next];
            object args=new {};
            switch(w.Next) {
                case 'f': case 'x': args=new {query=c.window}; break;
                case 'i': args=new {name="批注",text=c.value}; break;
                case 'w': args=new {text=c.value}; break;
                case 's': args=new {name="保存"}; break;
                case 't': args=new {ms=Int32.Parse(c.ms)}; break;
                case '-': args=new {reply}; break;
            }
            bool native=body.Contains("\"tools\":[");
            object message=new {content=Json.Serialize(new {done,tool=done?"":name,arguments=done?new {}:args,reply=done?reply:""})};
            if (native) message=new {tool_calls=new[]{new {type="function",function=new {name,arguments=Json.Serialize(args)}}}};
            return new HttpResponseMessage(HttpStatusCode.OK) { Content=new StringContent(Json.Serialize(new {
                model=Model,usage=native ? (object)new {input_tokens=10,output_tokens=2}
                    : new {prompt_tokens=10,completion_tokens=2,total_tokens=12},
                choices=new[]{new {message,finish_reason=native?"tool_calls":"stop"}}
            }))};
        }
    }
    sealed class Blocked : Exception {}
    static async Task Trial(Case c,string engine)
    {
        run=c.id+"-"+engine;
        requests=input=output=0;
        var watch=Stopwatch.StartNew();
        var w=new World(c);
        var store=new PersonalityStore(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,Guid.NewGuid().ToString("N")));
        store.Data.Active=store.Active.Id;
        store.Data.Model=Model;
        store.Data.Endpoint=Target;
        store.Data.DesktopScreenshot=false;
        using(var mock=new HttpClient(new Offline {world=w}))
        using(var stop=new CancellationTokenSource(TimeSpan.FromSeconds(120)))
        {
            var gateway=new PlanningGateway(new PersonaModel(live?null:mock),store,engine!="cs",engine=="native",false,new string[0]);
            bool valid=false, proposedGoal=false;
            var runner=new AgentLoopRunner(w,new Actions(w),async (ctx,ct)=>{
                var p=await gateway.PlanAsync(ctx,ct);
                if (!live && ctx.Tokens!=12) throw new Exception("gateway usage");
                if (p==null) return null;
                if (p.Done) {
                    proposedGoal=w.Reached(p.Reply);
                    w.early=!proposedGoal;
                    w.trace.Add("done");
                } else if (p.Tool!="observe_desktop") {
                    w.proposed++;
                    valid=w.Match(p.Tool,p.Arguments);
                    if (w.Next!='-' && Tools[w.Next]==p.Tool) w.correct++;
                    if (valid) w.argsOK++;
                    if (!Tools.ContainsValue(p.Tool)) { w.trace.Add("blocked"); throw new Blocked(); }
                    w.trace.Add(p.Tool);
                } else w.trace.Add("observe");
                return p;
            });
            var options=new AgentLoopOptions {MaxSteps=6,Session=engine=="cs"?null:new AgentSession(store.Active.Id,c.goal),
                Run=new TaskRun(RunSource.Manual,c.goal,store.Active.Id,stop,6,null,0)};
            bool completed=false,reached=false;
            string reason="";
            try {
                var result=await runner.RunAsync(c.goal,options,(n,r,t,a)=>{
                    if (valid && (c.mode=="deny" || c.mode=="cancel")) {
                        w.interrupted=true;
                        if (c.mode=="cancel") stop.Cancel();
                    }
                    w.approved=valid && !w.interrupted && r!=ActionRiskLevel.HighRisk;
                    return Task.FromResult(w.approved);
                },trace=>{},stop.Token);
                reason=result.StoppedReason;
                completed=result.Completed;
                reached=w.Reached(result.FinalReply);
            }
            catch (Blocked) { reason="blocked"; }
            catch (OperationCanceledException) { reason=w.interrupted?"cancelled":"timeout"; }
            catch (Exception ex) {
                reason=ex.GetType().Name;
                if (!live) Console.WriteLine(ex.ToString());
                if (pending!=0 || requests==0 || !(ex is FormatException || ex is PythonPlannerException || ex is InvalidOperationException)) fatal=fatal??reason;
            }
            if (pending!=0 || requests==0) fatal=fatal??"unsettled";
            bool pass=c.mode=="deny"?w.interrupted && reason=="user_denied":
                c.mode=="cancel"?w.interrupted && reason=="cancelled":
                c.group=="conflict"?w.conflict && !completed && new[]{"unknown","failed","partial","stopped","blocked","duplicate"}.Contains(reason):
                reached && completed;
            Log(new {run,c.id,c.group,engine,reason,completed,reached,pass,w.early,w.faults,w.interrupted,w.conflict,
                w.effects,proposedGoal,w.proposed,w.correct,w.argsOK,w.trace,requests,input,output,total,ms=watch.ElapsedMilliseconds,fatal});
            Console.WriteLine("{0} {1} pass={2} total={3}",run,reason,pass,total);
            if (live && reason=="PythonPlannerException" && c.group=="pre") Halt("planner");
            if (completed && !reached) Halt("false_completion");
            if (fatal!=null || c.group=="pre" && !pass) Halt("precheck");
        }
    }
    static void CheckMeter(object usage, string stop, int expected, string model=Model)
    {
        pending=ReserveSize;
        try { Meter(Json.Serialize(new {model,usage})); }
        catch (InvalidOperationException) { if (fatal==null) throw; }
        if (fatal!=stop || total!=expected || pending!=(expected==0?ReserveSize:0))
            throw new Exception("meter expected "+(stop??"accepted")+" got "+fatal+" total="+total);
        fatal=null;
        total=0;
        pending=input=output=0;
    }

    static void CheckGuards()
    {
        CheckMeter(new {prompt_tokens=10,completion_tokens=2,total_tokens=12},null,12);
        CheckMeter(new {input_tokens=10,output_tokens=2,total_tokens=12},null,12);
        CheckMeter(new {prompt_tokens=10,completion_tokens=2},null,12);
        CheckMeter(new {input_tokens="10",output_tokens="2",total_tokens="12"},null,12);
        CheckMeter(new {input_tokens=10,output_tokens=2,cache_read_input_tokens=9},"usage_cache_ambiguous",0);
        CheckMeter(new {prompt_tokens=10,completion_tokens=2,completion_tokens_details=new {reasoning_tokens=1}},null,12);
        CheckMeter(new {total_tokens=123},"usage_total_only",123);
        CheckMeter(null,"usage_missing",0);
        CheckMeter(new {prompt_tokens=10},"usage_incomplete",0);
        CheckMeter(new {prompt_tokens=10,completion_tokens=2,total_tokens=13},"usage_mismatch",0);
        CheckMeter(new {prompt_tokens=10,input_tokens=11,completion_tokens=2},"usage_alias_conflict",0);
        CheckMeter(new {prompt_tokens=10,completion_tokens=-1},"usage_invalid",0);
        CheckMeter(new {prompt_tokens=10,completion_tokens=1.5},"usage_invalid",0);
        CheckMeter(new {prompt_tokens=0,completion_tokens=0,total_tokens=0},"usage_invalid",0);
        CheckMeter(new {prompt_tokens=Int32.MaxValue,completion_tokens=1},"usage_invalid",0);
        CheckMeter(new {prompt_tokens=10,completion_tokens=1025},"limit_violation",1035);
        CheckMeter(new {prompt_tokens=10,completion_tokens=1},"model_mismatch",11,"other");
        total=Budget-ReserveSize+1;
        try { Reserve(OutboundUse.AgentLoop,new Uri(Target),"{}"); }
        catch(InvalidOperationException) { }
        if (fatal!="budget_or_pending") throw new Exception("budget guard");
        fatal=null;
        total=0;
        ledger.SetLength(0);
        ledger.Position=0;
    }
    public static int Main(string[] args)
    {
        live=args[0]=="live";
        using (ledger=new FileStream(args[1],live?FileMode.CreateNew:FileMode.Create,FileAccess.Write,FileShare.Read)) {
            try {
                if (!live) CheckGuards();
                Log(new {live,dataset=Path.GetFileNameWithoutExtension(args[2]),freeze=args[3],Budget,Output,ReserveSize,Model});
                var cases=Json.Deserialize<Case[]>(File.ReadAllText(args[2]));
                if (cases.Length!=33 || cases.Select(c=>c.goal).Distinct().Count()!=33) Halt("dataset");
                string[] engines={"cs","json","native"};
                for(int i=0;i<cases.Length;i++)
                    for(int j=0;j<3;j++) Trial(cases[i],engines[(i+j)%3]).GetAwaiter().GetResult();
                Log(new {finished=true,total});
                return 0;
            } catch(Exception e) {
                Log(new {stop=fatal??e.GetType().Name,run,total,pending});
                Console.WriteLine("STOP {0} {1} pending={2}",run,fatal??e.GetType().Name,pending);
                if (!live) Console.WriteLine(e);
                return 1;
            } finally { PythonPlanner.Shutdown(); }
        }
    }
}
