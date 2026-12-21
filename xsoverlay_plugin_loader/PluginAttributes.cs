using System;
using System.Collections.Concurrent;
using System.Reflection;

namespace xsoverlay_plugin_loader
{
    /// <summary>
    /// Identifies an XSOverlay plugin class with its GUID, Name, and Version metadata.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
    public sealed class XSOverlayPluginAttribute(string guid, string name, string version) : Attribute
    {
        public string Guid { get; } = guid;
        public string Name { get; } = name;
        public string Version { get; } = version;
    }

    /// <summary>
    /// Declares a dependency on another XSOverlay plugin by GUID.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, Inherited = true, AllowMultiple = true)]
    public sealed class XSOverlayDependencyAttribute(string dependencyGuid, bool optional = false) : Attribute
    {
        public string DependencyGuid { get; } = dependencyGuid;
        public bool Optional { get; } = optional;
    }

    /// <summary>
    /// Centralized metadata tracking and resolution service across loaded assemblies.
    /// </summary>
    public static class PluginContext
    {
        private static string pluginName = PluginLoaderInfo.PLUGIN_NAME;
        private static string pluginVersion = PluginLoaderInfo.PLUGIN_VERSION;
        private static string pluginGuid = PluginLoaderInfo.PLUGIN_GUID;

        public static string PluginName
        {
            get => pluginName;
            set => pluginName = string.IsNullOrEmpty(value) ? "Plugin" : value;
        }

        public static string PluginVersion
        {
            get => pluginVersion;
            set => pluginVersion = string.IsNullOrEmpty(value) ? "1.0.0" : value;
        }

        public static string PluginGuid
        {
            get => pluginGuid;
            set => pluginGuid = string.IsNullOrEmpty(value) ? "plugin" : value;
        }

        private static readonly ConcurrentDictionary<Assembly, (string guid, string name, string version)> assemblyPluginInfoCache = new();

        public static (string guid, string name, string version) GetPluginInfoForAssembly(Assembly? assembly)
        {
            if (assembly == null)
                return (PluginGuid, PluginName, PluginVersion);

            if (assemblyPluginInfoCache.TryGetValue(assembly, out var cached))
                return cached;

            string guid = PluginGuid;
            string name = PluginName;
            string version = PluginVersion;

            try
            {
                foreach (var type in assembly.GetTypes())
                {
                    var attr = type.GetCustomAttribute<XSOverlayPluginAttribute>();
                    if (attr != null)
                    {
                        guid = attr.Guid;
                        name = attr.Name;
                        version = attr.Version;
                        break;
                    }
                }
            }
            catch
            {
                // Fallback if type loading throws
            }

            var info = (guid, name, version);
            assemblyPluginInfoCache[assembly] = info;
            return info;
        }

        public static (string guid, string name, string version) GetCallingPluginInfo()
        {
            Assembly? targetAssembly = null;
            var frames = new System.Diagnostics.StackTrace(2, false).GetFrames();
            if (frames != null)
            {
                foreach (var frame in frames)
                {
                    var method = frame.GetMethod();
                    var asm = method?.DeclaringType?.Assembly;
                    if (asm != null && asm != typeof(PluginContext).Assembly && asm != typeof(Logger).Assembly && asm != typeof(ConfigFile).Assembly)
                    {
                        targetAssembly = asm;
                        break;
                    }
                }
            }

            if (targetAssembly == null)
            {
                targetAssembly = Assembly.GetCallingAssembly();
            }

            return GetPluginInfoForAssembly(targetAssembly);
        }
    }
}
