using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using MyCat.CatCore;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using TextBox = System.Windows.Controls.TextBox;
using MessageBox = System.Windows.MessageBox;
using Orientation = System.Windows.Controls.Orientation;

namespace MyCat.WindowsShell;

internal sealed record ReminderSettings(DailyReminder[] Items, bool Approach)
{
    private static readonly string FileName = Path.Combine(AppPaths.DataDirectory, "reminders.json");
    public static ReminderSettings Load()
    {
        try
        {
            if (File.Exists(FileName) &&
                JsonSerializer.Deserialize<ReminderSettings>(File.ReadAllText(FileName)) is { Items.Length: >= 6 } settings
                && settings.Items.All(x => !string.IsNullOrWhiteSpace(x?.Text))) return settings;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            AppLogger.LogException("ReminderLoad", ex);
        }
        return new(DailyReminder.Defaults(), true);
    }

    public void Save()
    {
        AppPaths.EnsureDataDirectory();
        File.WriteAllText(FileName + ".tmp", JsonSerializer.Serialize(this));
        File.Move(FileName + ".tmp", FileName, true);
    }
}

internal sealed class ReminderWindow : Window
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Entry = "MyCat";
    private readonly StackPanel rows = new();
    private readonly CheckBox startup = new() { Content = "开机自启动（登录 Windows 后）" };
    private readonly CheckBox approach = new() { Content = "提醒时走向鼠标", Margin = new Thickness(0,10,0,0) };
    public ReminderSettings Settings { get; private set; }

    public ReminderWindow(ReminderSettings settings, Action preview)
    {
        Settings = settings;
        Title = "提醒与启动";
        Width = 520;
        Height = Math.Min(610, SystemParameters.WorkArea.Height);
        MinWidth = 510;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontSize = 14;
        var layout = new DockPanel { Margin = new Thickness(22) };
        Content = layout;
        var header = new StackPanel();
        DockPanel.SetDock(header,Dock.Top);
        layout.Children.Add(header);
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            startup.IsChecked = key?.GetValue(Entry) != null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            startup.IsEnabled = false;
            startup.ToolTip = ex.Message;
        }
        approach.IsChecked = settings.Approach;
        header.Children.Add(startup);
        header.Children.Add(approach);
        header.Children.Add(new TextBlock { Text = "每日提醒", FontSize = 20, FontWeight = FontWeights.Bold, Margin = new Thickness(0,20,0,6) });
        header.Children.Add(new TextBlock { Text = "左侧勾选启用 · 本地时间 HH:mm · 取消勾选「周一至周五」可每天提醒", FontSize = 12, Margin = new Thickness(0,0,0,12) });
        var footer = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0,16,0,0) };
        DockPanel.SetDock(footer,Dock.Bottom);
        layout.Children.Add(footer);
        var scroll = new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        layout.Children.Add(scroll);
        for (int i=0; i<settings.Items.Length; i++) Add(settings.Items[i], i<6);
        footer.Children.Add(Command("＋ 自定义提醒", () => {
            Add(new("喝水",TimeOnly.FromDateTime(DateTime.Now.AddMinutes(30)),true,false),false);
            scroll.ScrollToEnd();
        }));
        footer.Children.Add(Command("试播提醒", preview));
        footer.Children.Add(Command("取消", Close));
        footer.Children.Add(Command("保存", Save));
    }

    private static Button Command(string text, Action action)
    {
        var button = new Button { Content=text, Padding=new Thickness(12,6,12,6), Margin=new Thickness(0,0,8,0) };
        button.Click += (_,_) => action();
        return button;
    }

    private void Add(DailyReminder item, bool preset)
    {
        var row = new StackPanel { Orientation=Orientation.Horizontal, Margin=new Thickness(0,4,0,4) };
        var enabled = new CheckBox { IsChecked=item.Enabled, Width=26, VerticalAlignment=VerticalAlignment.Center };
        var text = new TextBox { Text=item.Text, Width=142, MaxLength=30, IsReadOnly=preset, Padding=new Thickness(5) };
        var time = new TextBox { Text=item.Time.ToString("HH:mm",CultureInfo.InvariantCulture), Width=66, Padding=new Thickness(5), Margin=new Thickness(8,0,8,0) };
        var weekdays = new CheckBox { Content="周一至周五", IsChecked=item.Weekdays, Width=106, VerticalAlignment=VerticalAlignment.Center };
        row.Children.Add(enabled);
        row.Children.Add(text);
        row.Children.Add(time);
        row.Children.Add(weekdays);
        if (!preset) row.Children.Add(Command("删除", () => rows.Children.Remove(row)));
        row.Tag = () => {
            if (string.IsNullOrWhiteSpace(text.Text) || !TimeOnly.TryParseExact(time.Text.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var value))
            {
                row.BringIntoView();
                throw new FormatException("请填写提醒内容和有效的 24 小时时间，例如 09:30。");
            }
            return new DailyReminder(text.Text.Trim(),value,enabled.IsChecked == true,weekdays.IsChecked == true);
        };
        rows.Children.Add(row);
    }

    private void Save()
    {
        try
        {
            var items = rows.Children.Cast<StackPanel>().Select(row => ((Func<DailyReminder>)row.Tag)()).ToArray();
            var settings = new ReminderSettings(items, approach.IsChecked == true);
            if (startup.IsEnabled && (startup.IsChecked == true || Registry.GetValue(@"HKEY_CURRENT_USER\" + RunKey, Entry, null) != null))
            {
                using var key = Registry.CurrentUser.CreateSubKey(RunKey);
                if (startup.IsChecked == true) key.SetValue(Entry, $"\"{Environment.ProcessPath}\"");
                else key.DeleteValue(Entry,false);
            }
            settings.Save();
            Settings = settings;
            DialogResult = true;
        }
        catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            MessageBox.Show(this,ex.Message,"无法保存设置");
        }
    }
}
