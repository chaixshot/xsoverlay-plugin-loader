using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;

namespace xsoverlay_plugin_loader
{
    public static class PluginManager
    {
        private static readonly ConcurrentDictionary<string, object> instancesByGuid = new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<Type, object> instancesByType = new();

        /// <summary>
        /// Registers a plugin instance by its GUID and Type.
        /// </summary>
        public static void RegisterInstance(string guid, object instance)
        {
            if (instance == null) return;
            instancesByGuid[guid] = instance;
            instancesByType[instance.GetType()] = instance;
        }

        /// <summary>
        /// Gets a plugin instance by its GUID.
        /// </summary>
        public static bool TryGetPlugin(string guid, out object? instance)
        {
            return instancesByGuid.TryGetValue(guid, out instance);
        }

        /// <summary>
        /// Gets a plugin instance by its Type.
        /// </summary>
        public static bool TryGetPlugin<T>(out T? instance) where T : class
        {
            if (instancesByType.TryGetValue(typeof(T), out object? obj) && obj is T typed)
            {
                instance = typed;
                return true;
            }
            instance = null;
            return false;
        }

        /// <summary>
        /// Retrieves a property, field, or ConfigEntry value from a target plugin instance by its GUID.
        /// </summary>
        public static bool TryGetProperty<T>(string pluginGuid, string memberName, out T? value)
        {
            value = default;
            return TryGetPlugin(pluginGuid, out object? plugin) && plugin != null && TryGetProperty(plugin, memberName, out value);
        }

        /// <summary>
        /// Retrieves a property, field, or ConfigEntry value from a specified target object or Type (e.g. XConfig class).
        /// Automatically unwraps ConfigEntry&lt;T&gt; values.
        /// </summary>
        public static bool TryGetProperty<T>(object? target, string memberName, out T? value)
        {
            value = default;
            if (target == null || string.IsNullOrEmpty(memberName))
                return false;

            Type type = target as Type ?? target.GetType();
            object? instance = target is Type ? null : target;

            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

            PropertyInfo? prop = type.GetProperty(memberName, flags);
            if (prop != null)
            {
                object? raw = prop.GetValue(instance);
                return TryUnwrapValue(raw, out value);
            }

            FieldInfo? field = type.GetField(memberName, flags);
            if (field != null)
            {
                object? raw = field.GetValue(instance);
                return TryUnwrapValue(raw, out value);
            }

            return false;
        }

        /// <summary>
        /// Gets a property, field, or ConfigEntry value from a plugin GUID, returning a default value if not found.
        /// </summary>
        public static T GetProperty<T>(string pluginGuid, string memberName, T defaultValue = default!)
        {
            return TryGetProperty<T>(pluginGuid, memberName, out T? val) && val != null ? val : defaultValue;
        }

        /// <summary>
        /// Gets a property, field, or ConfigEntry value from a specified target object or Type, returning a default value if not found.
        /// </summary>
        public static T GetProperty<T>(object target, string memberName, T defaultValue = default!)
        {
            return TryGetProperty<T>(target, memberName, out T? val) && val != null ? val : defaultValue;
        }

        /// <summary>
        /// Unwraps ConfigEntry&lt;T&gt; or converts raw reflection values to type T.
        /// </summary>
        private static bool TryUnwrapValue<T>(object? raw, out T? value)
        {
            value = default;
            if (raw == null) return false;

            if (raw is T typed)
            {
                value = typed;
                return true;
            }

            // Check if raw object is a ConfigEntry<T> or has a "Value" property
            PropertyInfo? valProp = raw.GetType().GetProperty("Value", BindingFlags.Public | BindingFlags.Instance);
            if (valProp != null)
            {
                object? innerRaw = valProp.GetValue(raw);
                if (innerRaw is T innerTyped)
                {
                    value = innerTyped;
                    return true;
                }
                if (innerRaw != null)
                {
                    try
                    {
                        value = (T)Convert.ChangeType(innerRaw, typeof(T), CultureInfo.InvariantCulture);
                        return true;
                    }
                    catch { }
                }
            }

            try
            {
                value = (T)Convert.ChangeType(raw, typeof(T), CultureInfo.InvariantCulture);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
