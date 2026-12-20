using System.Windows;
using System.Windows.Controls;
using WindowAnchor.Services;
using WindowAnchor.Shell;

namespace WindowAnchor;

internal sealed class StageEditor : Window
{
    private readonly List<Func<Stage?>> read = new();
    internal Layout Result { get; private set; }

    internal StageEditor(MainWindow owner, Layout layout, bool dark)
    {
        Owner = owner;
        Result = layout;
        Title = "分步归位";
        Width = 640;
        Height = Math.Min(680, SystemParameters.WorkArea.Height);
        MinWidth = 600;
        MinHeight = 320;
        FontFamily = owner.FontFamily;
        FontSize = 13;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SourceInitialized += (_, _) => Theme.Title(this, dark);
        SetResourceReference(BackgroundProperty, "Canvas");
        SetResourceReference(ForegroundProperty, "Ink");
        var root = new DockPanel { Margin = new Thickness(20) };
        Content = root;
        var heading = new TextBlock
        {
            Text = "先将窗口送到临时桌面，满足条件后再恢复已保存的位置。\n事件上限填 0 表示一直等。全部规则结束后才会自动退出。",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,0,0,14)
        };
        DockPanel.SetDock(heading, Dock.Top);
        root.Children.Add(heading);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0,14,0,0) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);
        buttons.Children.Add(new Button { Content = "取消", IsCancel = true, Margin = new Thickness(0,0,10,0) });
        var save = new Button { Content = "保存规则", IsDefault = true };
        buttons.Children.Add(save);
        var events = (layout.Events ?? []).ToList();
        var names = new System.Collections.ObjectModel.ObservableCollection<string>(events.Select(e => e.Name));
        var links = new List<(ComboBox Mode, ComboBox Choice)>();
        var panel = new StackPanel();
        DockPanel.SetDock(panel, Dock.Top);
        root.Children.Add(panel);
        var bar = new DockPanel();
        panel.Children.Add(bar);
        var detail = new TextBlock { Margin = new Thickness(0,6,0,14), TextTrimming = TextTrimming.CharacterEllipsis };
        detail.SetResourceReference(ForegroundProperty,"Dim");
        panel.Children.Add(detail);
        var add = new Button { Content="新增事件", Padding=new Thickness(10,4,10,4), Margin=new Thickness(8,0,0,0) };
        var delete = new Button { Content="删除事件", Padding=new Thickness(10,4,10,4), Margin=new Thickness(8,0,0,0) };
        DockPanel.SetDock(delete,Dock.Right);
        DockPanel.SetDock(add,Dock.Right);
        bar.Children.Add(delete);
        bar.Children.Add(add);
        bar.Children.Add(new TextBlock { Text="自定义事件", FontWeight=FontWeights.SemiBold, Margin=new Thickness(0,0,12,0) });
        var selected = new ComboBox { ItemsSource=names, Height=32, IsSynchronizedWithCurrentItem=false };
        bar.Children.Add(selected);
        void Describe()
        {
            int i = selected.SelectedIndex;
            delete.IsEnabled = i >= 0 && i < events.Count;
            detail.Text = !delete.IsEnabled ? "新增事件后，在下方窗口的触发条件中选择“自定义事件”。" :
                string.Join("  ·  ",new[] { CustomEvent.Labels[(int)events[i].Kind], events[i].Source, events[i].Keyword,
                "在下方选择“自定义事件”绑定窗口" }.Where(t => t.Length > 0));
            detail.ToolTip = detail.Text;
        }
        selected.SelectionChanged += (_,_) => Describe();
        selected.SelectedIndex = events.Count > 0 ? 0 : -1;
        Describe();
        add.Click += (_,_) =>
        {
            var dialog = new EventEditor(this, events, dark);
            if (dialog.ShowDialog() != true || dialog.Result is not { } item) return;
            events.Add(item);
            names.Add(item.Name);
            selected.SelectedItem = item.Name;
            Describe();
        };
        delete.Click += (_,_) =>
        {
            int i = selected.SelectedIndex;
            if (i < 0) return;
            var affected = links.Where(pair => pair.Mode.SelectedIndex == 5 && pair.Choice.SelectedIndex == i).ToArray();
            string warning = affected.Length == 0 ? "" : $"引用它的 {affected.Length} 个窗口将改为直接归位。";
            if (MessageBox.Show(this, $"删除事件「{names[i]}」？{warning}点击“保存规则”后生效。", "删除自定义事件",
                MessageBoxButton.YesNo, MessageBoxImage.Question,MessageBoxResult.No) != MessageBoxResult.Yes) return;
            foreach (var pair in affected) pair.Mode.SelectedIndex = 0;
            events.RemoveAt(i);
            names.RemoveAt(i);
            selected.SelectedIndex = Math.Min(i,events.Count-1);
            Describe();
        };
        var list = new StackPanel();
        root.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        foreach (var w in layout.Windows)
        {
            var stack = new StackPanel { Margin = new Thickness(14,10,14,12) };
            var card = new Border { Child = stack, CornerRadius = new CornerRadius(8), Margin = new Thickness(0,0,6,10) };
            card.SetResourceReference(BackgroundProperty, "Card");
            list.Children.Add(card);
            stack.Children.Add(new TextBlock { Text = $"{w.App.Process}   →   桌面 {w.DeskIndex+1}     ·     {w.App.Title}",
                ToolTip = w.App.Title, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0,9,0,0) };
            stack.Children.Add(row);
            var mode = new ComboBox { Width = 189, Height = 30,
                ItemsSource = new[] { "关闭 · 直接归位", "等待指定时间", "Apple Music 开始播放", "指定进程运行", "指定进程退出", "自定义事件" },
                SelectedIndex = w.Stage == null ? 0 : (int)w.Stage.When + 1 };
            row.Children.Add(mode);
            var desk = new ComboBox { Width = 126, Height = 30, Margin = new Thickness(10,0,10,0),
                ItemsSource = Enumerable.Range(1, layout.Desktops.Length).Select(i => $"临时桌面 {i}").ToArray(),
                SelectedIndex = Math.Min(layout.Desktops.Length,w.Stage?.Desktop ?? ((App)Application.Current).Options.StartupDesktop)-1 };
            row.Children.Add(desk);
            var label = new TextBlock { Margin = new Thickness(2,0,8,0) };
            row.Children.Add(label);
            TextBox Field(string text, int width)
            {
                var box = new TextBox { Text = text, Width = width, Height = 29, Padding = new Thickness(6,2,6,2),
                    VerticalContentAlignment = VerticalAlignment.Center };
                box.SetResourceReference(BackgroundProperty, "Canvas");
                box.SetResourceReference(ForegroundProperty, "Ink");
                box.SetResourceReference(BorderBrushProperty, "Border");
                return box;
            }
            var seconds = Field((w.Stage?.Seconds ?? 10).ToString(), 70);
            row.Children.Add(seconds);
            var extra = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0,8,0,0) };
            stack.Children.Add(extra);
            extra.Children.Add(new TextBlock { Text = "进程名（例如 notepad.exe）  " });
            var process = Field(w.Stage?.Process ?? "", 240);
            extra.Children.Add(process);
            var customRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0,8,0,0) };
            customRow.Children.Add(new TextBlock { Text="等待事件  " });
            var choice = new ComboBox { Width=320, Height=30, ItemsSource=names, IsSynchronizedWithCurrentItem=false,
                SelectedIndex=events.FindIndex(e=>e.Name.Equals(w.Stage?.EventName,StringComparison.OrdinalIgnoreCase)) };
            links.Add((mode,choice));
            customRow.Children.Add(choice);
            stack.Children.Add(customRow);
            void Sync()
            {
                label.Text = mode.SelectedIndex == 1 ? "等待（秒）" : "上限（秒）";
                seconds.Visibility = desk.Visibility = label.Visibility = mode.SelectedIndex == 0 ? Visibility.Collapsed : Visibility.Visible;
                customRow.Visibility = mode.SelectedIndex == 5 ? Visibility.Visible : Visibility.Collapsed;
                if (mode.SelectedIndex == 5 && choice.SelectedIndex < 0) choice.SelectedIndex = selected.SelectedIndex;
                extra.Visibility = mode.SelectedIndex is 3 or 4 ? Visibility.Visible : Visibility.Collapsed;
            }
            mode.SelectionChanged += (_, _) => { seconds.Text = mode.SelectedIndex == 1 ? "10" : "0"; Sync(); };
            Sync();
            read.Add(() =>
            {
                if (mode.SelectedIndex == 0) return null;
                string name = process.Text.Trim();
                if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
                if (mode.SelectedIndex == 5 && choice.SelectedIndex < 0)
                {
                    card.BringIntoView();
                    throw new InvalidOperationException($"请为 {w.App.Process} 选择自定义事件，或先点击上方“新增事件”。");
                }
                var rule = new Stage(desk.SelectedIndex + 1, (StageTrigger)(mode.SelectedIndex-1),
                    int.TryParse(seconds.Text, out var value) ? value : -1, mode.SelectedIndex is 3 or 4 ? name : "",
                    mode.SelectedIndex == 5 ? choice.SelectedItem as string : null);
                if (!rule.Valid(layout.Desktops.Length))
                {
                    card.BringIntoView();
                    throw new InvalidOperationException($"{w.App.Process} 的规则无效。请填写进程名而非路径，等待时间为 1–86400 秒，事件上限可填 0。");
                }
                return rule;
            });
        }
        save.Click += (_, _) =>
        {
            try
            {
                Result = layout with { Events = events.ToArray(), Windows = layout.Windows.Select((w,i) => w with { Stage = read[i]() }).ToArray() };
                LocalStore.Save(Result);
                DialogResult = true;
            }
            catch (Exception ex) { MessageBox.Show(this, App.Describe(ex), Title); }
        };
    }
}
