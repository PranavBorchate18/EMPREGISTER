using System.Collections.Concurrent;
using System.Text;

namespace Employee_Management_System.Services
{
    /// <summary>
    /// Sadha file logger. Live server var Production madhe asli exception
    /// kalat nahi, mhanun Warning/Error ya level che logs
    /// Logs\app-yyyyMMdd.log madhe save hotat.
    /// </summary>
    public sealed class FileLoggerProvider : ILoggerProvider
    {
        private readonly string _folder;
        private readonly LogLevel _minLevel;
        private readonly ConcurrentDictionary<string, FileLogger> _loggers = new();
        private static readonly object Gate = new();

        public FileLoggerProvider(string folder, LogLevel minLevel)
        {
            _folder = folder;
            _minLevel = minLevel;

            try { Directory.CreateDirectory(folder); }
            catch { /* log folder tayar hot nasel tar app band padu naye */ }
        }

        public ILogger CreateLogger(string categoryName) =>
            _loggers.GetOrAdd(categoryName, n => new FileLogger(n, this));

        public void Dispose() { }

        private void Write(string category, LogLevel level, string message, Exception? ex)
        {
            try
            {
                var file = Path.Combine(
                    _folder, $"app-{DateTime.Now:yyyyMMdd}.log");

                var sb = new StringBuilder();
                sb.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"))
                  .Append(" [").Append(level).Append("] ")
                  .Append(category).Append(" - ").AppendLine(message);

                if (ex != null)
                    sb.AppendLine(ex.ToString());

                lock (Gate)
                    File.AppendAllText(file, sb.ToString());
            }
            catch { /* logging kadhihi request fail karu naye */ }
        }

        private sealed class FileLogger : ILogger
        {
            private readonly string _category;
            private readonly FileLoggerProvider _provider;

            public FileLogger(string category, FileLoggerProvider provider)
            {
                _category = category;
                _provider = provider;
            }

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) =>
                logLevel != LogLevel.None && logLevel >= _provider._minLevel;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                if (!IsEnabled(logLevel)) return;
                _provider.Write(_category, logLevel, formatter(state, exception), exception);
            }
        }
    }
}