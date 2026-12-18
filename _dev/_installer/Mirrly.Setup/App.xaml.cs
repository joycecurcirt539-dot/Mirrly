using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace Mirrly.Setup;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        string exeName = Path.GetFileName(Environment.GetCommandLineArgs().FirstOrDefault() ?? "");
        bool isUninstall = e.Args.Any(a => a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase)) ||
                           exeName.Equals(InstallEngine.UninstallExeName, StringComparison.OrdinalIgnoreCase);
        bool isSilent = e.Args.Any(a => a.Equals("--silent", StringComparison.OrdinalIgnoreCase));
        string? dirArg = GetArgValue(e.Args, "--dir");
        string? previewView = GetArgValue(e.Args, "--preview-view");

        if (isSilent)
        {
            RunSilentAsync(isUninstall, dirArg).GetAwaiter().GetResult();
            Shutdown(0);
            return;
        }

        var win = new MainWindow(isUninstall, dirArg, previewView);
        MainWindow = win;
        win.Show();
    }

    private static string? GetArgValue(string[] args, string flag)
    {
        string prefix = flag + "=";
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return args[i].Substring(prefix.Length).Trim('"', ' ');
            }

            if (args[i].Equals(flag, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                return args[i + 1].Trim('"', ' ');
            }
        }

        return null;
    }

    private static async Task RunSilentAsync(bool isUninstall, string? dirArg)
    {
        var progress = new Progress<(string Status, double Progress)>(_ => { });
        if (isUninstall)
        {
            string? dir = !string.IsNullOrWhiteSpace(dirArg)
                ? dirArg!
                : InstallEngine.TryGetExistingInstallDirectory();
            if (!string.IsNullOrWhiteSpace(dir))
            {
                await InstallEngine.UninstallAsync(dir!, removeUserData: false, ru: true, progress);
            }
        }
        else
        {
            var report = SystemChecks.InspectSystem(dirArg);
            if (!report.IsOsSupported)
            {
                return;
            }

            string dir = !string.IsNullOrWhiteSpace(dirArg) ? dirArg! : InstallEngine.GetDefaultInstallDirectory();
            await InstallEngine.InstallAsync(
                dir,
                installVcRedistIfMissing: !report.HasVcRedistX64,
                createDesktopShortcut: true,
                createStartMenuShortcut: true,
                runAtStartup: false,
                ru: true,
                progress,
                CancellationToken.None);
        }
    }
}
