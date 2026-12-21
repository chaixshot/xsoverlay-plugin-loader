using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.Loader;
using xsoverlay_plugin_loader;

[assembly: AssemblyVersion(PluginLoaderInfo.PLUGIN_VERSION)]
[assembly: AssemblyFileVersion(PluginLoaderInfo.PLUGIN_VERSION)]
[assembly: AssemblyInformationalVersion(PluginLoaderInfo.PLUGIN_VERSION)]

namespace xsoverlay_plugin_loader
{
    /// <summary>
    /// Metadata constants for the XSOverlay Plugin Loader binary.
    /// </summary>
    public static class PluginLoaderInfo
    {
        public const string PLUGIN_GUID = "xsoverlay_plugin_loader";
        public const string PLUGIN_NAME = "XSOverlay Plugin Loader";
        public const string PLUGIN_VERSION = "1.0.0";
    }

    /// <summary>
    /// Core runtime bootstrapper and plugin assembly loader for XSOverlay.
    /// </summary>
    [XSOverlayPlugin(PluginLoaderInfo.PLUGIN_GUID, PluginLoaderInfo.PLUGIN_NAME, PluginLoaderInfo.PLUGIN_VERSION)]
    public static class PluginLoader
    {
        public static string PluginDir => Path.Combine(AppContext.BaseDirectory, "plugins");

        private static Assembly? origAsm;
        private static readonly HashSet<string> resolving = new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, Assembly?> resolvedAssemblyCache = new(StringComparer.OrdinalIgnoreCase);

        public static int Main(string[] args)
        {
            RotateLogs(Logger.LogFileDir);

            Directory.CreateDirectory(PluginDir);
            Directory.CreateDirectory(Logger.LogFileDir);
            Directory.CreateDirectory(ConfigFile.ConfigFileDir);

            try
            {
                Logger.Info("Started (Native XSOverlay C# plugin loader).");

                string baseDir = AppContext.BaseDirectory;
                string origAppPath = Path.Combine(baseDir, "XSOverlay.App.Original.dll");
                if (!File.Exists(origAppPath))
                {
                    Logger.Error($"XSOverlay.App.Original.dll not found at {origAppPath}");
                    return 1;
                }

                string[] probeDirs =
                [
                    baseDir,
                    PluginDir
                ];

                AssemblyLoadContext.Default.Resolving += (context, assemblyName) => ResolveAssembly(context, assemblyName, probeDirs);

                origAsm = AssemblyLoadContext.Default.LoadFromAssemblyPath(origAppPath);
                Logger.Info($"Loaded original app assembly: {origAsm.FullName}");

                List<string> pluginPaths = [];
                if (Directory.Exists(PluginDir))
                {
                    foreach (string dll in Utils.GetFilesRecursive(PluginDir, "*.dll"))
                        pluginPaths.Add(dll);
                }

                if (pluginPaths.Count > 0)
                {
                    Logger.Info($"Discovered {pluginPaths.Count} plugin DLL(s) in ./plugins.");
                    List<(Type type, object? instance)> activePlugins = [];

                    foreach (string pluginPath in pluginPaths)
                    {
                        try
                        {
                            var pluginAsm = AssemblyLoadContext.Default.LoadFromAssemblyPath(pluginPath);
                            Logger.Info($"Loading plugin assembly from {pluginPath}: {pluginAsm.FullName}");
                            var entry = InvokePluginAwake(pluginAsm);
                            if (entry.HasValue)
                                activePlugins.Add(entry.Value);
                        }
                        catch (Exception ex)
                        {
                            Logger.Info($"Failed loading plugin assembly {pluginPath}: {ex.Message}");
                        }
                    }

                    if (activePlugins.Count > 0)
                    {
                        Logger.Info("Invoking Start() on all loaded plugins...");
                        foreach (var (type, instance) in activePlugins)
                            InvokeMethodOnType(type, instance, "Start");
                    }
                }
                else
                {
                    Logger.Info("No plugin DLLs found in ./plugins.");
                }
            }
            catch (Exception ex)
            {
                Logger.Info($"Exception: {ex}");
                if (ex.GetType().GetProperty("LoaderExceptions")?.GetValue(ex) is Array loaderExceptions)
                {
                    foreach (object? loaderEx in loaderExceptions)
                    {
                        if (loaderEx != null)
                            Logger.Info($"  LoaderException: {loaderEx}");
                    }
                }
            }

            return RunOriginalApp(origAsm, args);
        }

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

        private static Assembly? ResolveAssembly(AssemblyLoadContext context, AssemblyName assemblyName, string[] probeDirs)
        {
            string? simpleName = assemblyName.Name;
            if (string.IsNullOrEmpty(simpleName))
                return null;

            if (resolvedAssemblyCache.TryGetValue(simpleName, out var cached))
                return cached;

            if (string.Equals(simpleName, "XSOverlay.App", StringComparison.OrdinalIgnoreCase) && origAsm != null)
            {
                resolvedAssemblyCache[simpleName] = origAsm;
                return origAsm;
            }

            if (string.Equals(simpleName, "0Harmony", StringComparison.OrdinalIgnoreCase))
            {
                var asm = typeof(PluginLoader).Assembly;
                using var stream = asm.GetManifestResourceStream("0Harmony.dll");

                if (stream != null)
                {
                    Logger.Info("Loaded 0Harmony from embedded resource.");
                    var harmonyAsm = context.LoadFromStream(stream);
                    resolvedAssemblyCache[simpleName] = harmonyAsm;
                    return harmonyAsm;
                }

                string availableResources = string.Join(", ", asm.GetManifestResourceNames());
                Logger.Warning($"0Harmony embedded resource not found! Available resources: [{availableResources}]");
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
                            resolvedAssemblyCache[simpleName] = loaded;
                            Logger.Info($"Resolved {simpleName} -> {candidate}");
                            return loaded;
                        }
                        catch (Exception ex)
                        {
                            Logger.Info($"Failed resolving {candidate}: {ex.Message}");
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

        private static (Type type, object? instance)? InvokePluginAwake(Assembly pluginAsm)
        {
            foreach (var typeInfo in pluginAsm.DefinedTypes)
            {
                try
                {
                    var type = typeInfo.AsType();
                    var pluginAttr = type.GetCustomAttribute<XSOverlayPluginAttribute>();
                    if (pluginAttr != null)
                    {
                        Logger.Info($"Found plugin: {pluginAttr.Name} v{pluginAttr.Version} ({pluginAttr.Guid}) on type {type.FullName}");

                        if (TryInvokeAwakeOnType(type, pluginAttr.Guid, out object? instance))
                            return (type, instance);
                    }
                }
                catch (Exception ex)
                {
                    Logger.Info($"Type inspection exception in {pluginAsm.GetName().Name}: {ex.Message}");
                }
            }

            Logger.Info($"No [XSOverlayPlugin] decorated class with Awake() executed for {pluginAsm.GetName().Name}.");
            return null;
        }

        private static bool TryInvokeAwakeOnType(Type type, string guid, out object? instance)
        {
            instance = null;
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
            foreach (var method in type.GetMethods(flags))
            {
                if (method.Name == "Awake" && method.GetParameters().Length == 0)
                {
                    Logger.Info($"Found Awake() in {type.FullName}, invoking...");
                    try
                    {
                        instance = method.IsStatic ? null : Activator.CreateInstance(type);
                        if (instance != null)
                            PluginManager.RegisterInstance(guid, instance);
                        method.Invoke(instance, null);
                        Logger.Info($"Plugin entry {type.FullName}.Awake() executed successfully!");
                        return true;
                    }
                    catch (TargetInvocationException tie)
                    {
                        Exception realEx = tie.InnerException ?? tie;
                        Logger.Info($"Exception invoking {type.FullName}.Awake(): {realEx}");
                        return false;
                    }
                    catch (Exception ex)
                    {
                        Logger.Info($"Exception invoking {type.FullName}.Awake(): {ex}");
                        return false;
                    }
                }
            }
            return false;
        }

        private static bool InvokeMethodOnType(Type type, object? instance, string methodName)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
            foreach (var method in type.GetMethods(flags))
            {
                if (method.Name == methodName && method.GetParameters().Length == 0)
                {
                    Logger.Info($"Found {methodName}() in {type.FullName}, invoking...");
                    try
                    {
                        object? targetInstance = method.IsStatic ? null : instance;
                        method.Invoke(targetInstance, null);
                        Logger.Info($"Plugin entry {type.FullName}.{methodName}() executed successfully!");
                        return true;
                    }
                    catch (TargetInvocationException tie)
                    {
                        Exception realEx = tie.InnerException ?? tie;
                        Logger.Info($"Exception invoking {type.FullName}.{methodName}(): {realEx}");
                        return false;
                    }
                    catch (Exception ex)
                    {
                        Logger.Info($"Exception invoking {type.FullName}.{methodName}(): {ex}");
                        return false;
                    }
                }
            }
            return false;
        }

        private static int RunOriginalApp(Assembly? origAsm, string[] args)
        {
            if (origAsm == null)
            {
                Logger.Error("Original assembly not loaded.");
                return 1;
            }

            try
            {
                MethodInfo? entryPoint = origAsm.EntryPoint ?? origAsm.GetType("XSOverlay.App.Program", throwOnError: false)?.GetMethod("Main", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);

                if (entryPoint == null)
                {
                    Logger.Error("Original entry point not found!");
                    return 1;
                }

                Logger.Info($"Invoking original entry point {entryPoint.DeclaringType?.FullName}.{entryPoint.Name}...");
                object?[]? invokeArgs = entryPoint.GetParameters().Length == 0 ? null : [args];
                object? result = entryPoint.Invoke(null, invokeArgs);
                return result is int exitCode ? exitCode : 0;
            }
            catch (TargetInvocationException tie) when (tie.InnerException != null)
            {
                Logger.Info($"Original app threw exception: {tie.InnerException}");
                ExceptionDispatchInfo.Capture(tie.InnerException).Throw();
                return 1;
            }
            catch (Exception ex)
            {
                Logger.Info($"Chain-load Exception: {ex}");
                return 1;
            }
        }
    }
}
