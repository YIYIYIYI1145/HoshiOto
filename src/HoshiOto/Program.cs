using System.Windows.Forms;
using HoshiOto.Services;

namespace HoshiOto;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        using var mutex = new Mutex(initiallyOwned: true, name: @"Local\HoshiOto_SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            bool exitRequested = args.Any(a => a.Equals("--exit", StringComparison.OrdinalIgnoreCase));
            bool showRequested = args.Any(a => a.Equals("--show", StringComparison.OrdinalIgnoreCase));
            bool autoStartQuiet = args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase)) &&
                                  !exitRequested && !showRequested;
            if (autoStartQuiet)
            {
                // A second auto-start should stay quiet in the background.
                return;
            }
            // Clicking the desktop icon (or running without --minimized) while the app is in the
            // background signals the first instance to restore and focus its main window.
            SignalExisting(exitRequested ? @"Local\HoshiOto_Exit" : @"Local\HoshiOto_Show");
            return;
        }

        ApplicationConfiguration.Initialize();
        AppPaths.EnsureLocalDir();
        AppLog.Info("==== 星音·逸 启动 ====");

        var config = ConfigStore.Load();
        bool startMinimized = config.StartMinimized || args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        bool debug = args.Any(a => a.Equals("--debug", StringComparison.OrdinalIgnoreCase));

        try
        {
            var service = new HoshiService(config);
            using var form = new MainForm(service, startMinimized, debug);
            Application.Run(form);
            service.Dispose();
        }
        catch (Exception ex)
        {
            AppLog.Error("启动失败", ex);
            MessageBox.Show("星音·逸 启动失败：\n" + ex.Message, "星音·逸",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        AppLog.Info("==== 星音·逸 退出 ====");
    }

    /// <summary>Wait briefly for the first instance to create its IPC event, then signal it.</summary>
    private static bool SignalExisting(string eventName)
    {
        for (int i = 0; i < 25; i++)
        {
            try
            {
                using var ev = EventWaitHandle.OpenExisting(eventName);
                ev.Set();
                return true;
            }
            catch
            {
                Thread.Sleep(100);
            }
        }
        return false;
    }
}
