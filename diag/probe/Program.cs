using System.Collections.Concurrent; using System.Diagnostics; using System.Globalization; using System.Runtime.InteropServices; using System.Text; using System.Text.RegularExpressions;
using Windows.Graphics.Capture; using Windows.Graphics.DirectX; using Windows.Graphics.DirectX.Direct3D11; using Windows.Graphics.Imaging; using Windows.Storage.Streams;
// usage: probe <client.exe> <view> <outDir> <fly:0|1> <groundSeconds>
SetProcessDpiAwarenessContext(-4);
if(args[0]=="watch"){ return Watch(double.Parse(args[1]),double.Parse(args[2])); }
string exe=args[0], view=args[1], outDir=args[2]; bool fly=args[3]=="1"; double groundSec=double.Parse(args[4]); bool drehen=args.Length>5&&args[5]=="drehen", aufstieg=args.Length>5&&args[5]=="aufstieg"; bool leicht=args.Length>5&&args[5]=="leicht", blick=args.Length>5&&args[5]=="blick", gehen=args.Length>5&&args[5]=="gehen", abheben=blick||args.Length>5&&args[5]=="abheben"; bool schliessen=Environment.GetEnvironmentVariable("PROBE_CLOSE")=="1"; bool ringAll=Environment.GetEnvironmentVariable("PROBE_RING")=="alle"; bool serie=drehen||aufstieg||args.Length>5&&args[5]=="serie"; bool dense=blick||args.Length>5&&args[5]=="bilder"; string tag=leicht?"-leicht":drehen?"-drehen":aufstieg?"-aufstieg":serie?"-serie":dense?"-bilder":args.Length>5?"-messung":"";
Directory.CreateDirectory(outDir); string raw=Path.Combine(outDir,"roh"); Directory.CreateDirectory(raw);
Ring ring=leicht?new Ring(330):null; var clock=Stopwatch.StartNew(); double Now()=>clock.Elapsed.TotalSeconds;
var log=TextWriter.Synchronized(new StreamWriter(Path.Combine(raw,view+tag+"-probe.log")){AutoFlush=true});
void Log(string s){ var l=$"{Now():F3} {s.Replace("\n"," / ")}"; log.WriteLine(l); }
void Say(string s){ Log(s); Console.WriteLine($"{Now():F1} {s}"); }
var psi=new ProcessStartInfo(exe){UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=Path.GetDirectoryName(exe)};
psi.ArgumentList.Add("--scene-view"); psi.ArgumentList.Add(view);
psi.Environment.Remove("WYU_WP13_MEASURE"); bool wp13=Environment.GetEnvironmentVariable("PROBE_WP13")=="1"; if(wp13)psi.Environment["WYU_WP13_MEASURE"]="on"; var p=Process.Start(psi); Log("WP13_MEASURE "+(wp13?"on":"unset")); Say($"start pid={p.Id} view={view}");
var client=TextWriter.Synchronized(new StreamWriter(Path.Combine(raw,view+tag+"-client.log")){AutoFlush=true});
p.OutputDataReceived+=(_,e)=>{ if(e.Data!=null) client.WriteLine($"{Now():F3} OUT {e.Data}"); }; p.ErrorDataReceived+=(_,e)=>{ if(e.Data!=null) client.WriteLine($"{Now():F3} ERR {e.Data}"); };
p.BeginOutputReadLine(); p.BeginErrorReadLine();
Process smi=null; try{ var g=new ProcessStartInfo("nvidia-smi","--query-gpu=utilization.gpu,clocks.gr,power.draw,pstate,memory.used --format=csv,noheader,nounits -lms 500"){UseShellExecute=false,RedirectStandardOutput=true}; smi=Process.Start(g); smi.OutputDataReceived+=(_,e)=>{ if(e.Data!=null) Log("GPU "+e.Data);}; smi.BeginOutputReadLine(); }catch(Exception e){Log("smi "+e.Message);}
long ownUntil=0; bool foreign=false; uint Last(){ var l=new Li{s=8}; GetLastInputInfo(ref l); return l.t; } uint seen=Last(), foreignTick=args.Length>7?uint.Parse(args[7]):seen, ownTick=0; bool stopGuard=false;
bool looking=false; long tolerated=-1000000, burst=0; int burstN=0; P quiet; GetCursorPos(out quiet);
void Foreign(string why,uint t){ foreignTick=t; if(!foreign){foreign=true; Log("FOREIGN INPUT "+why);} }
var guard=new Thread(()=>{ while(!stopGuard){ var t=Last(); long now=Environment.TickCount64; bool own=now<=Volatile.Read(ref ownUntil); GetCursorPos(out var c);
  if(!own) for(int v=1;v<255;v++) if((GetAsyncKeyState(v)&0x8000)!=0){ Foreign("key/button "+v.ToString("X"),t); break; }
  if(t!=seen){ seen=t; if(own) ownTick=t; else if(now-burst<=400) { if(++burstN>4) Foreign("more than 4 ticks in one pulse",t); }
    else if(now-tolerated>=55000){ tolerated=burst=now; burstN=1; Log($"jiggle tolerated {quiet.X},{quiet.Y} -> {c.X},{c.Y}"); }
    else Foreign($"movement {now-tolerated} ms after last pulse",t);
    if(!own&&!looking&&!foreign&&(Math.Abs(c.X-quiet.X)>8||Math.Abs(c.Y-quiet.Y)>8)&&!Centred(c)) Foreign($"large movement {quiet.X},{quiet.Y} -> {c.X},{c.Y}",t); }
  else if(!looking) quiet=c;
  Thread.Sleep(15);} }){IsBackground=true};
bool Centred(P c){ try{ var w=GetForegroundWindow(); GetClientRect(w,out var r); var o=new P(); ClientToScreen(w,ref o); return Math.Abs(c.X-o.X-r.R/2)<=12&&Math.Abs(c.Y-o.Y-r.B/2)<=12; }catch{return false;} }
guard.Start();
int rc=0; GraphicsCaptureSession session=null; var pend=new ConcurrentQueue<string>(); var tasks=new ConcurrentBag<Task>();
try{
 nint h=0; while(h==0){ if(p.HasExited) throw new Exception($"client exited {p.ExitCode} before window"); p.Refresh(); h=p.MainWindowHandle; if(Now()>120) throw new Exception("no window"); Thread.Sleep(30);} 
 Say("window "+Title(h));
 void Focus(){ if(GetForegroundWindow()==h) return; SetForegroundWindow(h); Thread.Sleep(150); if(GetForegroundWindow()==h){Log("focus via SetForegroundWindow");return;}
  GetWindowRect(h,out var b); GetCursorPos(out var prev); var t=new P{X=(b.L+b.R)/2,Y=b.T+16}; if(WindowFromPoint(t)!=h){Log("title covered"); return;} if(foreign)return; Volatile.Write(ref ownUntil,Environment.TickCount64+250); SetCursorPos(t.X,t.Y); mouse_event(2,0,0,0,0); mouse_event(4,0,0,0,0); SetCursorPos(prev.X,prev.Y); Thread.Sleep(150); Log("focus via title click="+(GetForegroundWindow()==h)); }
 bool Key(int k){ if(foreign)return false; for(int i=0;i<5&&GetForegroundWindow()!=h;i++){Focus();Thread.Sleep(100);} if(GetForegroundWindow()!=h){Say($"key {k:X} NOT sent, no focus");return false;} PostMessage(h,0x100,k,1); Thread.Sleep(60); PostMessage(h,0x101,k,unchecked((nint)0xC0000001)); Log($"key {k:X}"); return true; }
 // exact 1920x1080 client area
 bool gross=Environment.GetEnvironmentVariable("PROBE_MAX")=="1", groesse=Environment.GetEnvironmentVariable("PROBE_RESIZE")=="1"; double lastSize=0; int sizeN=0;
 void Resize(int cw0,int ch0){ GetWindowRect(h,out var w); GetClientRect(h,out var c); SetWindowPos(h,0,0,0,cw0+(w.R-w.L)-c.R,ch0+(w.B-w.T)-c.B,0x16); Log($"RESIZE {cw0}x{ch0}"); }
 void Size(){ if(gross){ ShowWindow(h,3); Thread.Sleep(300); GetClientRect(h,out var m); Say($"maximised client {m.R}x{m.B}"); return; } GetWindowRect(h,out var w); GetClientRect(h,out var c); int ow=1920+(w.R-w.L)-c.R, oh=1080+(w.B-w.T)-c.B; SetWindowPos(h,0,Math.Max(w.L,40),Math.Max(0,Math.Min(w.T,40)),ow,oh,0x14); GetClientRect(h,out c); Say($"client {c.R}x{c.B} dpi={GetDpiForWindow(h)}"); }
 Thread.Sleep(500); Size();
 // capture
 nint dev,ctx; int hr=D3D11CreateDevice(0,1,0,0x20,0,0,7,out dev,out _,out ctx); if(hr<0) throw new Exception("d3d "+hr);
 var iid=new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c"); Marshal.QueryInterface(dev,in iid,out var dxgi); CreateDirect3D11DeviceFromDXGIDevice(dxgi,out var insp);
 var device=WinRT.MarshalInterface<IDirect3DDevice>.FromAbi(insp);
 var item=GraphicsCaptureItem.TryCreateFromWindowId(new Windows.UI.WindowId((ulong)h)); if(item==null) throw new Exception("capture item null");
 var size=item.Size; var pool=Direct3D11CaptureFramePool.CreateFreeThreaded(device,DirectXPixelFormat.B8G8R8A8UIntNormalized,3,size);
 session=pool.CreateCaptureSession(item); session.IsCursorCaptureEnabled=false; try{session.IsBorderRequired=false;}catch{} 
 var frames=new List<double>(); var fl=new object(); var off=(DateTime.UtcNow, 0);
 pool.FrameArrived+=(s,_)=>{ using var f=s.TryGetNextFrame(); if(f==null)return; if(f.ContentSize!=size){ size=f.ContentSize; pool.Recreate(device,DirectXPixelFormat.B8G8R8A8UIntNormalized,3,size); Log($"capture size {size.Width}x{size.Height}"); return; }
  double t=Now()-(Stopwatch.GetTimestamp()*1.0/Stopwatch.Frequency-f.SystemRelativeTime.TotalSeconds); lock(fl)frames.Add(t); ring?.Frame(f.Surface,t);
  if(pend.TryDequeue(out var name)){ try{ var bmp=SoftwareBitmap.CreateCopyFromSurfaceAsync(f.Surface,BitmapAlphaMode.Ignore).AsTask().Result; tasks.Add(Task.Run(()=>Save(bmp,h,name))); }catch(Exception e){Log("shot failed "+e.Message);} } };
 if(ring!=null){ ring.Init(dev,ctx); } session.StartCapture();
 string perf="",side=""; double lastPerf=0; 
 void Poll(){ if(foreign)throw new Exception("foreign input"); var a=Overlay(h,"WYU performance | "); var b=Overlay(h,"WYU sidebar | "); if(a!=perf&&(Now()-lastPerf>0.2||perf=="")){perf=a;lastPerf=Now();Log("PERF "+a);} if(b!=side){side=b;Log("SIDE "+b);} }
 void Shot(string n){ pend.Enqueue(Path.Combine(raw,$"{view}-{n}.png")); Log("SHOT "+n); }
 void Burst(string n,int c){ for(int q=0;q<c;q++)pend.Enqueue(Path.Combine(raw,$"{view}-s-{n}-{q:D2}.png")); Log("BURST "+n+" "+c+" | "+perf); }
 double[] Stats(double a,double b,out double fps,out double worst,out double low){ double[] x; lock(fl)x=frames.Where(t=>t>=a&&t<=b).ToArray(); var d=new List<double>(); for(int i=1;i<x.Length;i++)d.Add((x[i]-x[i-1])*1000); d.Sort(); fps=x.Length/(b-a); worst=d.Count>0?d[^1]:0; low=d.Count>0?1000/d[(int)(d.Count*.99)]:0; return x; }
 void Report(string ph,double a,double b){ if(b-a<0.3)return; Stats(a,b,out var f,out var w,out var l); int slow; lock(fl){var x=frames.Where(t=>t>=a&&t<=b).ToArray(); slow=0; for(int i=1;i<x.Length;i++) if(x[i]-x[i-1]>0.034)slow++;} Say($"PHASE {ph} {b-a:F1}s shown={f:F1}fps 1%low={l:F1}fps worst={w:F0}ms gaps>34ms={slow}"); }
 double ready=-1; while(ready<0){ if(p.HasExited)throw new Exception($"client exited {p.ExitCode}"); if(Now()>45)throw new Exception("not ready; last: "+perf+" | "+side); Poll(); if(perf.Contains("admitted")||perf.Contains("certified sky")||(perf.Contains("reason=DormantEmission")&&perf.Contains("(advancing)"))||(perf.Contains("fallback")&&Now()>30))ready=Now(); Thread.Sleep(50);} 
 Say("ready: "+perf); GetClientRect(h,out var cc); if(!gross&&(cc.R!=1920||cc.B!=1080))Size();
 Shot("boden-0s"); Key(0x70); double g0=Now()+3; int gi=1; double nxt=Now()+(blick?1:4);
 while(Now()<g0+groundSec){ if(p.HasExited)throw new Exception("client exited"); Poll(); if(Now()>nxt&&dense){Shot(blick?FormattableString.Invariant($"boden-t{Now():F1}"):$"boden-{gi*5}s");gi++;nxt+=blick?.5:7;} Thread.Sleep(50);} 
 if(gehen){ Focus(); Say("gehen von "+Regex.Match(perf,@"X [^/]*").Value); double w0=Now(); while(Now()-w0<16&&GetForegroundWindow()==h){ Poll(); PostMessage(h,0x100,0x57,1); Thread.Sleep(40);} PostMessage(h,0x101,0x57,unchecked((nint)0xC0000001)); Thread.Sleep(400); Poll(); Say("gehen bis "+Regex.Match(perf,@"X [^/]*").Value); Shot("ende"); Report("gehen",w0,Now()-.4); }
 if(aufstieg)Burst("stand",6); else if(drehen){
   P Mid(){ GetClientRect(h,out var c); var o=new P(); ClientToScreen(h,ref o); return new P{X=o.X+c.R/2,Y=o.Y+c.B/2}; }
   int Look(int dx,int dy,int steps){ looking=true; try{ int done=0; for(int q=0;q<steps;q++){ Poll(); if(GetForegroundWindow()!=h)return done; var m=Mid(); double w=Now(); while(true){ GetCursorPos(out var c); if(c.X==m.X&&c.Y==m.Y)break; if(Now()-w>1)return done; Thread.Sleep(1);} SetCursorPos(m.X+dx,m.Y+dy); done++; } Thread.Sleep(60); return done; }finally{looking=false;} }
   void Pitch(double t){ int a=Look(0,-250,12); int px=(int)Math.Round((1.4-t)/0.0025); int b=Look(0,100,px/100); int e=Look(0,px%100,px%100==0?0:1); Log($"PITCH {t} steps {a},{b},{e}"); Thread.Sleep(900); }
   void Turn2(string n,int dx,int steps,int c){ Focus(); Thread.Sleep(100); int pre=Look(dx,0,4); Burst(n,c); int d=Look(dx,0,steps); Log($"TURN {n} dx={dx} steps={pre}+{d} | {perf}"); }
   void Walk(string n,int k,double sec,int c){ Focus(); double w0=Now(); bool shot=false; while(Now()-w0<sec&&GetForegroundWindow()==h){ Poll(); PostMessage(h,0x100,k,1); if(!shot&&Now()-w0>0.8){Burst(n,c);shot=true;} Thread.Sleep(40);} PostMessage(h,0x101,k,unchecked((nint)0xC0000001)); Log("WALK "+n+" | "+Regex.Match(perf,@"X [^/]*").Value); }
   Focus(); Thread.Sleep(300); Pitch(0.45); Burst("himmel-stand",6); Thread.Sleep(700);
   Turn2("himmel-schnell",45,26,6); Burst("himmel-stopp",6); Thread.Sleep(900); Turn2("himmel-zurueck",-45,26,6); Thread.Sleep(900);
   Turn2("himmel-langsam",8,30,6); Thread.Sleep(700); Turn2("himmel-langsam-zurueck",-8,30,2); Thread.Sleep(700);
   Walk("himmel-gehen",0x57,2.5,6); Thread.Sleep(700);
   Pitch(-0.08); Burst("boden-stand",6); Thread.Sleep(600); Turn2("boden-schnell",45,56,10); Burst("boden-stopp",6); Thread.Sleep(900); Turn2("boden-zurueck",-45,56,10); Thread.Sleep(900); Walk("boden-gehen",0x53,3,8); Thread.Sleep(500); Pitch(0.45); }
  else if(serie){ Burst("stand",6); Thread.Sleep(600);
   void Turn(string n,int dx,int dy,int steps,int c){ Focus(); if(GetForegroundWindow()!=h)return; Poll(); Burst(n,c); for(int q=0;q<steps&&GetForegroundWindow()==h;q++){ GetCursorPos(out var cp); if(q%10==0)Log($"cursor {cp.X},{cp.Y}"); SetCursorPos(cp.X+dx,cp.Y+dy); Thread.Sleep(16);} Poll(); Log("TURN "+n+" end | "+perf); }
   Turn("dreh-schnell",45,0,30,8); Burst("dreh-stopp",6); Thread.Sleep(700); Turn("dreh-zurueck",-45,0,30,8); Thread.Sleep(700); Turn("dreh-langsam",8,0,40,6); Thread.Sleep(300); Turn("dreh-langsam-zurueck",-8,0,40,2); Thread.Sleep(500); }
 Report("boden",g0,Now()); Say("ground perf: "+perf); Say("focus="+(GetForegroundWindow()==h));
 if(fly){ Focus(); if(ring!=null){ GetClientRect(h,out var rc0); var ro=new P(); ClientToScreen(h,ref ro); DwmGetWindowAttribute(h,9,out Rc rw,16); ring.Crop(ro.X-rw.L,ro.Y-rw.T,rc0.R,rc0.B); ring.Mode=2; } double f0=Now(); if(!Key(0x75)) throw new Exception("no focus for flight");
  string ph="takeoff"; double ps=Now(), lastShot=0, lost=0; int lastK=0; int n=0, refocus=0, walks=0; double band0=Now(); string band=""; bool started=false; var phRe=new Regex(@"Flight: (\w+)\nPad altitude ([\d.\-]+) m\nSpeed ([\d.]+)");
  while(true){ if(p.HasExited)throw new Exception("client exited in flight "+p.ExitCode); Poll(); var m=phRe.Match(side);
   if(m.Success){ started=true; string cur=m.Groups[1].Value; double alt=double.Parse(m.Groups[2].Value,CultureInfo.InvariantCulture); 
     if(cur!=ph){Report(ph,ps,Now());ph=cur;ps=Now();Say("phase "+ph+" alt="+alt+" | "+perf);} 
     if(ring!=null) ring.Mode=ph=="Ascent"?(!ringAll&&alt>45&&alt<105?2:1):ph=="Injection"&&Now()-ps<.4?1:ph=="Descent"?(!ringAll&&alt>45?2:1):ph=="FinalApproach"?(ringAll?1:2):0;
     if(schliessen&&ph=="Ascent"&&alt>40){Say("schliessen im Flug alt="+alt);break;}
     if(abheben&&(ph=="Injection"||ph=="Orbit")&&Now()-ps>.6){Say("abheben fertig");break;}
     if(serie){ int k0=ph=="Ascent"&&alt>=60?1:ph=="Injection"?2:ph=="Orbit"&&Now()-ps>2?3:ph=="Orbit"&&Now()-ps>12?4:(ph=="Descent"&&alt<=140||ph=="FinalApproach")?5:0; if(ph=="Orbit"&&Now()-ps>12)k0=4; if(k0!=0&&k0!=lastK){ lastK=k0; if(k0==2)Burst("injection",6); if(k0==3)Burst("orbit1",6); if(k0==4)Burst("orbit2",6);} if((k0==1||k0==5)&&pend.IsEmpty){ pend.Enqueue(Path.Combine(raw,$"{view}-f-{n:D3}-{ph}-{alt:F0}m.png")); Log($"FSHOT {n:D3} {ph} {alt} | {perf}"); n++; } }
     if(groesse&&(ph=="Descent"&&alt<80||ph=="FinalApproach")&&alt>8&&Now()-lastSize>.45){ lastSize=Now(); if(sizeN++%2==0)Resize(1600,900); else Resize(1920,1080); }
     double iv=!dense?1e9:(gross||groesse)&&(ph=="Descent"&&alt<80||ph=="FinalApproach")?.05:ph=="Orbit"?4:ph is "Ascent" or "Descent"&&alt>70?0.12:0.3; if(Now()-lastShot>iv){Shot($"{n:D3}-{ph}-{alt:F0}m");n++;lastShot=Now();} }
   else if(started&&side.Contains("Touchdown")){Report(ph,ps,Now());Say("touchdown");break;}
   else if(!started&&side.Contains("Takeoff blocked")){ if(abheben||leicht){Say("takeoff blocked, no walk");break;} if(++walks>14){Say("takeoff blocked everywhere");break;} int[] dirs={0x53,0x53,0x41,0x41,0x53,0x53,0x41,0x41,0x57,0x41,0x53,0x53,0x41,0x41}; int k=args.Length>6&&walks<=args[6].Length?args[6][walks-1]:dirs[walks-1]; Focus(); if(GetForegroundWindow()!=h){Say("no focus to walk");break;} Say($"takeoff blocked, walk {(char)k} #{walks}"); double w0=Now(); while(Now()-w0<2.5&&GetForegroundWindow()==h){PostMessage(h,0x100,k,1);Thread.Sleep(50);Poll();} PostMessage(h,0x101,k,unchecked((nint)0xC0000001)); Thread.Sleep(300); Say("pos "+Regex.Match(perf,@"X [^/]*").Value); Shot($"weg-{walks}"); if(view=="layers-rain"&&walks>=5)Burst($"weg{walks:D2}",5); side=""; Thread.Sleep(3500); Poll(); side=""; Key(0x75); Thread.Sleep(200); f0=Now(); double q=Now(); while(Now()-q<6&&!Overlay(h,"WYU sidebar | ").Contains("Flight:")&&!(Overlay(h,"WYU sidebar | ").Contains("Takeoff blocked")&&Now()-q>1.2)) Thread.Sleep(20); side=""; ps=Now(); }
   else if(!started&&Now()-f0>25){Say("flight did not start: "+side);break;}
   if(Now()-f0>420){Say("flight timeout: "+side);break;}
   if(GetForegroundWindow()!=h){ if(lost==0){lost=Now();Say("focus lost");} else if(Now()-lost>8&&refocus<4){refocus++;Focus();lost=GetForegroundWindow()==h?0:Now();} } else if(lost!=0){Say("focus back");lost=0;}
   Thread.Sleep(serie||leicht||abheben?8:30);} if(ring!=null){Thread.Sleep(350);ring.Mode=0;} 
  if(serie)Burst("gelandet",6); if(!abheben){ double l0=Now()+(leicht?.2:2); while(Now()<l0+(leicht?3:5)){Poll();Thread.Sleep(50);} if(dense)Shot("nach-landung"); Report("nach-landung",l0,Now()); } }
 lock(fl)File.WriteAllLines(Path.Combine(raw,view+tag+"-frames.txt"),frames.Select(t=>t.ToString("F4")));
 Thread.Sleep(abheben?50:500); if(schliessen){PostMessage(h,0x10,0,0);Say("WM_CLOSE");} else Key(abheben&&fly?0x1B:0x79); if(!p.WaitForExit(30000)){Say("F10 did not close; closing window: "+side); PostMessage(h,0x10,0,0); if(!p.WaitForExit(20000)){Say("STILL OPEN pid "+p.Id);rc=3;}} 
 if(p.HasExited)Say("client exit code "+p.ExitCode); if(ring!=null){ session.Dispose(); session=null; Thread.Sleep(200); Say("saving "+ring.Count+" dropped "+ring.Dropped); ring.Save(raw,view); }
}catch(Exception e){ Say("ERROR "+e.Message); rc=foreign?7:2; if(!p.HasExited){ PostMessage(p.MainWindowHandle,0x10,0,0); Say(p.WaitForExit(20000)?"closed "+p.ExitCode:"STILL OPEN pid "+p.Id);} }
finally{ stopGuard=true; File.WriteAllText(Path.Combine(outDir,"eingabe.txt"),$"{ownTick} {foreignTick}"); session?.Dispose(); Task.WaitAll(tasks.ToArray()); if(smi is {HasExited:false})smi.Kill(); }
return rc;
static void Save(SoftwareBitmap b,nint h,string name){ GetClientRect(h,out var c); var o=new P(); ClientToScreen(h,ref o); DwmGetWindowAttribute(h,9,out Rc w,16); int x=Math.Max(0,o.X-w.L),y=Math.Max(0,o.Y-w.T);
 using var ms=new InMemoryRandomAccessStream(); var e=BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId,ms).AsTask().Result; e.SetSoftwareBitmap(b); if(c.R>0&&x+c.R<=b.PixelWidth&&y+c.B<=b.PixelHeight) e.BitmapTransform.Bounds=new BitmapBounds{X=(uint)x,Y=(uint)y,Width=(uint)c.R,Height=(uint)c.B}; e.FlushAsync().AsTask().Wait(); ms.Seek(0); using var fs=File.Create(name); ms.AsStreamForRead().CopyTo(fs); }
static int Watch(double need,double max){ var sw=Stopwatch.StartNew(); uint T(){var l=new Li{s=8};GetLastInputInfo(ref l);return l.t;} uint seen=T(); double quietFrom=-Math.Min(need,unchecked((uint)Environment.TickCount-seen)/1000.0), pulse=-1e9, burst=-1e9; int n=0; GetCursorPos(out var q); int foreignN=0;
 while(true){ double now=sw.Elapsed.TotalSeconds; var t=T(); GetCursorPos(out var c); string why=null; for(int v=1;v<255;v++) if((GetAsyncKeyState(v)&0x8000)!=0){why="key/button";break;}
  if(t!=seen){ seen=t; int dx=c.X-q.X,dy=c.Y-q.Y; bool small=Math.Abs(dx)<=8&&Math.Abs(dy)<=8; if(now-burst<=.4){ if(++n>4)why="long movement"; } else if(now-pulse>=55){ pulse=burst=now;n=1; Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff} pulse {dx},{dy}"); } else why="movement"; if(!small)why=$"large movement {dx},{dy}"; } else q=c;
  if(why!=null){ if(now-quietFrom>1||foreignN==0)Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff} foreign: {why}"); foreignN++; quietFrom=now; q=c; }
  if(now-quietFrom>=need){ Console.WriteLine($"{DateTime.Now:HH:mm:ss} quiet for {now-quietFrom:F0}s"); return 0; } if(now>max){ Console.WriteLine($"{DateTime.Now:HH:mm:ss} no quiet within {max:F0}s, foreign events {foreignN}"); return 9; } Thread.Sleep(15); } }
static string Title(nint w){var s=new StringBuilder(2048);GetWindowText(w,s,2048);return s.ToString();}
static string Overlay(nint owner,string prefix){string r="";EnumWindows((w,_)=>{if(GetWindow(w,4)!=owner||!IsWindowVisible(w))return true;var t=Title(w);if(!t.StartsWith(prefix,StringComparison.Ordinal))return true;r=t[prefix.Length..].Replace("\r","");return false;},0);return r;}
[DllImport("user32.dll")]static extern bool SetProcessDpiAwarenessContext(nint c);[DllImport("user32.dll")]static extern uint GetDpiForWindow(nint h);
[DllImport("user32.dll")]static extern bool EnumWindows(V v,nint d);[DllImport("user32.dll")]static extern nint GetWindow(nint w,uint c);[DllImport("user32.dll")]static extern bool IsWindowVisible(nint w);
[DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern int GetWindowText(nint w,StringBuilder s,int n);[DllImport("user32.dll")]static extern nint GetForegroundWindow();[DllImport("user32.dll")]static extern bool SetForegroundWindow(nint h);
[DllImport("user32.dll")]static extern bool GetWindowRect(nint h,out Rc r);[DllImport("user32.dll")]static extern bool GetClientRect(nint h,out Rc r);[DllImport("user32.dll")]static extern bool ClientToScreen(nint h,ref P p);
[DllImport("user32.dll")]static extern short GetAsyncKeyState(int v);[DllImport("user32.dll")]static extern bool GetLastInputInfo(ref Li l);[DllImport("user32.dll")]static extern bool GetCursorPos(out P p);[DllImport("user32.dll")]static extern bool SetCursorPos(int x,int y);[DllImport("user32.dll")]static extern nint WindowFromPoint(P p);[DllImport("user32.dll")]static extern void mouse_event(uint f,uint x,uint y,uint d,nuint e);
[DllImport("user32.dll")]static extern bool SetWindowPos(nint h,nint a,int x,int y,int w,int hh,uint f);[DllImport("user32.dll")]static extern bool ShowWindow(nint h,int c);[DllImport("user32.dll")]static extern bool PostMessage(nint h,uint m,nint w,nint l);
[DllImport("dwmapi.dll")]static extern int DwmGetWindowAttribute(nint h,int a,out Rc r,int n);
[DllImport("d3d11.dll")]static extern int D3D11CreateDevice(nint a,int t,nint s,uint f,nint l,uint n,uint v,out nint d,out int fl,out nint c);[DllImport("d3d11.dll")]static extern int CreateDirect3D11DeviceFromDXGIDevice(nint d,out nint i);
unsafe class Ring{ readonly int n; byte*[] mem; double[] ts; int w,hh; nint dev,ctx; const int D=4; nint[] st=new nint[D]; double[] stT=new double[D]; int head,tail,skip; int cx,cy,cw,ch; readonly object o=new(); public volatile int Mode; public int Count,Dropped; const int Max=2400*1400*4;
 public Ring(int n){ this.n=n; mem=new byte*[n]; ts=new double[n]; Parallel.For(0,n,i=>{ mem[i]=(byte*)NativeMemory.Alloc(1960*1160*4); new Span<byte>(mem[i],1960*1160*4).Fill(1); }); }
 static nint F(nint c,int s)=>(*(nint**)c)[s];
 public void Init(nint d,nint c){ dev=d; ctx=c; var m=new Guid("9B7E4E00-342C-4106-A19F-4F2704F689F0"); if(Marshal.QueryInterface(c,in m,out var mt)>=0){ ((delegate* unmanaged<nint,int,int>)F(mt,5))(mt,1); Marshal.Release(mt);} }
 public void Crop(int x,int y,int a,int b){ cx=Math.Max(0,x); cy=Math.Max(0,y); cw=a; ch=b; }
 void Pull(){ int k=tail%D; int* map=stackalloc int[4]; int hr=((delegate* unmanaged<nint,nint,uint,int,uint,int*,int>)F(ctx,14))(ctx,st[k],0,1,0,map); if(hr>=0){ byte* src=*(byte**)map; int pitch=map[2]; if(Count<n&&(long)w*hh*4<=1960L*1160*4){ for(int y=0;y<hh;y++) System.Buffer.MemoryCopy(src+(long)y*pitch,mem[Count]+(long)y*w*4,w*4,w*4); ts[Count++]=stT[k]; } else Dropped++; ((delegate* unmanaged<nint,nint,uint,void>)F(ctx,15))(ctx,st[k],0); } tail++; }
 public void Frame(IDirect3DSurface s,double t){ lock(o){ int m=Mode; bool take=m==1||m==2&&(++skip&1)==0; if(tail<head&&(!take||head-tail>=D-1)) Pull(); if(!take) return;
  var su=WinRT.MarshalInterface<IDirect3DSurface>.FromManaged(s); var ia=new Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1"); Marshal.QueryInterface(su,in ia,out var acc); var it=new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c"); nint tex; ((delegate* unmanaged<nint,Guid*,nint*,int>)F(acc,3))(acc,&it,&tex);
  uint* de=stackalloc uint[11]; ((delegate* unmanaged<nint,uint*,void>)F(tex,10))(tex,de);
  if(st[0]==0){ w=(int)de[0]; hh=(int)de[1]; de[2]=1; de[3]=1; de[7]=3; de[8]=0; de[9]=0x20000; de[10]=0; for(int i=0;i<D;i++){ nint q; int hr=((delegate* unmanaged<nint,uint*,nint,nint*,int>)F(dev,5))(dev,de,0,&q); if(hr<0) throw new Exception("staging "+hr); st[i]=q; } }
  if((int)de[0]==w&&(int)de[1]==hh){ int k=head%D; ((delegate* unmanaged<nint,nint,nint,void>)F(ctx,47))(ctx,st[k],tex); stT[k]=t; head++; } else Dropped++;
  Marshal.Release(tex); Marshal.Release(acc); Marshal.Release(su); } }
 public void Save(string raw,string view){ Parallel.For(0,Count,new ParallelOptions{MaxDegreeOfParallelism=12},i=>{ var row=new byte[cw*ch*3]; for(int y=0;y<ch;y++) for(int x=0;x<cw;x++){ byte* q=mem[i]+((long)(y+cy)*w+x+cx)*4; int d=(y*cw+x)*3; row[d]=q[2]; row[d+1]=q[1]; row[d+2]=q[0]; }
   Png(Path.Combine(raw,FormattableString.Invariant($"{view}-r-{i:D3}-t{ts[i]:F3}.png")),row); }); }
 void Png(string f,byte[] rgb){ using var fs=File.Create(f); fs.Write(new byte[]{137,80,78,71,13,10,26,10}); void C(string t,byte[] d){ var b=new byte[4+d.Length]; Encoding.ASCII.GetBytes(t,b); d.CopyTo(b,4); var l=new byte[4]; System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(l,d.Length); fs.Write(l); fs.Write(b); System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(l,Crc(b)); fs.Write(l); }
  var ih=new byte[13]; System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(ih,cw); System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(ih.AsSpan(4),ch); ih[8]=8; ih[9]=2; C("IHDR",ih); using var ms=new MemoryStream(); using(var z=new System.IO.Compression.ZLibStream(ms,System.IO.Compression.CompressionLevel.Fastest,true)){ var cur=new byte[cw*3+1]; cur[0]=1; for(int y=0;y<ch;y++){ int o0=y*cw*3; for(int x=0;x<cw*3;x++) cur[x+1]=(byte)(rgb[o0+x]-(x>=3?rgb[o0+x-3]:0)); z.Write(cur); } } C("IDAT",ms.ToArray()); C("IEND",[]); }
 static readonly uint[] T=Enumerable.Range(0,256).Select(i=>{uint c=(uint)i; for(int k=0;k<8;k++)c=(c&1)!=0?0xEDB88320^(c>>1):c>>1; return c;}).ToArray(); static uint Crc(byte[] b){ uint c=~0u; foreach(var x in b)c=T[(c^x)&255]^(c>>8); return ~c; } }
delegate bool V(nint w,nint d); struct Li{public uint s,t;} struct P{public int X,Y;} struct Rc{public int L,T,R,B;}
