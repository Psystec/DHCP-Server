using System;
using System.IO;

namespace DHCP_Server.Logging
{
    public class Logger
    {
        private readonly string _logFile;
        private readonly object _lock = new object();

        public Logger(string logFile = "DHCP_Server.log")
        {
            _logFile = logFile;
        }

        public void Log(string message, string level = "INFO")
        {
            string logEntry = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{level}] {message}";
            Console.WriteLine(logEntry);

            lock (_lock)
            {
                try
                {
                    File.AppendAllText(_logFile, logEntry + Environment.NewLine);
                }
                catch { /* Ignore file write errors */ }
            }
        }

        public void Info(string message) => Log(message, "INFO");
        public void Warn(string message) => Log(message, "WARN");
        public void Error(string message) => Log(message, "ERROR");
    }
}
