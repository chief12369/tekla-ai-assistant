using System;
using System.IO;
using System.Text;

namespace TeklaAI.Services
{
    public static class Logger
    {
        private static readonly object Sync = new object();
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

        public static void Log(string msg)
        {
            try
            {
                lock (Sync)
                {
                    var file = AppPaths.LogFile;
                    var fi = new FileInfo(file);
                    if (fi.Exists && fi.Length > 1024 * 1024)
                    {
                        try { File.Delete(file + ".old"); File.Move(file, file + ".old"); } catch { }
                    }
                    File.AppendAllText(file, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "  " + msg + "\r\n", Utf8NoBom);
                }
            }
            catch { }
        }

        public static void Mcp(string line)
        {
            try
            {
                lock (Sync)
                {
                    var file = AppPaths.McpLogFile;
                    var fi = new FileInfo(file);
                    if (fi.Exists && fi.Length > 512 * 1024)
                    {
                        try { File.Delete(file + ".old"); File.Move(file, file + ".old"); } catch { }
                    }
                    File.AppendAllText(file, DateTime.Now.ToString("HH:mm:ss.fff") + "  " + line + "\r\n", Utf8NoBom);
                }
            }
            catch { }
        }
    }
}
