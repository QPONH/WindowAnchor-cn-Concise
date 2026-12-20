using System.Windows;
using System.Windows.Controls;
using WindowAnchor.Services;
using WindowAnchor.Shell;

namespace WindowAnchor;

internal sealed class EventEditor : Window
{
    internal CustomEvent? Result { get; private set; }

    internal EventEditor(Window owner, List<CustomEvent> events, bool dark)
    {
        Owner = owner;
        Title = "新增自定义事件";
        Width = 450;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        FontFamily = owner.FontFamily;
        FontSize = 13;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SourceInitialized += (_, _) => Theme.Title(this, dark);
        SetResourceReference(BackgroundProperty, "Canvas");
        SetResourceReference(ForegroundProperty, "Ink");
        var content = new StackPanel { Margin = new Thickness(22) };
        Content = content;
        TextBox Field(string label)
        {
            content.Children.Add(new TextBlock { Text = label });
            var input = new TextBox { Height = 32, Padding = new Thickness(8,3,8,3),
                VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0,5,0,12) };
            input.SetResourceReference(BackgroundProperty,"Card");
            input.SetResourceReference(ForegroundProperty,"Ink");
            input.SetResourceReference(BorderBrushProperty,"Border");
            content.Children.Add(input);
            return input;
        }
        var name = Field("事件名称");
        name.MaxLength = 40;
        content.Children.Add(new TextBlock { Text = "触发条件" });
        var kind = new ComboBox { ItemsSource = CustomEvent.Labels, SelectedIndex = 0,
            Height = 32, Margin = new Thickness(0,5,0,12) };
        content.Children.Add(kind);
        var source = Field("来源");
        var sourceLabel = (TextBlock)content.Children[^2];
        var keyword = Field("窗口标题关键词");
        var keywordLabel = (TextBlock)content.Children[^2];
        var hint = new TextBlock { TextWrapping = TextWrapping.Wrap, MinHeight = 50 };
        hint.SetResourceReference(ForegroundProperty, "Dim");
        content.Children.Add(hint);
        void Sync()
        {
            var k = (EventKind)kind.SelectedIndex;
            sourceLabel.Text = k == EventKind.Playing ? "媒体应用标识关键词（留空匹配任意播放器）" : "进程名（例如 notepad.exe）";
            keyword.Visibility = keywordLabel.Visibility = k is EventKind.Title or EventKind.Opened or EventKind.Closed ?
                Visibility.Visible : Visibility.Collapsed;
            hint.Text = k switch
            {
                EventKind.Playing => "例如 AppleMusic 或 Spotify。仅检测向 Windows 报告播放状态的应用。",
                EventKind.Title => "必填标题关键词。进程名可留空，填写后仅匹配该进程的窗口。",
                EventKind.Opened => "进程名、标题至少填写一项。已打开的匹配窗口也会触发。",
                EventKind.Closed => "进程名、标题至少填写一项。先检测到匹配窗口，再等所有匹配窗口消失。",
                EventKind.ProcessExited => "先检测到该进程运行，再等同名进程全部退出。",
                _ => "填写任务管理器“详细信息”中的进程名。已运行的进程也会触发。"
            };
        }
        kind.SelectionChanged += (_,_) => Sync();
        Sync();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        content.Children.Add(buttons);
        buttons.Children.Add(new Button { Content = "取消", IsCancel = true, Margin = new Thickness(0,0,10,0) });
        var add = new Button { Content = "添加事件", IsDefault = true };
        buttons.Children.Add(add);
        add.Click += (_,_) =>
        {
            string app = source.Text.Trim();
            if (app.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)) app = app[..^4];
            var candidate = new CustomEvent(name.Text.Trim(), (EventKind)kind.SelectedIndex, app,
                keyword.Visibility == Visibility.Visible ? keyword.Text.Trim() : "");
            if (!candidate.Valid || events.Any(e => e.Name.Equals(candidate.Name,StringComparison.OrdinalIgnoreCase)))
            {
                MessageBox.Show(this, "请使用未重复的事件名称，并按提示填写条件。进程名无需路径。", Title);
                return;
            }
            Result = candidate;
            DialogResult = true;
        };
    }
}
