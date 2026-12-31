using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Windows.Forms;

internal static class Program
{
    [STAThread]
    static void Main()
    {
        if (MessageBox.Show("安装 My Cat 到当前用户？", "My Cat 安装", MessageBoxButtons.OKCancel) != DialogResult.OK) return;
        try
        {
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "MyCat");
            Directory.CreateDirectory(root);
            var version = Assembly.GetExecutingAssembly().GetName().Version!.ToString(3);
            var destination = Path.Combine(root, version);
            if (!Directory.Exists(destination))
            {
                var stage = Path.Combine(root, Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(stage);
                using var payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("MyCat.payload.zip") ?? throw new IOException("安装包缺少文件");
                ZipFile.ExtractToDirectory(payload, stage);
                if (!File.Exists(Path.Combine(stage, "MyCat.WindowsShell.exe"))) throw new IOException("安装包无效");
                Directory.Move(stage, destination);
            }
            var exe = Path.Combine(destination, "MyCat.WindowsShell.exe");
            var menu = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "My Cat");
            Directory.CreateDirectory(menu);
            var shellType = Type.GetTypeFromProgID("WScript.Shell") ?? throw new IOException("无法创建快捷方式");
            dynamic shell = Activator.CreateInstance(shellType)!;
            foreach (var link in new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "My Cat.lnk"), Path.Combine(menu, "My Cat.lnk") })
            {
                dynamic shortcut = shell.CreateShortcut(link);
                shortcut.TargetPath = exe;
                shortcut.WorkingDirectory = destination;
                shortcut.IconLocation = exe + ",0";
                shortcut.Save();
            }
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\MyCat");
            key.SetValue("DisplayName", "My Cat");
            key.SetValue("DisplayVersion", version);
            key.SetValue("UninstallString", $"powershell.exe -NoProfile -ExecutionPolicy Bypass -File \"{Path.Combine(destination, "Uninstall-MyCat.ps1")}\"");
            Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = destination, UseShellExecute = true });
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "My Cat 安装失败"); }
    }
}
