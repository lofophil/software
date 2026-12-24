using System;
using System.IO;

namespace SubtitleDisplay
{
    internal static class Log
    {
        static readonly object Gate = new();

        public static void Event(LogCode code, long count = 0)
        {
            try
            {
                System.Threading.Tasks.Task.Run(() =>
                {
                    try
                    {
                        lock (Gate)
                        {
                            var path = Path.Combine(AppSettings.DataDirectory, "log.txt");
                            var fi = new FileInfo(path);
                            if (fi.Exists && fi.Length > 1_000_000) fi.Delete();
                            File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {code} {count}{Environment.NewLine}");
                        }
                    }
                    catch { }
                });
            }
            catch { /* logging must never crash the app */ }
        }
    }
}
