using Microsoft.Win32.SafeHandles;
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace xsoverlay_plugin_loader
{
    /// <summary>
    /// Thread-safe logging service for plugin output and console debugging.
    /// </summary>
    public static class Logger
    {
        #region Properties & Settings

        private static readonly Lock LockState = new();
        private static readonly ConcurrentDictionary<string, StreamWriter> LogWriters = new(StringComparer.OrdinalIgnoreCase);
        private static bool consoleInitialized;
        private static bool consoleAvailable;

        public static string LogFileDir => Path.Combine(PluginLoader.PluginDir, "logs");
        public static string LogFilePath => Path.Combine(LogFileDir, $"{PluginContext.GetCallingPluginInfo().guid}.log");
        public static Action<ConsoleKey>? OnFunctionKeyPressed { get; set; }

#if DEBUG
        public static bool EnableConsole { get; set; } = true;
#else
        public static bool EnableConsole { get; set; } = false;
#endif

        #endregion

        #region Public Logging Methods

        /// <summary>
        /// Logs an informational message.
        /// </summary>
        public static void Info(object message, [CallerFilePath] string filePath = "")
        {
            Write("INFO", FormatMessage(message, filePath), ConsoleColor.Gray);
        }

        /// <summary>
        /// Logs a warning message.
        /// </summary>
        public static void Warning(object message, [CallerFilePath] string filePath = "")
        {
            Write("WARN", FormatMessage(message, filePath), ConsoleColor.Yellow);
        }

        /// <summary>
        /// Logs a warning message.
        /// </summary>
        public static void Warn(object message, [CallerFilePath] string filePath = "")
        {
            Write("WARN", FormatMessage(message, filePath), ConsoleColor.Yellow);
        }

        /// <summary>
        /// Logs a debug message.
        /// </summary>
        public static void Debug(object message, [CallerFilePath] string filePath = "", [CallerMemberName] string memberName = "")
        {
            ArgumentNullException.ThrowIfNull(memberName);
            Write("Debug", FormatMessage(message, filePath), ConsoleColor.DarkGray);
        }

        /// <summary>
        /// Logs an error message or exception.
        /// </summary>
        public static void Error(object message, [CallerFilePath] string filePath = "")
        {
            string formatted = message is Exception ex ? ex.ToString() : (message?.ToString() ?? string.Empty);
            Write("ERROR", FormatMessage(formatted, filePath), ConsoleColor.Red);
        }

        /// <summary>
        /// Logs an error message with an accompanying exception.
        /// </summary>
        public static void Error(Exception ex, string message, [CallerFilePath] string filePath = "")
        {
            string formatted = string.IsNullOrWhiteSpace(message) ? ex.ToString() : $"{message}: {ex}";
            Write("ERROR", FormatMessage(formatted, filePath), ConsoleColor.Red);
        }

        #endregion

        #region Internal Formatting & Writing

        private static string FormatMessage<T>(T message, string filePath)
        {
            string msg = message?.ToString() ?? string.Empty;
            if (string.IsNullOrEmpty(filePath))
                return msg;

            string className = Path.GetFileNameWithoutExtension(filePath);
            if (string.IsNullOrEmpty(className))
                return msg;

            string prefix = $"[{className}]";
            if (msg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return msg;

            return $"{prefix} {msg}";
        }

        private static StreamWriter GetLogWriter(string filePath)
        {
            return LogWriters.GetOrAdd(filePath, path =>
            {
                var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                return new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
                {
                    AutoFlush = true
                };
            });
        }

        private static void Write(string level, string message, ConsoleColor color)
        {
            var (_, name, _) = PluginContext.GetCallingPluginInfo();
            string timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");
            string timestampPart = $"[{timestamp}]";
            string pluginPart = $"[{name}]";
            string levelPart = $"[{level}]";
            string fileLine = $"{timestampPart} {pluginPart} {levelPart} {message}";

            lock (LockState)
            {
                try
                {
                    var writer = GetLogWriter(LogFilePath);
                    writer.WriteLine(fileLine);
                }
                catch
                {
                    // Ignore disk write exceptions so runtime logging continues
                }

                if (!EnableConsole)
                    return;

                EnsureConsole();
                if (!consoleAvailable)
                    return;

                try
                {
                    WriteConsoleColored(timestampPart, pluginPart, levelPart, message, color);
                }
                catch
                {
                    // Ignore console output failures so file logging continues cleanly
                }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void WriteConsoleColored(string timestampPart, string pluginPart, string levelPart, string message, ConsoleColor color)
        {
            ConsoleColor previousColor = Console.ForegroundColor;

            // Timestamp in DarkGray
            Console.ForegroundColor = ConsoleColor.DarkGray;
            Console.Write(timestampPart + " ");

            // Plugin Name in DarkCyan
            Console.ForegroundColor = ConsoleColor.DarkCyan;
            Console.Write(pluginPart + " ");

            // Level in log-level color
            Console.ForegroundColor = color;
            Console.Write(levelPart + " ");

            // Check if message has [ClassName] prefix and render ClassName tag in DarkGray
            if (message.StartsWith('[') && message.Contains(']'))
            {
                int closingIndex = message.IndexOf(']');
                string tag = message[..(closingIndex + 1)];
                string rest = message[(closingIndex + 1)..].TrimStart();

                Console.ForegroundColor = ConsoleColor.DarkGray;
                Console.Write(tag + " ");

                Console.ForegroundColor = ConsoleColor.White;
                Console.WriteLine(rest);
            }
            else
            {
                Console.ForegroundColor = ConsoleColor.White;
                Console.WriteLine(message);
            }

            Console.ForegroundColor = previousColor;
        }

        #endregion

        #region Console Lifetime & Debug Helpers

        private static void EnsureConsole()
        {
            if (consoleInitialized)
                return;
            consoleInitialized = true;

            if (!EnableConsole)
            {
                consoleAvailable = false;
                return;
            }

            if (!OperatingSystem.IsWindows())
            {
                consoleAvailable = true;
                Console.CancelKeyPress += (sender, e) =>
                {
                    e.Cancel = true;
                    RequestGracefulShutdown();
                };
                return;
            }

            try
            {
                bool allocated = GetConsoleWindow() != IntPtr.Zero || AllocConsole();
                if (!allocated)
                    return;

                SetConsoleTitle($"Plugin Loader Console");
                SetConsoleOutputCP(65001);

                try
                {
                    if (Console.BufferHeight < 10000)
                        Console.BufferHeight = 10000;
                }
                catch { }

                IntPtr conOut = CreateFileW("CONOUT$", GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);

                if (conOut != IntPtr.Zero && conOut != new IntPtr(-1))
                {
                    SetStdHandle(STD_OUTPUT_HANDLE, conOut);
                    SetStdHandle(STD_ERROR_HANDLE, conOut);

                    var outStream = new FileStream(new SafeFileHandle(conOut, ownsHandle: false), FileAccess.Write);
                    var writer = new StreamWriter(outStream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
                    {
                        AutoFlush = true
                    };
                    Console.SetOut(writer);
                    Console.SetError(writer);
                }

                Console.CancelKeyPress += (sender, e) =>
                {
                    e.Cancel = true;
                    RequestGracefulShutdown();
                };

                StartConsoleKeyListener();

                consoleAvailable = true;
            }
            catch
            {
                consoleAvailable = false;
            }
        }

        private static void StartConsoleKeyListener()
        {
            Thread keyThread = new(() =>
            {
                Info("[DebugConsole] Press [F1]-[F12] in console.");
                while (consoleAvailable)
                {
                    try
                    {
                        if (Console.KeyAvailable)
                        {
                            ConsoleKeyInfo key = Console.ReadKey(intercept: true);
                            if (key.Key >= ConsoleKey.F1 && key.Key <= ConsoleKey.F12)
                            {
                                string keyName = key.Key.ToString();
                                Info($"[DebugConsole] [{keyName}] pressed.");
                                OnFunctionKeyPressed?.Invoke(key.Key);
                            }
                        }
                        else
                        {
                            Thread.Sleep(100);
                        }
                    }
                    catch
                    {
                        Thread.Sleep(500);
                    }
                }
            })
            {
                IsBackground = true,
                Name = "PluginLogger_ConsoleKeyListener"
            };
            keyThread.Start();
        }

        private static void RequestGracefulShutdown()
        {
            Info("Ctrl+C pressed. Requesting graceful shutdown...");
            try
            {
                IntPtr hwnd = GetConsoleWindow();
                if (hwnd != IntPtr.Zero && OperatingSystem.IsWindows())
                    PostMessage(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                else
                    System.Diagnostics.Process.GetCurrentProcess().CloseMainWindow();
            }
            catch
            {
                Environment.Exit(0);
            }
        }

        #endregion

        #region Native Win32 Imports & Constants

        private const int STD_OUTPUT_HANDLE = -11;
        private const int STD_ERROR_HANDLE = -12;

        private const uint GENERIC_READ = 0x80000000;
        private const uint GENERIC_WRITE = 0x40000000;
        private const uint FILE_SHARE_READ = 0x00000001;
        private const uint FILE_SHARE_WRITE = 0x00000002;
        private const uint OPEN_EXISTING = 3;
        private const uint WM_CLOSE = 0x0010;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AllocConsole();

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetConsoleWindow();

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFileW(
            string lpFileName,
            uint dwDesiredAccess,
            uint dwShareMode,
            IntPtr lpSecurityAttributes,
            uint dwCreationDisposition,
            uint dwFlagsAndAttributes,
            IntPtr hTemplateFile
        );

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetStdHandle(int nStdHandle, IntPtr hHandle);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetConsoleTitle(string lpConsoleTitle);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetConsoleOutputCP(uint wCodePageID);

        #endregion
    }
}
