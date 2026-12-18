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
                Content = "WindowAnchor �� ���ֲ��Դ���"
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
                    Verify(s.Order.Count > 1 && await Restore.FinishOnSecond(s), "finish on second");
                    await Task.Delay(700);
                    var verified = new DesktopShell();
                    Verify(verified.Order.IndexOf(verified.Current) == 1, "independent verification of desktop 2");
                }
                Unit();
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
        var l = new Layout(DateTime.Now, [new Desk(Guid.NewGuid(), "���� 1")], saved, 30);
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
            Verify(defaults.ExitAfterRestore && !defaults.Dark && !defaults.StartInTray, "defaults");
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
            Verify(shell.Current == original, "active desktop unchanged");
        }
        finally
        {
            if (!process.HasExited) process.CloseMainWindow();
            await Task.WhenAny(process.WaitForExitAsync(), Task.Delay(1200));
        }
    }
}
