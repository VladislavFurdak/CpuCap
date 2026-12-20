using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows.Forms;

namespace CpuCap
{
    internal static class Program
    {
        // Names of the named objects. The installer also checks MutexName (CheckForMutexes).
        public const string MutexName = "CpuCap.SingleInstance";
        public const string ExitEventName = "CpuCap.Exit";
        public const string ShowEventName = "CpuCap.Show";

        public static string Version => typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";

        /// <summary>
        /// Arguments:
        ///   --autostart   started at Windows sign-in (no welcome notification);
        ///   --exit        close the running copy (the installer uses it before an upgrade or uninstall);
        ///   --reset-power restart the NVIDIA Dynamic Boost driver (the "Remove cap" button,
        ///                 started with administrator rights through the UAC prompt);
        ///   developer tool modes — see <see cref="DevTools"/>.
        /// </summary>
        [STAThread]
        private static int Main(string[] args)
        {
            var arguments = new List<string>(args);
            if (Has(arguments, "--exit"))
                return RequestExit();
            if (Has(arguments, PowerReset.Argument))
                return PowerReset.Run();

            int? devResult = DevTools.TryRun(arguments);
            if (devResult.HasValue)
                return devResult.Value;

            using (var mutex = new Mutex(true, MutexName, out bool createdNew))
            {
                if (!createdNew)
                {
                    // Already running: ask that copy to show the Status window and exit.
                    Signal(ShowEventName);
                    return 0;
                }
                try
                {
                    Run(Has(arguments, "--autostart"));
                }
                finally
                {
                    mutex.ReleaseMutex();
                }
            }
            return 0;
        }

        private static void Run(bool startedByAutostart)
        {
            Application.SetHighDpiMode(HighDpiMode.SystemAware);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => Log.Error("Unhandled error", e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                Log.Error("Fatal error", e.ExceptionObject as Exception);

            using (var app = new TrayApp(startedByAutostart))
                Application.Run(app);
        }

        /// <summary>Closes the running copy and waits for it to exit (up to 10 s).</summary>
        private static int RequestExit()
        {
            if (!Signal(ExitEventName))
                return 0; // nothing is running

            using (var mutex = new Mutex(false, MutexName))
            {
                try
                {
                    if (mutex.WaitOne(TimeSpan.FromSeconds(10)))
                        mutex.ReleaseMutex();
                }
                catch (AbandonedMutexException)
                {
                    // The copy exited without releasing the mutex — that's enough for us.
                    try { mutex.ReleaseMutex(); } catch { }
                }
            }
            return 0;
        }

        private static bool Signal(string eventName)
        {
            if (!EventWaitHandle.TryOpenExisting(eventName, out var handle))
                return false;
            using (handle)
                handle.Set();
            return true;
        }

        private static bool Has(List<string> args, string name) =>
            args.Exists(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
    }
}
