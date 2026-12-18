using WindowAnchor.Shell;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WindowAnchor.Services;

namespace WindowAnchor;

public partial class MainWindow : Window
{
    private readonly Dictionary<(nint, uint), CheckBox> selection = new();
    private static readonly int[] Seconds = [10, 20, 30, 45, 60, 90, 120];
    private Layout? layout;
    private bool ready, restoring;

    private App Host => (App)Application.Current;
    private string? initialMessage;

    public MainWindow()
    {
        InitializeComponent();
        Delay.ItemsSource = Seconds.Select(s => $"{s} 秒").ToArray();
        MaxHeight = Math.Max(MinHeight, SystemParameters.WorkArea.Height - 12);
        try { layout = LocalStore.Load(); }
        catch (Exception ex) { initialMessage = App.Describe(ex); }
        Delay.SelectedIndex = Math.Max(0, Array.IndexOf(Seconds, layout?.WaitSeconds ?? 30));
        Auto.IsChecked = LocalStore.Registered();
        SyncOptions();
        ready = true;
        UpdateHeader();
        if (layout != null && LocalStore.Last() is { Length: > 0 } last)
            initialMessage ??= "上次操作  " + last;
    }

    private void OnSourceInitialized(object? sender, EventArgs e) => Theme.Title(this, Host.Options.Dark);
    private void OnStateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized) Hide();
    }

    private void SyncOptions()
    {
        ExitAfter.IsChecked = Host.Options.ExitAfterRestore;
        Minimize.IsChecked = Host.Options.StartInTray;
        Dark.IsChecked = Host.Options.Dark;
    }

    private void PreferenceClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Host.SetOptions(new Preferences(ExitAfter.IsChecked == true, Minimize.IsChecked == true, Dark.IsChecked == true));
            Status.Text = sender == Minimize && Host.Options.StartInTray
                ? "下次启动时将隐藏主窗口。单击托盘图标或再次打开程序即可显示。"
                : "设置已保存。";
        }
        catch (Exception ex) { SyncOptions(); Status.Text = App.Describe(ex); }
    }

    internal void DisplayState(bool busy, string? message)
    {
        restoring = busy;
        ((UIElement)Content).IsEnabled = !busy;
        if (message != null) Status.Text = message;
        else if (initialMessage != null && Save.IsEnabled) Status.Text = initialMessage;
        initialMessage = null;
    }

    private void UpdateHeader()
    {
        Saved.Text = layout == null ? "先用 Win + Tab 摆好窗口，再保存布局。" :
            $"已保存  {layout.Desktops.Length} 个桌面  ·  {layout.Windows.Length} 个窗口  ·  {layout.SavedAt.ToLocalTime():MM-dd HH:mm}";
        Apply.IsEnabled = layout != null;
        Delay.IsEnabled = Auto.IsChecked == true;

    }

    private void RefreshClick(object sender, RoutedEventArgs e) => RefreshList();
    internal void RefreshList()
    {
        try
        {
            var shell = new DesktopShell();
            var capture = Services.Windows.Read(shell);
            var previous = selection.ToDictionary(p => p.Key, p => p.Value.IsChecked == true);
            selection.Clear();
            Rows.Children.Clear();
            Summary.Text = $"当前布局   ·   {capture.Desktops.Length} 个桌面   /   {capture.Windows.Length} 个窗口";
            Guid current = shell.Current;
            for (int index = 0; index < capture.Desktops.Length; index++)
            {
                Desk desk = capture.Desktops[index];
                string label = $"桌面 {index + 1}";
                if (desk.Name != label) label += "   " + desk.Name;
                if (desk.Id == current) label += "  ·  当前";
                if (index == 1) label += "  ·  恢复后停留";
                var group = capture.Windows.Where(w => w.Item.DeskIndex == index).ToList();
                if (group.Count == 0) label += "  ·  无可保存窗口";
                var caption = new TextBlock
                {
                    Text = label, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis
                };
                caption.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
                var band = new Border
                {
                    CornerRadius = new CornerRadius(5), Padding = new Thickness(11, 7, 11, 7),
                    Margin = new Thickness(1, 2, 2, 3), Child = caption
                };
                band.SetResourceReference(Border.BackgroundProperty, "Band");
                Rows.Children.Add(band);
                foreach (var live in group)
                {
                    var key = (live.Raw.Hwnd, live.Raw.ProcessId);
                    var id = live.Item.App;
                    var pos = live.Item.Position;
                    string state = pos.Show switch { 3 => "最大化", 2 => "最小化", _ => $"{pos.Width} × {pos.Height}" };
                    var row = new Grid { Margin = new Thickness(12, 6, 14, 6) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
                    row.ColumnDefinitions.Add(new ColumnDefinition());
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    bool initial = id.Process.ToLowerInvariant() is not ("keepass" or "keepassxc" or "1password" or "bitwarden")
                        && !new[] { "Incognito", "InPrivate", "无痕", "隐私浏览", "Private Browsing" }.Any(s => id.Title.Contains(s, StringComparison.OrdinalIgnoreCase));
                    var box = new CheckBox
                    {
                        IsChecked = previous.GetValueOrDefault(key, initial),
                        VerticalContentAlignment = VerticalAlignment.Center,
                        ToolTip = id.Process,
                        Content = new TextBlock { Text = id.Process, Width = 120, TextTrimming = TextTrimming.CharacterEllipsis }
                    };
                    box.Click += (_, _) => UpdateSelection();
                    selection[key] = box;
                    var title = new TextBlock
                    {
                        Text = id.Title,
                        ToolTip = id.Title,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        Margin = new Thickness(0, 0, 12, 0)
                    };
                    var size = new TextBlock { Text = state, FontSize = 12 };
                    title.SetResourceReference(TextBlock.ForegroundProperty, "Dim");
                    size.SetResourceReference(TextBlock.ForegroundProperty, "Dim");
                    Grid.SetColumn(title, 1);
                    Grid.SetColumn(size, 2);
                    row.Children.Add(box);
                    row.Children.Add(title);
                    row.Children.Add(size);
                    Rows.Children.Add(row);
                }
            }
            UpdateSelection();
            Status.Text = capture.Windows.Length == 0 ? "尚未检测到可保存的窗口，请打开所需应用后刷新。" : "保存时会记录桌面顺序、窗口位置、大小和显示状态。";
        }
        catch (Exception ex) { Save.IsEnabled = false; Status.Text = App.Describe(ex); }
    }

    private void UpdateSelection()
    {
        int count = selection.Values.Count(b => b.IsChecked == true);
        Save.IsEnabled = count > 0;
        Status.Text = $"已选 {count} 个窗口。立即恢复会使用已保存的布局。";
    }

    private int WaitSeconds => Seconds[Delay.SelectedIndex];
    private void AutoClick(object sender, RoutedEventArgs e)
    {
        bool enable = Auto.IsChecked == true;
        try
        {
            LocalStore.Register(enable);
            Status.Text = !enable ? "已关闭开机自启动。" : layout == null
                ? "已启用开机自启动。保存布局后，登录时会自动恢复。"
                : "已启用开机自启动。请将程序保留在当前位置。";
        }
        catch (Exception ex)
        {
            Auto.IsChecked = !enable;
            Status.Text = App.Describe(ex);
        }
        UpdateHeader();
    }

    private void DelayChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ready || layout == null || Delay.SelectedIndex < 0) return;
        try
        {
            var updated = layout with { WaitSeconds = WaitSeconds };
            LocalStore.Save(updated);
            layout = updated;
            Status.Text = $"已更新等待时间。窗口全部就绪时可提前恢复，最久等待 {WaitSeconds} 秒。";
        }
        catch (Exception ex) { Status.Text = App.Describe(ex); }
    }

    private void SaveClick(object sender, RoutedEventArgs e)
    {
        if (layout != null && MessageBox.Show(this, "用当前勾选的窗口和布局替换上次保存的布局吗？",
            "保存布局", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        try
        {
            var capture = Services.Windows.Read(new DesktopShell());
            var chosen = capture.Windows.Where(w => selection.TryGetValue((w.Raw.Hwnd, w.Raw.ProcessId), out var b)
                && b.IsChecked == true).Select(w => w.Item).ToArray();
            if (chosen.Length != selection.Values.Count(b => b.IsChecked == true) || chosen.Length == 0)
            {
                Status.Text = "窗口列表已变化，未覆盖布局。请刷新窗口后再保存。";
                return;
            }
            var next = new Layout(DateTime.Now, capture.Desktops, chosen, WaitSeconds);
            LocalStore.Save(next);
            layout = next;
            UpdateHeader();
            Status.Text = Auto.IsChecked == true ? "布局已保存。下次登录时会自动恢复，请勿移动此程序。" : "布局已保存。可立即恢复，或开启开机自启动。";
            LocalStore.Report(Status.Text);
        }
        catch (Exception ex) { Status.Text = App.Describe(ex); }
    }

    private async void ApplyClick(object sender, RoutedEventArgs e)
    {
        if (layout != null && !restoring) await Host.RestoreLayout(layout, false);
    }
}

