using System;
using System.IO;
using System.Text;

namespace CpuCap
{
    /// <summary>The log in %LOCALAPPDATA%\CPU Cap\cpucap.log (at most ~1 MB plus one old copy).</summary>
    internal static class Log
    {
        private const long MaxSize = 1024 * 1024;
        private static readonly object Sync = new object();

        public static string FilePath => Path.Combine(Settings.DataDir, "cpucap.log");

        public static void Info(string message) => Write("INFO", message);

        public static void Error(string message, Exception ex = null) =>
            Write("ERROR", ex == null ? message : message + ": " + ex);

        private static void Write(string level, string message)
        {
            try
            {
                lock (Sync)
                {
                    Directory.CreateDirectory(Settings.DataDir);
                    var file = new FileInfo(FilePath);
                    if (file.Exists && file.Length > MaxSize)
                    {
                        string old = Path.Combine(Settings.DataDir, "cpucap.old.log");
                        File.Copy(FilePath, old, true);
                        File.Delete(FilePath);
                    }
                    File.AppendAllText(FilePath,
                        $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {message}{Environment.NewLine}",
                        new UTF8Encoding(true));
                }
            }
            catch
            {
                // The log must never crash the app.
            }
        }
    }
}
