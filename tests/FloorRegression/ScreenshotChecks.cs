using System.Reflection;
using TarkovMapLite;

internal static class ScreenshotChecks
{
    const BindingFlags Flags=BindingFlags.Instance|BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public;
    static object? Call(object o,string n,params object?[] args)=>o.GetType().GetMethod(n,Flags)!.Invoke(o,args);
    static T Field<T>(object o,string n)=>(T)o.GetType().GetField(n,Flags)!.GetValue(o)!;
    static void Set(object o,string n,object value)=>o.GetType().GetField(n,Flags)!.SetValue(o,value);
    internal static int Run()
    {
        var checks=0;void Check(bool ok,string text){if(!ok)throw new Exception(text);checks++;}
        var root=Path.Combine(Path.GetTempPath(),"shot-checks-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        var previous=Environment.GetEnvironmentVariable("TARKOVMAPLITE_LOGS");var emptyLogs=Directory.CreateDirectory(Path.Combine(root,"logs"));Environment.SetEnvironmentVariable("TARKOVMAPLITE_LOGS",emptyLogs.FullName);
        var now=DateTime.Now;var lower=now.AddMinutes(-2);
        string Shot(string x,DateTime time,string suffix="",string rotation="0, 0, 0, 1")
        {var path=Path.Combine(root,$"2026-11-23[12-34]_{x}, 2, 3_{rotation}_0{suffix}.png");File.WriteAllText(path,"test");File.SetLastWriteTime(path,time);return path;}
        try
        {
            var first=Shot("10",now.AddSeconds(-9));var unrelated=Path.Combine(root,"desktop.png");File.WriteAllText(unrelated,"not a game screenshot");File.SetLastWriteTime(unrelated,now);
            var player=new PlayerLocator{NotBefore=lower};player.UseFolder(root);var changes=0;player.Changed+=()=>changes++;
            player.Poll();Check(player.Current?.X==10,"Unrelated newer PNG masked valid position");Check(changes==1,"First position did not signal change");
            player.Poll();Check(changes==1 && player.Current?.X==10,"Unchanged screenshot was republished");
            Check(player.NewestInFolder()?.X==10,"Manual screenshot test still picks non-coordinate PNG");
            var second=Shot("20",now.AddSeconds(-5));player.Poll();Check(player.Current?.X==20,"New screenshot did not refresh position");
            var future=Shot("999",now.AddDays(10));player.Poll();Check(player.Current?.X==20,"Future-dated screenshot locked position");
            var restarted=new PlayerLocator{NotBefore=lower};restarted.UseFolder(root);restarted.Poll();Check(restarted.Current?.X==20,"Bad timestamp survived restart and blocked valid shot");
            File.AppendAllText(second,"changed");File.SetLastWriteTime(second,now.AddSeconds(-3));player.Poll();Check(changes==3,"Same-path screenshot rewrite was ignored");
            var scientific=Shot("+3e1",now.AddSeconds(-1),rotation:"-2.87E-05, +0.001, .5, 1.");player.Poll();
            Check(player.Current?.X==30 && double.IsFinite(player.Current.ForwardX),"Scientific quaternion or signed coordinate not parsed");
            var invalid=Shot("1e999",now);Check(PlayerLocator.Parse(new FileInfo(invalid))==null,"Non-finite position accepted");player.Poll();Check(player.Current?.X==30,"Malformed newest coordinates masked valid shot");
            Check(player.ScanReport.Contains("格式无效") && player.ScanReport.Contains("未来时间"),"Diagnostic scan counts missing");
            player.NotBefore=now.AddSeconds(1);Check(player.Current==null,"New raid retained old position");player.Poll();Check(player.Current==null && player.ReadProblem,"Old screenshot passed new-raid cutoff");
            var autoReport=player.ScanReport;
            Check(player.NewestInFolder()?.X==30 && player.ScanReport==autoReport && player.Current==null,"Manual preview overwrote automatic cutoff or diagnostic evidence");
            File.SetLastWriteTime(scientific,now.AddSeconds(2));player.Poll();Check(player.Current?.X==30,"Same path could not be consumed in new raid");
            player.UseFolder(Path.Combine(root,"no-such-folder"));Check(player.Current==null,"Folder change retained old position");player.Poll();Check(player.Status.Contains("不存在"),"Missing folder diagnostic lost");player.UseFolder(root);
            // Test the form chain without the network task refresh or any installed game.
            TarkovData.LoadCached();using var form=new MapForm();_=form.Handle;Call(form,"FillMapCombo");Call(form,"ApplyMap",false);
            var locator=Field<PlayerLocator>(form,"_player");locator.NotBefore=lower;locator.UseFolder(root);Call(form,"StartLocationPolling");
            Check(Field<System.Windows.Forms.Timer>(form,"_timer").Enabled && locator.NotBefore==lower,"Starting polling moved screenshot cutoff or failed to enable timer");
            locator.Poll();Call(form,"UpdateStatus");Check(Field<Label>(form,"_status").Text.Contains("等待游戏日志识别地图"),"Missing map binding disguised as successful position");
            var canvas=Field<MapCanvas>(form,"_canvas");
            var previewMap=canvas.PlayerMapKey;
            Check(canvas.PlayerPosition!=null && previewMap==canvas.Map?.Key && Field<Label>(form,"_status").Text.Contains("临时投影"),"Unbound live fix was hidden or not labelled");
            Call(form,"SelectMap",previewMap=="woods"?"customs":"woods",false);
            Check(canvas.PlayerMapKey==previewMap,"Unbound screenshot followed an unrelated map");
            // Anchor this case to the actual form lifetime. A cold load can take more than two seconds.
            var log=Field<TaskLog>(form,"_log");var eventAt=DateTime.Now;
            File.SetLastWriteTime(scientific,eventAt.AddMilliseconds(10));
            Call(log,"ApplyApplication",$"{eventAt:yyyy-MM-dd HH:mm:ss.fff zzz}|Info|scene preset path:maps/lighthouse_preset.bundle\n",true);
            Check(Field<string>(form,"_raidMapKey")=="lighthouse" && locator.Current==null,"Map-loading reset was deferred or retained stale fix");
            Check(log.LastSceneAt is {} time && Math.Abs((time-eventAt).TotalSeconds)<.01,"Log map event time was not preserved");
            locator.Poll();Call(form,"UpdatePlayerMarker");Check(locator.Current?.X==30 && Field<MapCanvas>(form,"_canvas").PlayerPosition!=null,"Screenshot after logged map event but before poll was discarded");
            Call(form,"SelectMap","customs",false);Call(form,"TestNewestScreenshot");
            Check(Field<MapCanvas>(form,"_canvas").PlayerMapKey=="customs","Manual screenshot preview was masked by old real fix");
            Set(form,"_raidMapKey","");Set(form,"_testFix",null!);Call(form,"PollLocation");Check(Field<string>(form,"_raidMapKey")=="lighthouse","Late log replay did not recover map binding");
            Check(form.LocationDiagnostics().Contains(Path.GetFileName(scientific)) && form.LocationDiagnostics().Contains("轮询"),"Export diagnostic missing files or timer state");
            // A truncated log file must not stay beyond EOF forever.
            var application=Path.Combine(root,"application.log");File.WriteAllText(application,new string(' ',500)+"scene preset path:maps/customs_preset.bundle\n");
            var tail=new TaskLog();Call(tail,"ReadAndDispatch",application,false,false);File.WriteAllText(application,"scene preset path:maps/woods_preset.bundle\n");Call(tail,"ReadAndDispatch",application,false,false);Check(tail.LastSceneMapKey=="woods","Truncated log permanently stopped map tracking");
            CheckScenes(Check);
            CheckSessions(emptyLogs,Check);
            CheckWatcher(form,root,Check);
        }
        finally{Environment.SetEnvironmentVariable("TARKOVMAPLITE_LOGS",previous);emptyLogs.Delete();foreach(var file in Directory.GetFiles(root))File.Delete(file);Directory.Delete(root);}
        Console.WriteLine($"PASS: {checks} screenshot parsing, selection, timestamp, restart, rewrite, raid lifecycle, diagnostics and map-binding checks.");return checks;
    }

    private static void CheckSessions(DirectoryInfo logs,Action<bool,string> check)
    {
        var old=logs.CreateSubdirectory("log_2026.11.22");
        var fresh=logs.CreateSubdirectory("log_2026.11.23");
        var first=Path.Combine(old.FullName,"application_000.log");
        var second=Path.Combine(fresh.FullName,"application_000.log");
        try
        {
            File.WriteAllText(first,"scene preset path:maps/woods_preset.bundle\n");
            var log=new TaskLog();
            log.ReplayAll();
            check(log.LastSceneMapKey=="","Replayed an earlier game session's map");
            File.WriteAllText(second,"scene preset path:maps/rezerv_base_preset.bundle\n");
            log.Poll();
            check(log.LastSceneMapKey=="reserve","Delayed map in the latest session was ignored");
            File.AppendAllText(second,"scene preset path:maps/missing_scene.bundle\n");
            log.Poll();
            check(log.LastSceneMapKey=="" && log.LastScene=="missing_scene","Unknown scene kept an obsolete map");
        }
        finally { File.Delete(first);File.Delete(second);old.Delete();fresh.Delete(); }
    }

    private static void CheckScenes(Action<bool,string> check)
    {
        // Do not let a full online cache mask missing scenes in the offline seed.
        var scenes = TarkovData.SceneToMap;
        var saved = scenes.ToArray();
        var log = new TaskLog();
        try
        {
            scenes.Clear();
            (string Scene, string Map)[] cases = [
                ("laboratory_preset","the-lab"), ("laboratory_event_preset","infected-lab"),
                ("laboratory_dark_preset","the-lab-dark"), ("labyrinth_preset","the-labyrinth"),
                ("factory_event_preset","infected-factory"), ("factory_night_preset","night-factory"),
                ("factory_day_preset","factory"), ("sandbox_high_preset","ground-zero-21"),
                ("sandbox_start_preset","ground-zero-tutorial"), ("sandbox_preset","ground-zero"),
                ("city_preset","streets-of-tarkov"), ("shopping_mall","interchange"),
                ("rezerv_base_preset","reserve"), ("customs_preset","customs"),
                ("woods_preset","woods"), ("shoreline_preset","shoreline"), ("lighthouse_preset","lighthouse"),
                ("factory_unknown_preset","")
            ];
            foreach (var (scene,map) in cases)
            {
                Call(log,"ApplyApplication",$"2026-11-15 22:08:43.058|1.3|Info|application|scene preset path:maps/{scene}.bundle rcid:test\n",false);
                check(log.LastSceneMapKey==map && log.LastSceneAt!=null, $"Incorrect offline map binding for {scene}");
            }
        }
        finally { foreach(var pair in saved) scenes[pair.Key]=pair.Value; }
    }

    private static bool WaitFor(Func<bool> done, int timeout = 4000)
    {
        var until = Environment.TickCount64 + timeout;
        while (!done() && Environment.TickCount64 < until)
        {
            Application.DoEvents();
            Thread.Sleep(10);
        }
        return done();
    }

    private static void CheckWatcher(MapForm form,string original,Action<bool,string> check)
    {
        var locator = Field<PlayerLocator>(form,"_player");
        var timer = Field<System.Windows.Forms.Timer>(form,"_timer");
        var countdown = Field<Label>(form,"_pollStatus");
        var canvas = Field<MapCanvas>(form,"_canvas");
        var folder = Path.Combine(original,"new-shots");
        string FileAt(int x) => Path.Combine(folder,$"2026-11-23[12-34]_{x}, 2, 3_0, 0, 0, 1_0.png");
        try
        {
            var saved=PlayerLocator.GetSetting("screenshots");
            try
            {
                PlayerLocator.SaveFolder(folder);
                check(PlayerLocator.SavedFolder==folder,"Temporarily unavailable custom folder was forgotten");
            }
            finally{PlayerLocator.SaveFolder(saved);}
            check(countdown.Text.Contains("监听中") && countdown.Text.Contains("轮询"),"No polling countdown at startup");
            var first = countdown.Text;
            check(WaitFor(()=>countdown.Text!=first && countdown.Text.Contains("轮询"),2500),"Countdown did not advance");
            timer.Stop(); // Ensure the periodic poll cannot make a broken watcher pass.
            locator.UseFolder(folder);
            Call(form,"PollLocation");
            check(Field<FileSystemWatcher?>(form,"_shotWatcher")==null && locator.ReadProblem,"Missing directory still monitored");
            Directory.CreateDirectory(folder);
            Call(form,"PollLocation");
            check(Field<FileSystemWatcher>(form,"_shotWatcher").Path==folder,"Watcher did not recover or change folders");
            Call(form,"SelectMap","lighthouse",false);
            var events=0;
            locator.Changed+=()=>events++;
            var start=Environment.TickCount64;
            File.WriteAllText(FileAt(51),"a");
            File.AppendAllText(FileAt(51),"b");
            check(WaitFor(()=>locator.Current?.X==51),"PNG creation did not trigger a scan without a timer");
            Console.WriteLine($"PNG notification to fix: {Environment.TickCount64-start} ms (periodic polling disabled).");
            check(events==1 && canvas.PlayerMapKey=="lighthouse" && canvas.PlayerPosition!=null,"Duplicate notifications or no live marker");
            Call(form,"TestNewestScreenshot");
            var temp=Path.Combine(folder,"write.tmp");
            File.WriteAllText(temp,"rename"); File.Move(temp,FileAt(52));
            check(WaitFor(()=>locator.Current?.X==52) && Field<object?>(form,"_testFix")==null,"Renamed PNG did not replace test preview");
            File.AppendAllText(FileAt(52),"overwrite");
            check(WaitFor(()=>events==3),"PNG rewrite did not trigger a fresh fix");
            var log=Field<TaskLog>(form,"_log");
            Thread.Sleep(20);
            File.WriteAllText(FileAt(53),"same cycle");
            Call(log,"ApplyApplication","scene preset path:maps/laboratory_preset.bundle\n",true);
            check(WaitFor(()=>locator.Current?.X==53) && canvas.PlayerMapKey=="the-lab","Undated log swallowed screenshot from same scan");
            var watcher=Field<FileSystemWatcher>(form,"_shotWatcher");
            Call(form,"WatcherError",watcher,new ErrorEventArgs(new InternalBufferOverflowException()));
            timer.Start();
            Call(form,"UpdatePollStatus");
            check(countdown.Text.Contains("仅轮询"),"Missing fallback indication");
            File.WriteAllText(FileAt(54),"fallback");
            check(WaitFor(()=>locator.Current?.X==54,6000) && countdown.Text.Contains("监听中"),"Fallback poll did not recover missed shot and re-arm watcher");
            var report=form.LocationDiagnostics();
            check(report.Contains("通知触发检测：20") && report.Contains("定时补扫：20") && report.Contains("目录监听：运行中"),"Missing trigger diagnostics");
            var mobile=new MobileState{Map=canvas.Map,Player=canvas.PlayerPosition,PlayerMapKey=canvas.PlayerMapKey,PlayerPreview=true};
            mobile.Flush();check(mobile.Json.Contains("\"preview\":true"),"Mobile preview not labelled");
            mobile.PlayerPreview=false;mobile.Flush();check(!mobile.Json.Contains("\"preview\""),"Mobile preview flag cached after binding");
        }
        finally
        {
            Call(form,"StopScreenshotWatcher");
            if(Directory.Exists(folder))
            {
                foreach (var file in Directory.GetFiles(folder)) File.Delete(file);
                Directory.Delete(folder);
            }
        }
    }
}
