using System.IO;
using System.Windows;
using WindowAnchor.Services;
using System.Diagnostics;
using System.Text.Json;
using System.Windows.Threading;
using DesktopWindows = WindowAnchor.Services.Windows;

internal static class Checks
{
    static int tests = 0;
    static void Verify(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        tests++;
        Console.WriteLine("OK " + name);
    }

    sealed class TestForm : System.Windows.Forms.Form
    {
        protected override bool ShowWithoutActivation => true;
    }

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Contains("--stage-helper")) { Thread.Sleep(9000); return 0; }
        if (args.Contains("--forms"))
        {
            using var form = new TestForm { Text = "WA temporary check " + Environment.ProcessId };
            using var timer = new System.Windows.Forms.Timer { Interval = 18000 };
            timer.Tick += (_, _) => form.Close();
            timer.Start();
            System.Windows.Forms.Application.Run(form);
            return 0;
        }
        if (args.Contains("--fixture"))
        {
            var app = new Application();
            var w = new Window
            {
                Width = 340,
                Height = 210,
                Left = 30,
                Top = 40,
                ShowActivated = false,
                Title = "WA temporary check " + Environment.ProcessId,
                Content = "WindowAnchor · 布局测试窗口"
            };
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(18) };
            timer.Tick += (_, _) => w.Close();
            timer.Start();
            app.Run(w);
            return 0;
        }
        var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        int exit = 1;
        application.Startup += async (_, _) =>
        {
            try
            {
                if (args.Contains("--second"))
                {
                    var s = new DesktopShell();
                    Verify(s.Order.Count > 1 && await Restore.SwitchToDesktop(s, 2), "finish on second");
                    await Task.Delay(700);
                    var verified = new DesktopShell();
                    Verify(verified.Order.IndexOf(verified.Current) == 1, "independent verification of desktop 2");
                }
                Unit();
                if (args.Contains("--event-live")) await EventLive();
                if (args.Contains("--stage-live")) await StageLive();
                if (args.Contains("--switch-live")) await SwitchLiveCheck();
                if (args.Contains("--restart")) await RestartCheck();
                if (args.Contains("--live")) await LiveCheck();
                Console.WriteLine($"{tests} checks passed");
                exit = 0;
            }
            catch (Exception e) { Console.WriteLine(e); }
            application.Shutdown();
        };
        application.Run();
        return exit;
    }

    static void Unit()
    {
        var a = new Area("a", -1920, 0, 1920, 1040);
        var pos = new Placement(-960, 0, 960, 1040, 1, false, a);
        Live Sample(int id, string title) => new Live(new ObservedWindow(id, (uint)id, 0, true, "class", title, null, "F", "editor", "", 0),
            new SavedWindow(new Identity("editor", "F", "class", "", title), 0, pos));
        var first = Sample(1, "A"); var second = Sample(2, "B");
        Verify(MusicFloat.IsApple("AppleMusic") && MusicFloat.IsApple("Apple Music") &&
            !MusicFloat.IsApple("AppleMusicOverlay") && !MusicFloat.IsApple("MusicFloat"), "only Apple Music");
        Verify(AppleMusicQueue.Early(TimeSpan.FromSeconds(1), 10) &&
            !AppleMusicQueue.Early(TimeSpan.FromSeconds(6), 10) &&
            !AppleMusicQueue.Early(TimeSpan.FromSeconds(3), 5) &&
            !AppleMusicQueue.Early(TimeSpan.Zero, 2), "only prepare queue early in a fresh launch");
        var titleEvent = new CustomEvent("就绪", EventKind.Title, "editor","完成");
        Verify(titleEvent.Valid && titleEvent.Matches("EDITOR","已完成加载") && !titleEvent.Matches("other","完成"),"process and title");
        Verify(!(titleEvent with { Keyword="" }).Valid && !(titleEvent with { Name="" }).Valid,"validate conditions");
        var stream = new CustomEvent("音乐", EventKind.Playing,"Apple Music");
        Verify(stream.MediaMatches("AppleInc.AppleMusicWin_123!App") && !stream.MediaMatches("Spotify") &&
            (stream with {Source=""}).MediaMatches("Spotify"),"player filter");
        var music = new EventWatch(stream);
        music.Accept(true,0); music.Accept(false,500); music.Accept(true,900);
        Verify(!music.Fired,"short playback ignored");
        music.Accept(true,1800);
        Verify(music.Fired,"stable shared playback");
        foreach(var kind in Enum.GetValues<EventKind>().Where(k => k!=EventKind.Playing))
        {
            var detector = new EventWatch(titleEvent with { Kind=kind });
            detector.Accept(false,0);
            Verify(!detector.Fired,"not yet observed "+kind);
            detector.Accept(true,100);
            detector.Accept(null,200);
            Verify(detector.Fired == (kind is not (EventKind.Closed or EventKind.ProcessExited)),"positive signal "+kind);
            detector.Accept(false,500);
            Verify(detector.Fired,"persist event "+kind);
        }
        var shared = new Stage(1,StageTrigger.Custom,0,EventName:stream.Name);
        var example = new Layout(DateTime.Now,[new Desk(Guid.NewGuid(),"1")],
            [first.Item with {Stage=shared},second.Item with {Stage=shared}],45,[stream,titleEvent]);
        LocalStore.Validate(JsonSerializer.Deserialize<Layout>(JsonSerializer.Serialize(example))!);
        Verify(!CustomEvent.ValidFor(example with { Events=[titleEvent] }) &&
            !CustomEvent.ValidFor(example with { Events=[stream,stream] }),"reject missing or duplicate events");
        Verify(new StageWait(shared,first,0).Check(3000,music)!=null &&
            new StageWait(shared,second,0).Check(9000,music)!=null,"same event for late windows");
        var delay = new Stage(2, StageTrigger.Delay, 8);
        var watch = new Stage(1, StageTrigger.Playback, 0);
        Verify(delay.Valid(2) && !delay.Valid(1) && !(delay with { Seconds = 0 }).Valid(2), "desktop and duration limits");
        Verify(watch.Valid(1) && !(watch with { When = StageTrigger.Exited }).Valid(1), "event options");
        Verify(JsonSerializer.Deserialize<SavedWindow>(JsonSerializer.Serialize(first.Item with { Stage = delay }))?.Stage == delay, "save stage");
        var timer = new StageWait(delay, first, 0);
        Verify(timer.Update(2000, null) == null && timer.Update(9999, null) == null && timer.Update(10000, null) != null, "wait from arrival");
        var play = new StageWait(watch, second, 0);
        Verify(play.Update(0, false) == null && play.Update(200000, null) == null, "no implicit playback timeout");
        Verify(play.Update(200100,true)==null && play.Update(200300,false)==null && play.Update(201200,true)==null &&
            play.Update(202100,true)!=null, "stable playback");
        var exit = new StageWait(new Stage(1,StageTrigger.Exited,0,"helper"),first,0);
        Verify(exit.Update(0,false)==null && exit.Update(200,true)==null && exit.Update(600,null)==null &&
            exit.Update(900,false)!=null, "must observe running before exit");
        var start = new StageWait(new Stage(1,StageTrigger.Started,0,"helper"),first,0);
        Verify(start.Update(10,true)!=null, "already running");
        var timed = new StageWait(watch with { Seconds = 30 },first,0);
        Verify(timed.Update(0,null)==null && timed.Update(30000,null)!=null, "explicit timeout");
        var busyBatch = new LoginBatch([first.Item,second.Item]);
        Verify(busyBatch.Select([],90000,true,new() { [0]=timer,[1]=play }).Count==2, "both staged windows retained after deadline");
        SavedWindow[] saved = [first.Item, second.Item];
        Verify(Assignment.Match(saved, []).Count == 0, "missing windows skipped");
        Verify(Assignment.Match([first.Item], [Sample(3, "changed")]).Count == 1, "unique application");
        Verify(Assignment.Match(saved, [Sample(4, "X")]).Count == 0, "ambiguous saved windows");
        Verify(Assignment.Match([first.Item], [Sample(4, "X"), Sample(5, "Y")]).Count == 0, "ambiguous live windows");
        Verify(Assignment.Match(saved, [Sample(7, "B"), Sample(8, "(3) A")])[0].Raw.Hwnd == 8, "order independent");
        Verify(Assignment.Match(saved, [Sample(7, "B"), Sample(7, "B")]).Count == 1, "unique handle");
        Verify(Assignment.Match([first.Item], [first with { Item = first.Item with { App = first.Item.App with { File = "other" } } }]).Count == 0, "different executable");
        Live WithClass(Live live, string name) => live with { Item = live.Item with { App = live.Item.App with { Class = name } } };
        var wpf = WithClass(first, $"HwndWrapper[editor;;{Guid.NewGuid()}]");
        var again = WithClass(first, $"HwndWrapper[editor;;{Guid.NewGuid()}]");
        Verify(Assignment.Match([wpf.Item], [again]).Count == 1, "WPF instance suffix");
        Verify(Assignment.Match([wpf.Item], [WithClass(first, $"HwndWrapper[other;;{Guid.NewGuid()}]")]).Count == 0, "WPF prefix");
        Verify(Assignment.Match([wpf.Item], [again, WithClass(Sample(3, "A"), wpf.Item.App.Class)]).Count == 0, "WPF ambiguous");
        var form = WithClass(first, "WindowsForms10.Window.8.app.0.2bf8098_r6_ad1");
        Verify(Assignment.Match([form.Item], [WithClass(first, "WindowsForms10.Window.8.app.0.bb8560_r3_ad1")]).Count == 1, "Forms suffix");
        Verify(Assignment.Match([form.Item], [WithClass(first, "WindowsForms10.Window.6.app.0.bb8560_r3_ad1")]).Count == 0, "Forms class");
        var one = Guid.NewGuid();
        var two = Guid.NewGuid();
        var three = Guid.NewGuid();
        var recorded = new[] { new Desk(one, "桌面 1"), new Desk(two, "桌面 2"), new Desk(three, "桌面 3") };
        Verify(Restore.ResolveDesktops(recorded, [one, three, two]).SequenceEqual([one, three, two]),
            "third desktop follows Win+Tab order");
        var replacement = Guid.NewGuid();
        Verify(Restore.ResolveDesktops(recorded, [one, three, replacement]).SequenceEqual([one, three, replacement]),
            "recreated desktop uses its position");
        var thirdSaved = second.Item with { DeskIndex = 2 };
        var crossDesktop = new LoginBatch([first.Item with { DeskIndex = 1 }, thirdSaved]);
        crossDesktop.Record(crossDesktop.Select([first], 0, false), [0], false);
        Verify(crossDesktop.Select([first, Sample(9, "changed")], 1000, true).Count == 0,
            "avoid fuzzy rematch across desktops even after an earlier batch");
        Verify(crossDesktop.Select([first, second], 1100, false)[1] == second,
            "late exact match for desktop three");
        var settlingBatch = new LoginBatch([first.Item]);
        settlingBatch.Record(settlingBatch.Select([first], 0, false), [0], false, 100);
        Verify(!settlingBatch.Settled, "wait for new window to settle");
        settlingBatch.Recheck(500, (_, _) => false, _ => true);
        Verify(settlingBatch.Done.Count == 0, "retry window moved by application");
        settlingBatch.Record(settlingBatch.Select([first], 600, false), [0], false, 700);
        settlingBatch.Recheck(2800, (_, _) => true, _ => true);
        Verify(settlingBatch.Settled && settlingBatch.Done.Count == 1, "stable window released");
        var unique = new LoginBatch([first.Item with { DeskIndex = 2 }]);
        Verify(unique.Select([second], 1000, false).Count == 0, "hold a changed title briefly");
        Verify(unique.Select([second], 1650, false).Count == 1, "unique application after title change");
        var unclear = new LoginBatch([first.Item]);
        Verify(unclear.Select([second, Sample(3, "C")], 1800, true).Count == 0, "ambiguous after timeout");
        var temporarilyBlocked = new LoginBatch([first.Item]);
        for (int n = 0; n < 4; n++)
        {
            var hit = temporarilyBlocked.Select([first], n * 3000, false);
            Verify(hit.Count == 1, "desktop transfer retries beyond third attempt");
            temporarilyBlocked.Record(hit, [], false, n * 3000, [0]);
        }
        var last = temporarilyBlocked.Select([first], 12000, true);
        temporarilyBlocked.Record(last, [0], true, 12000);
        Verify(temporarilyBlocked.Verified == 1, "desktop available after delayed registration");
        var batch = new LoginBatch(saved);
        var early = batch.Select([first], 0, false);
        Verify(early.Count == 1 && early[0] == first, "first exact window has no fixed wait");
        batch.Record(early, [0], false);
        Verify(batch.Select([first], 300, false).Count == 0, "skip completed handle");
        var late = batch.Select([first,second], 3200, false);
        Verify(late.Count == 1 && late[1] == second, "late arrival");
        batch.Record(late, [1], false);
        Verify(batch.Verified == 2 && batch.Wanted().Count == 0, "no outstanding processes");
        var changed = new LoginBatch([first.Item]);
        Verify(changed.Select([second], 0, false).Count == 0, "hold potential splash");
        Verify(changed.Select([Sample(4,"B")], 600, false).Count == 0, "different handle restarts confirmation");
        Verify(changed.Select([Sample(4,"B")], 1200, false).Count == 1, "stable fallback");
        Verify(changed.Select([second], 1300, true).Count == 1, "manual bypasses delay");
        var retry = new LoginBatch([first.Item]);
        for (int i = 0; i < 3; i++)
        {
            var current = retry.Select([first], i*700, false);
            Verify(current.Count == 1, $"retry batch {i}");
            retry.Record(current, [], false, i*700);
        }
        Verify(retry.Done.Count == 1 && retry.Verified == 0, "bounded retries");
        var wait = new ShellNotReadyException("test");
        Verify(Restore.CanRetry(wait, true, TimeSpan.Zero, 30), "shell readiness");
        Verify(!Restore.CanRetry(wait, false, TimeSpan.Zero, 30) &&
            !Restore.CanRetry(wait, true, TimeSpan.FromSeconds(30), 30) &&
            !Restore.CanRetry(new PlatformNotSupportedException(), true, TimeSpan.Zero, 30), "bounded login retry only");
        Verify(DesktopWindows.Adapt(pos, [a]) == pos, "negative monitor origin");
        Verify(DesktopWindows.Adapt(pos, [new Area("b", 0, 0, 1280, 720)]) is { X: 640, Y: 0, Width: 640, Height: 720 }, "monitor fallback");
        Verify(DesktopWindows.Same(pos, pos) && !DesktopWindows.Same(pos, pos with { Show = 3 }), "show state");
        Verify(!WindowPolicyEvaluator.Includes(first.Raw with { IsCloaked = true, CloakState = 1 }), "app-hidden window excluded");
        Verify(WindowPolicyEvaluator.Includes(first.Raw with { IsCloaked = true, CloakState = 2 }), "inactive desktop included");
        var l = new Layout(DateTime.Now, [new Desk(Guid.NewGuid(), "桌面 1")], saved, 30);
        LocalStore.Validate(JsonSerializer.Deserialize<Layout>(JsonSerializer.Serialize(l))!);
        Verify(true, "roundtrip");
        bool rejected = false;
        try { LocalStore.Validate(l with { Desktops = [] }); } catch (InvalidDataException) { rejected = true; }
        Verify(rejected, "invalid layout rejected");

        string directory = Path.Combine(Path.GetTempPath(), $"WindowAnchorLite-{Guid.NewGuid():N}");
        string path = Path.Combine(directory, "settings.json");
        try
        {
            var defaults = Preferences.Read(path);
            Directory.CreateDirectory(directory);
            File.WriteAllText(path, """{"ExitAfterRestore":true,"StartInTray":true,"Dark":true}""");
            Verify(Preferences.Read(path).StartupDesktop == 2, "legacy default desktop");
            File.WriteAllText(path, """{"StartupDesktop":99}""");
            Verify(Preferences.Read(path).StartupDesktop == 2, "invalid desktop fallback");
            (new Preferences(StartupDesktop: 3)).Write(path);
            Verify(Preferences.Read(path).StartupDesktop == 3, "selected desktop persists");
            Verify(defaults.ExitAfterRestore && !defaults.Dark && !defaults.StartInTray && defaults.StartupDesktop == 2, "defaults");
            Verify(defaults.ShouldExit(true) && !defaults.ShouldExit(false), "exit only on completion");
            for (int bits = 0; bits < 8; bits++)
            {
                var options = new Preferences((bits & 1) != 0, (bits & 2) != 0, (bits & 4) != 0);
                options.Write(path);
                var savedOptions = Preferences.Read(path);
                Verify(savedOptions == options && savedOptions.ShouldExit(true) == options.ExitAfterRestore &&
                    !savedOptions.ShouldExit(false), $"independent preferences {bits}");
            }
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".tmp");
            if (Directory.Exists(directory)) Directory.Delete(directory);
        }
    }

    static Process StartFixture(string arg)
    {
        string app = Environment.ProcessPath!;
        var start = new ProcessStartInfo(app) { UseShellExecute = false, CreateNoWindow = true };
        if (Path.GetFileNameWithoutExtension(app).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(Checks).Assembly.Location);
        start.ArgumentList.Add(arg);
        return Process.Start(start)!;
    }

    static async Task<Live> Observe(DesktopShell shell, Process process)
    {
        for (int i = 0; i < 24; i++)
        {
            await Task.Delay(250);
            var test = DesktopWindows.Read(shell).Windows.SingleOrDefault(w => w.Raw.ProcessId == process.Id &&
                w.Raw.Title == "WA temporary check " + process.Id);
            if (test != null) return test;
        }
        throw new Exception("Temporary window not detected");
    }

    static async Task RestartCheck()
    {
        var shell = new DesktopShell();
        var current = shell.Current;
        int matches = 0;
        foreach (string kind in new[] { "--fixture", "--forms" })
        {
            SavedWindow? saved = null;
            for (int i = 0; i < 2; i++)
            {
                using var process = StartFixture(kind);
                try
                {
                    var live = await Observe(shell, process);
                    Console.WriteLine(live.Item.App.Class);
                    if (saved == null) saved = live.Item;
                    else matches += Assignment.Match([saved], [live]).Count;
                }
                finally
                {
                    if (!process.HasExited) process.CloseMainWindow();
                    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(4));
                }
            }
        }
        Verify(current == shell.Current, "no desktop switch");
        Verify(matches == 2, $"WPF and Windows Forms after relaunch ({matches}/2)");
    }

    // 显式运行 --switch-live 才会暂时切换桌面。仅在已有三个桌面且当前为桌面 1 或 2 时运行。
    static async Task EventLive()
    {
        var shell = new DesktopShell();
        var original = shell.Current;
        var desks = DesktopWindows.Read(shell).Desktops;
        if (desks.Length < 3) throw new Exception("need three desktops");
        var others = shell.Order.Where(id=>id!=original).Select(id=>shell.Order.IndexOf(id)).ToArray();
        using var a = StartFixture("--fixture");
        using var b = StartFixture("--forms");
        using var source = StartFixture("--fixture");
        try
        {
            var first = await Observe(shell,a);
            var second = await Observe(shell,b);
            var trigger = await Observe(shell,source);
            var condition = new CustomEvent("第三扇窗口关闭",EventKind.Closed,trigger.Item.App.Process,trigger.Item.App.Title);
            var title = new EventWatch(condition with { Kind=EventKind.Title });
            var rule = new Stage(others[0]+1,StageTrigger.Custom,14,EventName:condition.Name);
            var layout = new Layout(DateTime.Now,desks,[
                first.Item with { DeskIndex=others[1],Stage=rule },
                second.Item with { DeskIndex=others[1],Stage=rule }
            ],5,[condition]);
            int fired=0;
            async Task CloseLater()
            {
                title.Poll(0);
                await Task.Delay(6000);
                title.Poll(6000);
                Verify(shell.DesktopOf(first.Raw)==desks[others[0]].Id && shell.DesktopOf(second.Raw)==desks[others[0]].Id,
                    "both waiting after normal cutoff");
                source.CloseMainWindow();
            }
            var closing=CloseLater();
            var result=await Restore.Run(layout,true,shell.Order.IndexOf(original)+1,msg=>{
                Console.WriteLine(msg);
                if(msg.Contains("已触发")) fired++;
            });
            await closing;
            Verify(title.Fired,"actual title keyword");
            Verify(fired==2 && result.Verified==2 && source.HasExited,"independent source releases two windows");
            Verify(shell.Current==original && shell.DesktopOf(first.Raw)==desks[others[1]].Id &&
                shell.DesktopOf(second.Raw)==desks[others[1]].Id,"active desktop unchanged, both windows placed");
        }
        finally
        {
            foreach(var process in new[]{a,b,source}) if(!process.HasExited) process.CloseMainWindow();
        }
    }

    static async Task StageLive()
    {
        var shell = new DesktopShell();
        var original = shell.Current;
        var desks = DesktopWindows.Read(shell).Desktops;
        if (desks.Length < 3) throw new Exception("need three desktops");
        var others = shell.Order.Where(id => id != original).Select(id => shell.Order.IndexOf(id)).ToArray();
        using var early = StartFixture("--fixture");
        using var late = StartFixture("--forms");
        string helper = Path.Combine(AppContext.BaseDirectory, $"StageHelper{Environment.ProcessId}.exe");
        try
        {
            var a = await Observe(shell, early);
            var b = await Observe(shell, late);
            int temp = others[0], end = others[1];
            File.Copy(Path.Combine(AppContext.BaseDirectory,"Checks.exe"),helper);
            using var proc = Process.Start(new ProcessStartInfo(helper,"--stage-helper"){UseShellExecute=false,CreateNoWindow=true})!;
            var layout = new Layout(DateTime.Now,desks,[
                a.Item with { DeskIndex=end,Stage=new Stage(temp+1,StageTrigger.Delay,6) },
                b.Item with { DeskIndex=end,Stage=new Stage(temp+1,StageTrigger.Exited,13,Path.GetFileNameWithoutExtension(helper)) }
            ],5);
            var clock = Stopwatch.StartNew();
            bool interim=false, separate=false, exited=false;
            var result=await Restore.Run(layout,true,shell.Order.IndexOf(original)+1,msg=>{
                Console.WriteLine($"{clock.Elapsed.TotalSeconds:F2} {msg}");
                var one = shell.DesktopOf(a.Raw);
                var two = shell.DesktopOf(b.Raw);
                interim |= one==desks[temp].Id && two==desks[temp].Id;
                separate |= one==desks[end].Id && two==desks[temp].Id && !proc.HasExited;
                exited |= msg.Contains("进程已退出") && proc.HasExited;
            });
            Verify(interim && separate,"independent interim and final destinations");
            Verify(exited && clock.ElapsedMilliseconds>=8900 && result.Verified==2,"wait for process exit past discovery cutoff");
            Verify(shell.Current==original && shell.DesktopOf(b.Raw)==desks[end].Id,"stages finish without switching active desktop");
        }
        finally
        {
            if (!early.HasExited) early.CloseMainWindow();
            if (!late.HasExited) late.CloseMainWindow();
            if (File.Exists(helper)) File.Delete(helper);
        }
    }

    static async Task SwitchLiveCheck()
    {
        var shell = new DesktopShell();
        var original = shell.Current;
        if (shell.Order.Count < 3 || shell.Order.IndexOf(original) is not (0 or 1))
            throw new InvalidOperationException("请在桌面 1 或 2 运行测试，并预先准备 3 个桌面。");
        var desks = DesktopWindows.Read(shell).Desktops;
        using var early = StartFixture("--fixture");
        Process? late = null;
        try
        {
            if (original != desks[0].Id) Verify(await Restore.SwitchToDesktop(shell, 1), "prepare desktop 1");
            var earlyWindow = await Observe(shell, early);
            if (shell.DesktopOf(earlyWindow.Raw) != desks[0].Id) shell.Move(earlyWindow.Raw.Hwnd, desks[0].Id);
            SavedWindow template;
            using (var sample = StartFixture("--forms"))
            {
                try { template = (await Observe(shell, sample)).Item; }
                finally
                {
                    if (!sample.HasExited) sample.CloseMainWindow();
                    await sample.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(4));
                }
            }
            var target = earlyWindow.Item with
            {
                DeskIndex = 2,
                Position = earlyWindow.Item.Position with { X = 135, Y = 115, Width = 400, Height = 270 }
            };
            var layout = new Layout(DateTime.Now, desks, [target, template with { DeskIndex = 2 }], 10);
            bool before = false, after = false;
            void Trace(string message)
            {
                Console.WriteLine(message);
                if (!before && shell.Current == desks[0].Id && shell.DesktopOf(earlyWindow.Raw) == desks[2].Id)
                    before = true;
                if (after || shell.Current != desks[1].Id) return;
                after = true;
                // 模拟应用在切换瞬间把窗口重新放到桌面 2。
                if (!DesktopWindows.Valid(earlyWindow)) throw new Exception("test window disappeared");
                shell.Move(earlyWindow.Raw.Hwnd, desks[1].Id);
                Verify(shell.DesktopOf(earlyWindow.Raw) == desks[1].Id, "simulated application reset to desktop 2");
                late = StartFixture("--forms");
            }

            var result = await Restore.Run(layout, true, 2, Trace);
            Verify(before && after, "move before actual switch and observe desktop 2");
            Verify(result.Verified == 2 && result.Switched, "both windows restored");
            var live = DesktopWindows.Read(new DesktopShell()).Windows;
            Verify(live.Single(w => w.Raw.ProcessId == early.Id).Item.DeskIndex == 2, "early window returned to desktop 3");
            Verify(late != null && live.Single(w => w.Raw.ProcessId == late.Id).Item.DeskIndex == 2,
                "late window with changed title reached desktop 3");
            Verify(DesktopWindows.Same(DesktopWindows.ReadPlacement(earlyWindow.Raw.Hwnd), target.Position),
                "independent placement check");
            Verify(shell.Current == desks[1].Id, "still on desktop 2 after both transfers");
        }
        finally
        {
            try
            {
                if (late is { HasExited: false }) late.CloseMainWindow();
                late?.Dispose();
                if (!early.HasExited) early.CloseMainWindow();
            }
            finally
            {
                var current = new DesktopShell();
                int number = current.Order.IndexOf(original) + 1;
                if (number > 0 && current.Current != original) await Restore.SwitchToDesktop(current, number);
                await Task.Delay(350);
                Verify(new DesktopShell().Current == original, "returned to original desktop");
            }
        }
    }

    // Only the test-created external fixture may be moved. No desktop creation or switching.
    static async Task LiveCheck()
    {
        var shell = new DesktopShell();
        var original = shell.Current;
        Verify(shell.Order.Contains(original), "desktop list and active GUID");
        if (shell.Order.Count < 2) return;
        int index = shell.Order.FindIndex(d => d != original);
        using var process = StartFixture("--fixture");
        try
        {
            var test = await Observe(shell, process);
            Verify(shell.CanMove(test.Raw.Hwnd), "external fixture view");
            var desks = DesktopWindows.Read(shell).Desktops;
            foreach (int state in new[] { 2, 1 })
            {
                var changed = test.Item with { Position = test.Item.Position with { X = 90, Y = 100, Show = state } };
                var layout = new Layout(DateTime.Now, desks, [changed], 15);
                var count = await Restore.Arrange(shell, layout, Assignment.Match(layout.Windows, [test]));
                Verify(count == 1, state == 2 ? "minimize" : "restore normal bounds");
                test = await Observe(shell, process);
                Verify(test.Item.Position.Show == state, "capture show state");
            }
            var destination = test.Item with { DeskIndex = index, Position = test.Item.Position with { X = 125, Y = 110, Width = 410, Height = 270, Show = 3 } };
            var target = new Layout(DateTime.Now, desks, [destination], 15);
            var result = await Restore.Arrange(shell, target, Assignment.Match(target.Windows, [test]));
            Verify(result == 1, "cross-process virtual desktop and bounds");
            var moved = DesktopWindows.Read(shell).Windows.SingleOrDefault(w => w.Raw.Hwnd == test.Raw.Hwnd);
            Verify(moved?.Item.DeskIndex == index, "inactive window recapture");
            if (desks.Length >= 3 && moved != null)
            {
                var third = moved.Item with { DeskIndex = 2 };
                var thirdLayout = new Layout(DateTime.Now, desks, [third], 15);
                var restored = await Restore.Arrange(shell, thirdLayout, new() { [0] = moved });
                Verify(restored == 1, "third desktop placement");
                var onThird = DesktopWindows.Read(shell).Windows.SingleOrDefault(w => w.Raw.Hwnd == test.Raw.Hwnd);
                Verify(onThird?.Item.DeskIndex == 2, "third desktop recapture");
            }
            Verify(shell.Current == original, "active desktop unchanged");
        }
        finally
        {
            if (!process.HasExited) process.CloseMainWindow();
            await Task.WhenAny(process.WaitForExitAsync(), Task.Delay(1200));
        }
    }
}



