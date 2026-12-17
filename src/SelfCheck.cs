using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Point=System.Drawing.Point;
using FontStyle=System.Drawing.FontStyle;

namespace LoopDesk {
internal static class SelfCheck {
    internal static void Run(string path) {
        var profile=new Profile();
        if(InputPicker.KeyCount!=108)throw new Exception("The keyboard picker does not have 108 keys.");
        var m=new Macro{Name="한글 매크로"};
        m.Steps.Add(new Step{Kind="Text",Value="한글 {{이름}}",Delay=15});
        profile.Macros.Add(m);Storage.Validate(m);
        string json=path+".json",csv=path+".csv";
        Storage.Write(json,profile);
        var restored=Storage.Read<Profile>(json);
        if(restored.Macros[0].Steps[0].Value!=m.Steps[0].Value)throw new Exception("JSON round trip failed.");
        if(Player.DelayMs(100,1,40)!=140 || Player.DelayMs(100,1,-40)!=60 || Player.DelayMs(100,2,40)!=70)
            throw new Exception("Random delay percentage or playback speed is wrong.");
        if(restored.Macros[0].Steps[0].RandomDelay)throw new Exception("Existing delays must default to fixed.");
        profile.CommonKeys=new[]{"F9","F11","F6","F7","F10","F8"};
        profile.SelectedMacro=m.Id;
        m.Steps[0].RandomDelay=true;m.Steps[0].RandomMin=10;m.Steps[0].RandomMax=50;
        m.Steps.Add(new Step{Kind="KeyTap",Code=67,Modifiers=new[]{162},HoldMs=100,RepeatCount=10});
        m.Steps.Add(new Step{Kind="MouseTap",Code=3,CurrentPointer=true});
        Storage.Write(json,profile);
        restored=Storage.Read<Profile>(json);
        Storage.Validate(restored.Macros[0]);
        if(Storage.Read<Profile>(json+".bak").Macros[0].Steps.Count!=1)
            throw new Exception("The backup did not keep the previous saved revision.");
        if(restored.Macros[0].Steps[1].Detail!="Ctrl+C · 0.1초" || restored.Macros[0].Steps[1].EffectiveRepeats!=10 ||
            restored.Macros[0].Steps[2].EffectiveRepeats!=1 || !restored.Macros[0].Steps[2].CurrentPointer)
            throw new Exception("Manual input rows did not round trip.");
        using(var gate=new ManualResetEventSlim(true)) {
            var repeat=new Macro{Steps=new List<Step>{new Step{RepeatCount=10},new Step()}};
            var visits=new List<int>();
            new Player(new List<Macro>{repeat},CancellationToken.None,gate,(step,cycle,name)=>visits.Add(step)).Run(repeat,-1,-1);
            if(visits.Count!=11 || visits.GetRange(0,10).Exists(step=>step!=1) || visits[10]!=2)
                throw new Exception("Step repeats must finish before the next step.");
        }
        if(restored.CommonKeys[0]!="F9" || restored.SelectedMacro!=m.Id ||
            !restored.Macros[0].Steps[0].RandomDelay || restored.Macros[0].Steps[0].RandomMax!=50)
            throw new Exception("Shortcut or random delay settings were not persisted.");
        File.WriteAllText(csv,"이름,비고\r\n민수,\"쉼표, 포함\"\r\n");
        if(Storage.ReadCsv(csv)[0]["비고"]!="쉼표, 포함")throw new Exception("CSV quote handling failed.");
        using(var token=new CancellationTokenSource())
        using(var gate=new ManualResetEventSlim(true)) {
            var wait=new Macro{Repeats=0,Steps=new List<Step>{new Step{Kind="Wait",Delay=5000}}};
            token.CancelAfter(40);
            try {new Player(new List<Macro>{wait},token.Token,gate,delegate{}).Run(wait,-1,-1);throw new Exception("Cancellation failed.");}
            catch(OperationCanceledException) {}
        }
        using(var token=new CancellationTokenSource(5000))
        using(var gate=new ManualResetEventSlim(true))
        using(var reached=new ManualResetEventSlim()) {
            var wait=new Macro{Steps=new List<Step>{new Step{Kind="Wait",Delay=60},new Step{Kind="Wait",Delay=10}}};
            var visited=new List<int>();
            var playback=Task.Run(()=>new Player(new List<Macro>{wait},token.Token,gate,(step,cycle,name)=>{
                visited.Add(step);
                if(step==1){gate.Reset();reached.Set();}
            }).Run(wait,-1,-1));
            if(!reached.Wait(2000) || playback.Wait(160))throw new Exception("Playback did not stay paused.");
            gate.Set();
            if(!playback.Wait(2000) || visited.Count!=2 || visited[0]!=1 || visited[1]!=2)
                throw new Exception("Playback did not resume from the paused step.");
        }
        V6Checks.Run();
        StabilityChecks(path);
        File.WriteAllText(path,"PASS: profile, shortcuts, backup, random timing, pause and cancellation, CSV, removed-action preflight, library recovery, undo budget and error log.\r\n");
    }
    static void StabilityChecks(string path) {
        string dir=path+".stability";
        if(Directory.Exists(dir))Directory.Delete(dir,true);
        Directory.CreateDirectory(dir);
        string library=Path.Combine(dir,"library.json");
        string notice;
        // 1. A missing library starts empty without a notice.
        if(Storage.LoadLibrary(library,out notice)!=null||notice!=null)throw new Exception("A missing library must load as empty.");
        // 2. A corrupt library recovers from .bak and is kept aside, and the next save keeps the backup.
        var good=new Profile();good.Macros.Add(new Macro{Name="보존할 매크로"});
        Storage.Write(library,good);Storage.Write(library,good);
        File.WriteAllText(library,"{ broken");
        var recovered=Storage.LoadLibrary(library,out notice);
        if(recovered==null||recovered.Macros[0].Name!="보존할 매크로"||notice==null)throw new Exception("A corrupt library did not recover from its backup.");
        if(File.Exists(library)||Directory.GetFiles(dir,"library.json.corrupt-*").Length!=1)throw new Exception("The corrupt library was not kept aside.");
        Storage.Write(library,new Profile());
        if(Storage.Read<Profile>(library+".bak").Macros[0].Name!="보존할 매크로")throw new Exception("Saving after recovery overwrote the backup.");
        // 3. A corrupt library with no usable backup starts empty and still keeps the original.
        File.Delete(library+".bak");File.WriteAllText(library,"{ broken");
        if(Storage.LoadLibrary(library,out notice)!=null||notice==null||File.Exists(library)||
           Directory.GetFiles(dir,"library.json.corrupt-*").Length!=2)throw new Exception("An unrecoverable library was not preserved.");
        // 4. Undo history is bounded by level count and by total copied steps.
        var big=new Stack<List<Step>>();
        for(int i=0;i<5;i++)big.Push(Enumerable.Range(0,150000).Select(n=>new Step()).ToList());
        var bounded=Desk.Bounded(big);
        if(bounded.Count!=2||bounded.Peek()!=big.Peek())throw new Exception("Undo history exceeded its step budget or lost the newest snapshot.");
        var many=new Stack<List<Step>>();
        for(int i=0;i<20;i++)many.Push(new List<Step>{new Step{Delay=i}});
        bounded=Desk.Bounded(many);
        if(bounded.Count!=Desk.UndoLevels||bounded.Peek()[0].Delay!=19||bounded.Last()[0].Delay!=8)throw new Exception("Undo history must keep the newest 12 levels in order.");
        var huge=new Stack<List<Step>>();huge.Push(Enumerable.Range(0,Desk.UndoStepBudget+1).Select(n=>new Step()).ToList());
        if(Desk.Bounded(huge).Count!=1)throw new Exception("The newest snapshot must survive even above the budget.");
        // 5. The error log stays near its size limit.
        string previous=ErrorLog.Path;
        try {
            ErrorLog.Path=Path.Combine(dir,"error.log");
            var error=new InvalidOperationException(new string('x',8000));
            for(int i=0;i<80;i++)ErrorLog.Write("검사",error);
            if(new FileInfo(ErrorLog.Path).Length>ErrorLog.MaxBytes+64*1024)throw new Exception("The error log grew past its limit.");
        } finally {ErrorLog.Path=previous;}
        Directory.Delete(dir,true);
    }
    internal static void Desktop(string path) {
        var text=new TextBox{FontSize=22,Name="FixtureInput",Margin=new Thickness(24)};
        System.Windows.Automation.AutomationProperties.SetAutomationId(text,"FixtureInput");
        var board=new Grid{Background=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(23,143,119))};
        text.VerticalAlignment=VerticalAlignment.Top;
        board.Children.Add(text);
        var w=new Window{Title="오토 매크로 · 입력 테스트",Content=board,Width=480,Height=245,Topmost=true,WindowStartupLocation=WindowStartupLocation.CenterScreen};
        var results=new List<string>();
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        w.ContentRendered+=async delegate {
            try {
                w.Activate();text.Focus();
                var h=new WindowInteropHelper(w).Handle;
                for(int attempt=0;attempt<300&&Native.GetForegroundWindow()!=h;attempt++)await Task.Delay(150);
                System.Windows.Input.Keyboard.Focus(text);
                bool registered=Native.RegisterHotKey(h,91,2|1|4|0x4000,121);
                int keyError=registered?0:System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                if(registered)Native.UnregisterHotKey(h,91);
                var m=new Macro{WindowCoords=true};
                using(var recorder=new Recorder(m,h,IntPtr.Zero,k=>false)) {
                    if(Native.GetForegroundWindow()!=h) {
                        File.WriteAllText(path,"PASS: native hook installation.\r\nHotkey registration: "+(registered?"PASS":"Win32 error "+keyError)+
                            "\r\nSKIP: live replay; test window did not receive foreground focus.");
                        return;
                    }
                    if(!registered)throw new System.ComponentModel.Win32Exception(keyError);
                    Native.Char('한');Native.Char('글');await Task.Delay(350);
                    results.Add((text.Text=="한글"?"PASS":"FAIL")+" 03: Korean Unicode input into Windows TextBox.");
                    if(recorder.Finish(false).Count!=0)throw new Exception("Injected input leaked into recording.");
                }
                text.Text="";
                results.Add("PASS: hotkey registration, native hooks and injected-event filtering.");
                w.Activate();text.Focus();
                Func<Step[],Task> play=async steps=>{
                    if(Native.GetForegroundWindow()!=h)throw new InvalidOperationException("The test window lost focus.");
                    m.Steps=new List<Step>(steps);
                    using(var token=new CancellationTokenSource(12000))
                    using(var gate=new ManualResetEventSlim(true))
                        await Task.Run(()=>new Player(new List<Macro>{m},token.Token,gate,delegate{}).Run(m,-1,-1));
                    await Task.Delay(60);
                };
                Action<string> expectText=value=>{
                    if(text.Text!=value)throw new InvalidOperationException("Expected '"+value+"' but received '"+text.Text+"'.");
                };
                text.Text="";text.Focus();
                await play(new[]{new Step{Kind="KeyTap",Code=81,RepeatCount=10,Delay=100}});
                expectText("qqqqqqqqqq");results.Add("PASS 01: Windows TextBox received exactly 10 Q taps.");
                text.Text="";
                m.Repeats=2;
                await play(new[]{new Step{Kind="Group",RepeatCount=3,Children=new List<Step>{
                    new Step{Kind="KeyTap",Code=81,RepeatCount=2},new Step{Kind="KeyTap",Code=69}}}});
                expectText(string.Concat(Enumerable.Repeat("qqe",6)));m.Repeats=1;
                results.Add("PASS 07: single, grouped and whole-macro repeats reached the TextBox in the right order.");
                var events=new List<Tuple<int,long,long>>();
                var watch=Stopwatch.StartNew();
                HwndSource.FromHwnd(h).AddHook((IntPtr window,int message,IntPtr word,IntPtr data,ref bool handled)=>{
                    if((message>=0x100&&message<=0x101)||(message>=0x201&&message<=0x20a))
                        events.Add(Tuple.Create(message,message==0x20a?word.ToInt64():data.ToInt64(),watch.ElapsedMilliseconds));
                    return IntPtr.Zero;
                });
                await play(new[]{new Step{Kind="KeyTap",Code=13},new Step{Kind="KeyTap",Code=13,Extended=true},
                    new Step{Kind="KeyTap",Code=65,HoldMs=500}});
                var downs=events.Where(e=>e.Item1==0x100).ToArray();var ups=events.Where(e=>e.Item1==0x101).ToArray();
                if(downs.Length<3||ups.Length!=3||(downs[0].Item2&0x1000000)!=0||(downs[1].Item2&0x1000000)==0||
                    ups[2].Item3-downs[2].Item3<480)throw new InvalidOperationException("Enter or hold timing differed. Key events: "+String.Join(", ",events.Select(e=>e.Item1.ToString("X")+":"+e.Item2.ToString("X")+"@"+e.Item3)));
                results.Add("PASS 04: Enter and numpad Enter differed, and a 500 ms hold released once.");
                events.Clear();
                await play(new[]{
                    new Step{Kind="MouseTap",Code=1,X=100,Y=115},new Step{Kind="MouseTap",Code=2,X=100,Y=115},
                    new Step{Kind="MouseTap",Code=3,X=100,Y=115},new Step{Kind="Wheel",Code=120,X=100,Y=115},
                    new Step{Kind="Wheel",Code=-120,X=100,Y=115},new Step{Kind="Down",Code=1,X=100,Y=130},
                    new Step{Kind="Move",X=150,Y=140},new Step{Kind="Up",Code=1,X=150,Y=140}});
                var expected=new[]{0x201,0x202,0x204,0x205,0x207,0x208,0x20a,0x20a,0x201,0x202};
                var mouse=events.Where(e=>e.Item1>=0x201).ToArray();
                bool mousePassed=mouse.Select(e=>e.Item1).SequenceEqual(expected)&&(short)(mouse[6].Item2>>16)==120&&
                    (short)(mouse[7].Item2>>16)==-120&&(short)mouse[9].Item2==150;
                results.Add(mousePassed?"PASS 05: left, right, middle, both wheel directions and drag endpoint.":
                    "FAIL 05: mouse message transcript "+string.Join(", ",mouse.Select(e=>e.Item1.ToString("X")+":"+e.Item2.ToString("X"))));
                if(!mousePassed)throw new InvalidOperationException("Wheel or mouse delivery failed.");
                text.Focus();text.Text="";
                m.Csv=path+".csv";
                File.WriteAllText(m.Csv,"이름\r\n민지\r\n다음");
                m.Steps=new List<Step>{new Step{Kind="Text",Value="{{이름}}님"}};
                using(var gate=new ManualResetEventSlim(true))
                    await Task.Run(()=>new Player(new List<Macro>{m},CancellationToken.None,gate,delegate{}).Run(m,0,0));
                await Task.Delay(80);expectText("민지님");m.Csv="";
                results.Add("PASS: selected-step playback read the first CSV row and delivered expanded Korean text.");
                var oldBounds=Native.Client(h);
                w.Left+=30;await Task.Delay(80);
                var newBounds=Native.Client(h);
                await play(new[]{new Step{Kind="MouseTap",Code=1,X=100,Y=115}});
                Native.Point cursor;
                if(oldBounds.X==newBounds.X||!Native.GetCursorPos(out cursor)||cursor.X!=newBounds.X+100||cursor.Y!=newBounds.Y+115)
                    throw new InvalidOperationException("Window-relative click did not follow the moved window.");
                results.Add("PASS 06 (single display): client-relative click followed a moved window.");
                var points=new List<long>();
                var timer=Stopwatch.StartNew();
                using(var gate=new ManualResetEventSlim(true)) {
                    m.Steps=new List<Step>{new Step{Kind="Wait",Delay=100,RepeatCount=30}};
                    await Task.Run(()=>new Player(new List<Macro>{m},CancellationToken.None,gate,(i,r,n)=>points.Add(timer.ElapsedMilliseconds),
                        randomSwitch:()=>true,range:new[]{40,40}).Run(m,-1,-1));
                }
                var intervals=points.Zip(points.Skip(1),(a,b)=>b-a).ToArray();
                if(!intervals.Any(ms=>ms>=50&&ms<100)||!intervals.Any(ms=>ms>=125&&ms<210))
                    throw new InvalidOperationException("Expected both randomized delay bands.");
                results.Add("PASS 08: randomized waits included both bands; measured "+intervals.Min()+"–"+intervals.Max()+" ms.");
                text.Text="";
                await new Desk(true).CheckActiveReservation(h);
                expectText("예약 실행");
                results.Add("PASS 12: a due reservation typed into its active target window.");

                m.Steps=new List<Step>{new Step{Kind="KeyDown",Code=162},new Step{Kind="Wait",Delay=5000}};
                using(var cancel=new CancellationTokenSource())
                using(var gate=new ManualResetEventSlim(true)) {
                    var running=Task.Run(()=>new Player(new List<Macro>{m},cancel.Token,gate,delegate{}).Run(m,-1,-1));
                    await Task.Delay(200);
                    bool pressed=Native.GetAsyncKeyState(162)<0;
                    cancel.Cancel();
                    try{await running;}catch(OperationCanceledException){}
                    if(!pressed||Native.GetAsyncKeyState(162)<0)throw new InvalidOperationException("Cancellation did not release the held Ctrl key.");
                }
                results.Add("PASS 09: cancelling playback released a held Ctrl key.");
                File.WriteAllLines(path,results);
                if(results.Any(result=>result.StartsWith("FAIL")))Environment.ExitCode=1;
            } catch(Exception e) {File.WriteAllLines(path,results);File.WriteAllText(path+".error",e.ToString());Environment.ExitCode=1;}
            finally {w.Close();app.Shutdown();}
        };
        app.Run(w);
    }
}
}

