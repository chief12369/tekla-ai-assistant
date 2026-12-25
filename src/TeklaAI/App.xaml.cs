using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using TeklaAI.Services;

namespace TeklaAI
{
    public partial class App : Application
    {
        private Mutex _mutex;
        private bool _ownsMutex;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            // ---- single instance ----
            const string mutexName = "Global\\TeklaAI_Assistant_SingleInstance_v1";
            try
            {
                bool createdNew;
                _mutex = new Mutex(true, mutexName, out createdNew);
                _ownsMutex = createdNew;
                if (!createdNew)
                {
                    // 已有实例在运行：尝试把它带到前台
                    try
                    {
                        var existing = System.Diagnostics.Process.GetProcessesByName("TeklaAI")
                            .FirstOrDefault(p => p.Id != System.Diagnostics.Process.GetCurrentProcess().Id && p.MainWindowHandle != IntPtr.Zero);
                        if (existing != null) NativeMethods.BringToFront(existing.MainWindowHandle);
                    }
                    catch { }
                    Shutdown(0);
                    return;
                }
            }
            catch (Exception ex) { Logger.Log("Mutex: " + ex.Message); }

            var args = e.Args ?? new string[0];
            string promptArg = null;
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--prompt", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    promptArg = args[i + 1];
                }
            }

            // ---- global exception guards ----
            DispatcherUnhandledException += (s, ex) =>
            {
                Logger.Log("DispatcherUnhandledException: " + ex.Exception);
                try { MessageBox.Show("程序出现未处理的错误：\n" + ex.Exception.Message + "\n\n详细信息已记录到 data\\app.log", "Tekla AI 助手", MessageBoxButton.OK, MessageBoxImage.Warning); } catch { }
                ex.Handled = true;
            };
            AppDomain.CurrentDomain.UnhandledException += (s, ex) => Logger.Log("UnhandledException: " + ex.ExceptionObject);

            AppPaths.EnsureDirectories();
            Logger.Log("===== TeklaAI started, base dir: " + AppPaths.BaseDir + " =====");

            var config = ConfigStore.Load();
            var win = new MainWindow(config, promptArg);
            MainWindow = win;
            win.Show();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try { if (_ownsMutex && _mutex != null) _mutex.ReleaseMutex(); } catch { }
            base.OnExit(e);
        }
    }

    internal static class NativeMethods
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        public static void BringToFront(IntPtr hWnd)
        {
            ShowWindow(hWnd, 9);
            SetForegroundWindow(hWnd);
        }
    }
}
