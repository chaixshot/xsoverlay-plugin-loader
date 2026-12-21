using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.Loader;
using System.Threading;

[assembly: AssemblyVersion(MyPluginInfos.PLUGIN_VERSION)]
[assembly: AssemblyFileVersion(MyPluginInfos.PLUGIN_VERSION)]
[assembly: AssemblyInformationalVersion(MyPluginInfos.PLUGIN_VERSION)]

namespace xsoverlay_plugin_loader
{
    public class MyPluginInfos
    {
        public const string PLUGIN_GUID = "xsoverlay_plugin_loader";
        public const string PLUGIN_NAME = "XSOverlay Plugin Loader";
        public const string PLUGIN_VERSION = "1.0.0";
    }

    public class PluginLoader
    {
        private static Assembly? origAsm;
        private static readonly HashSet<string> resolving = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Lock logLock = new();

        private static void WriteLog(string logPath, string message)
        {
            lock (logLock)
                File.AppendAllText(logPath, message + "\n");
        }

        public static int Main(string[] args)
        {
            string baseDir = AppContext.BaseDirectory;
            string pluginsDir = Path.Combine(baseDir, "plugins");
            string logPath = Path.Combine(pluginsDir, "logs", "xsoverlay_plugin_loader.log");

            try
            {
                WriteLog(logPath, "[xsoverlay-plugin-loader] Started (Native XSOverlay C# plugin loader).");
                RotateLogs(Logger.LogFileDir);

                PluginContext.PluginGuid = MyPluginInfos.PLUGIN_GUID;
                PluginContext.PluginName = MyPluginInfos.PLUGIN_NAME;
                PluginContext.PluginVersion = MyPluginInfos.PLUGIN_VERSION;

                Logger.EnsureInitialized();
                string origAppPath = Path.Combine(baseDir, "XSOverlay.App.Original.dll");
                if (!File.Exists(origAppPath))
                {
                    WriteLog(logPath, $"[xsoverlay-plugin-loader] ERROR: XSOverlay.App.Original.dll not found at {origAppPath}");
                    return 1;
                }

                string[] probeDirs =
                [
                    baseDir,
                    pluginsDir
                ];

                AssemblyLoadContext.Default.Resolving += (context, assemblyName) => ResolveAssembly(context, assemblyName, probeDirs, logPath);

                origAsm = AssemblyLoadContext.Default.LoadFromAssemblyPath(origAppPath);
                WriteLog(logPath, $"[xsoverlay-plugin-loader] Loaded original app assembly: {origAsm.FullName}");

                List<string> pluginPaths = [];
                if (Directory.Exists(pluginsDir))
                {
                    foreach (string dll in Utils.GetFilesRecursive(pluginsDir, "*.dll"))
                        pluginPaths.Add(dll);
                }

                if (pluginPaths.Count > 0)
                {
                    WriteLog(logPath, $"[xsoverlay-plugin-loader] Discovered {pluginPaths.Count} plugin DLL(s) in ./plugins.");
                    foreach (string pluginPath in pluginPaths)
                    {
                        try
                        {
                            var pluginAsm = AssemblyLoadContext.Default.LoadFromAssemblyPath(pluginPath);
                            WriteLog(logPath, $"[xsoverlay-plugin-loader] Loading plugin assembly from {pluginPath}: {pluginAsm.FullName}");
                            InvokePluginAwake(pluginAsm, logPath);
                        }
                        catch (Exception ex)
                        {
                            WriteLog(logPath, $"[xsoverlay-plugin-loader] Failed loading plugin assembly {pluginPath}: {ex.Message}");
                        }
                    }
                }
                else
                {
                    WriteLog(logPath, "[xsoverlay-plugin-loader] No plugin DLLs found in ./plugins.");
                }
            }
            catch (Exception ex)
            {
                WriteLog(logPath, $"[xsoverlay-plugin-loader] Exception: {ex}");
                if (ex.GetType().GetProperty("LoaderExceptions")?.GetValue(ex) is Array loaderExceptions)
                {
                    foreach (object? loaderEx in loaderExceptions)
                    {
                        if (loaderEx != null)
                            WriteLog(logPath, $"[xsoverlay-plugin-loader]   LoaderException: {loaderEx}");
                    }
                }
            }

            return RunOriginalApp(origAsm, args, logPath);

        private static void RotateLogs(string logsDir)
        {
            if (!Directory.Exists(logsDir))
                return;

            string[] logFiles = Directory.GetFiles(logsDir, "*.log");
            if (logFiles.Length == 0)
                return;

            DateTime creationTime = logFiles.Select(File.GetCreationTime).Min();
            string timestampFolder = Path.Combine(logsDir, creationTime.ToString("yyyy-MM-dd_HH.mm.ss", CultureInfo.InvariantCulture));
            Directory.CreateDirectory(timestampFolder);

            foreach (string logFile in logFiles)
            {
                string destFile = Path.Combine(timestampFolder, Path.GetFileName(logFile));
                try
                {
                    File.Move(logFile, destFile);
                }
                catch
                {
                    // Ignore individual move errors if a file is locked
                }
            }

            var logDirs = Directory.GetDirectories(logsDir)
                .Select(d => new DirectoryInfo(d))
                .OrderBy(d => d.CreationTime)
                .ToList();

            while (logDirs.Count > 10)
            {
                try
                {
                    logDirs[0].Delete(true);
                }
                catch
                {
                    // Ignore deletion errors
                }
                logDirs.RemoveAt(0);
            }
        }

        private static Assembly? ResolveAssembly(AssemblyLoadContext context, AssemblyName assemblyName, string[] probeDirs, string logPath)
        {
            string? simpleName = assemblyName.Name;
            if (string.IsNullOrEmpty(simpleName))
                return null;

            if (string.Equals(simpleName, "XSOverlay.App", StringComparison.OrdinalIgnoreCase) && origAsm != null)
                return origAsm;

            if (string.Equals(simpleName, "0Harmony", StringComparison.OrdinalIgnoreCase))
            {
                var asm = typeof(PluginLoader).Assembly;
                using var stream = asm.GetManifestResourceStream("0Harmony.dll");

                if (stream != null)
                {
                    WriteLog(logPath, "[xsoverlay-plugin-loader] Loaded 0Harmony from embedded resource.");
                    return context.LoadFromStream(stream);
                }

                string availableResources = string.Join(", ", asm.GetManifestResourceNames());
                WriteLog(logPath, $"[xsoverlay-plugin-loader] WARNING: 0Harmony embedded resource not found! Available resources: [{availableResources}]");
            }

            lock (resolving)
            {
                if (!resolving.Add(simpleName))
                    return null;
            }

            try
            {
                string fileName = simpleName + ".dll";
                foreach (string dir in probeDirs)
                {
                    string candidate = Path.Combine(dir, fileName);
                    if (File.Exists(candidate))
                    {
                        try
                        {
                            var loaded = context.LoadFromAssemblyPath(candidate);
                            WriteLog(logPath, $"[xsoverlay-plugin-loader] Resolved {simpleName} -> {candidate}");
                            return loaded;
                        }
                        catch (Exception ex)
                        {
                            WriteLog(logPath, $"[xsoverlay-plugin-loader] Failed resolving {candidate}: {ex.Message}");
                        }
                    }
                }
            }
            finally
            {
                lock (resolving)
                    resolving.Remove(simpleName);
            }

            return null;
        }

        private static bool InvokePluginAwake(Assembly pluginAsm, string logPath)
        {
            foreach (var typeInfo in pluginAsm.DefinedTypes)
            {
                try
                {
                    var type = typeInfo.AsType();
                    var pluginAttr = type.GetCustomAttribute<XSOverlayPluginAttribute>();
                    if (pluginAttr != null)
                    {
                        WriteLog(logPath, $"[xsoverlay-plugin-loader] Found plugin: {pluginAttr.Name} v{pluginAttr.Version} ({pluginAttr.Guid}) on type {type.FullName}");
                        Logger.EnsureInitialized();

                        if (TryInvokeEntryOnType(type, logPath))
                            return true;
                    }
                }
                catch (Exception ex)
                {
                    WriteLog(logPath, $"[xsoverlay-plugin-loader] Type inspection exception in {pluginAsm.GetName().Name}: {ex.Message}");
                }
            }

            WriteLog(logPath, $"[xsoverlay-plugin-loader] No [XSOverlayPlugin] decorated class with Awake() executed for {pluginAsm.GetName().Name}.");
            return false;
        }

        private static bool TryInvokeEntryOnType(Type type, string logPath)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
            foreach (var method in type.GetMethods(flags))
            {
                if (method.Name == "Awake" && method.GetParameters().Length == 0)
                {
                    WriteLog(logPath, $"[xsoverlay-plugin-loader] Found Awake() in {type.FullName}, invoking...");
                    try
                    {
                        object? instance = method.IsStatic ? null : Activator.CreateInstance(type);
                        method.Invoke(instance, null);
                        WriteLog(logPath, $"[xsoverlay-plugin-loader] Plugin entry {type.FullName}.Awake() executed successfully!");
                        return true;
                    }
                    catch (TargetInvocationException tie)
                    {
                        Exception realEx = tie.InnerException ?? tie;
                        WriteLog(logPath, $"[xsoverlay-plugin-loader] Exception invoking {type.FullName}.Awake(): {realEx}");
                        return false;
                    }
                    catch (Exception ex)
                    {
                        WriteLog(logPath, $"[xsoverlay-plugin-loader] Exception invoking {type.FullName}.Awake(): {ex}");
                        return false;
                    }
                }
            }
            return false;
        }

        private static int RunOriginalApp(Assembly? origAsm, string[] args, string logPath)
        {
            if (origAsm == null)
            {
                WriteLog(logPath, "[xsoverlay-plugin-loader] ERROR: Original assembly not loaded.");
                return 1;
            }

            try
            {
                MethodInfo? entryPoint = origAsm.EntryPoint ?? origAsm.GetType("XSOverlay.App.Program", throwOnError: false)?.GetMethod("Main", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);

                if (entryPoint == null)
                {
                    WriteLog(logPath, "[xsoverlay-plugin-loader] ERROR: Original entry point not found!");
                    return 1;
                }

                WriteLog(logPath, $"[xsoverlay-plugin-loader] Invoking original entry point {entryPoint.DeclaringType?.FullName}.{entryPoint.Name}...");
                object?[]? invokeArgs = entryPoint.GetParameters().Length == 0 ? null : [args];
                object? result = entryPoint.Invoke(null, invokeArgs);
                return result is int exitCode ? exitCode : 0;
            }
            catch (TargetInvocationException tie) when (tie.InnerException != null)
            {
                WriteLog(logPath, $"[xsoverlay-plugin-loader] Original app threw exception: {tie.InnerException}");
                ExceptionDispatchInfo.Capture(tie.InnerException).Throw();
                return 1;
            }
            catch (Exception ex)
            {
                WriteLog(logPath, $"[xsoverlay-plugin-loader] Chain-load Exception: {ex}");
                return 1;
            }
        }
    }
}
