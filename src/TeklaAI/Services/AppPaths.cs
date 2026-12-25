using System;
using System.IO;

namespace TeklaAI.Services
{
    /// <summary>便携路径约定：一切相对于 exe 所在目录。</summary>
    public static class AppPaths
    {
        public static readonly string BaseDir = AppDomain.CurrentDomain.BaseDirectory;
        public static readonly string ConfigFile = Path.Combine(BaseDir, "config.json");
        public static readonly string McpDir = Path.Combine(BaseDir, "mcp");
        public static readonly string McpExe = Path.Combine(McpDir, "TeklaMcp.Server.exe");

        private static string _dataDir;
        public static string DataDir
        {
            get
            {
                if (_dataDir != null) return _dataDir;
                // 优先把日志放在便携目录；若 U 盘只读或权限不足，退回用户目录
                try
                {
                    var d = Path.Combine(BaseDir, "data");
                    Directory.CreateDirectory(d);
                    var probe = Path.Combine(d, ".writetest");
                    File.WriteAllText(probe, "ok");
                    File.Delete(probe);
                    _dataDir = d;
                }
                catch
                {
                    _dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TeklaAI", "data");
                    try { Directory.CreateDirectory(_dataDir); } catch { }
                }
                return _dataDir;
            }
        }

        public static string LogFile { get { return Path.Combine(DataDir, "app.log"); } }
        public static string McpLogFile { get { return Path.Combine(DataDir, "mcp.log"); } }

        public static void EnsureDirectories()
        {
            try { Directory.CreateDirectory(DataDir); } catch { }
        }
    }
}
