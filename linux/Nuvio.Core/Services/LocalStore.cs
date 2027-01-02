using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Newtonsoft.Json;

namespace Nuvio.Core.Services
{
    /// <summary>
    /// Small persistent key/value store backed by JSON in the config directory.
    /// Exposes an ApplicationData-like Values view so the ported account service
    /// needs minimal changes.
    /// </summary>
    public static class LocalStore
    {
        private sealed class StoredValue
        {
            public string Kind { get; set; }
            public string Value { get; set; }
        }

        private static readonly object Lock = new object();
        private static Dictionary<string, StoredValue> _values;

        private static string FilePath => Path.Combine(AppPaths.ConfigDir, "local_settings.json");

        private static void EnsureLoaded()
        {
            if (_values != null) return;
            try
            {
                if (File.Exists(FilePath))
                {
                    string json = File.ReadAllText(FilePath);
                    _values = JsonConvert.DeserializeObject<Dictionary<string, StoredValue>>(json)
                        ?? new Dictionary<string, StoredValue>();
                }
                else
                {
                    _values = new Dictionary<string, StoredValue>();
                }
            }
            catch
            {
                _values = new Dictionary<string, StoredValue>();
            }
        }

        private static void Save()
        {
            try
            {
                AppPaths.EnsureCreated();
                string json = JsonConvert.SerializeObject(_values, Formatting.None);
                string temp = FilePath + ".tmp";
                File.WriteAllText(temp, json);
                SecureFiles.EnsurePrivateFile(temp);
                File.Move(temp, FilePath, overwrite: true);
            }
            catch
            {
            }
        }

        public static object Get(string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            lock (Lock)
            {
                EnsureLoaded();
                if (!_values.TryGetValue(key, out var stored) || stored == null) return null;
                switch (stored.Kind)
                {
                    case "long":
                        return long.TryParse(stored.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l) ? (object)l : null;
                    case "int":
                        return int.TryParse(stored.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? (object)i : null;
                    case "bool":
                        return bool.TryParse(stored.Value, out var b) ? (object)b : null;
                    default:
                        return stored.Value;
                }
            }
        }

        public static void Set(string key, object value)
        {
            if (string.IsNullOrEmpty(key)) return;
            lock (Lock)
            {
                EnsureLoaded();
                if (value == null)
                {
                    _values.Remove(key);
                    Save();
                    return;
                }

                var stored = new StoredValue();
                if (value is long l) { stored.Kind = "long"; stored.Value = l.ToString(CultureInfo.InvariantCulture); }
                else if (value is int i) { stored.Kind = "int"; stored.Value = i.ToString(CultureInfo.InvariantCulture); }
                else if (value is bool b) { stored.Kind = "bool"; stored.Value = b ? "true" : "false"; }
                else { stored.Kind = "string"; stored.Value = value.ToString(); }
                _values[key] = stored;
                Save();
            }
        }

        public static void SetMany(System.Collections.Generic.IDictionary<string, object> values)
        {
            if (values == null || values.Count == 0) return;
            lock (Lock)
            {
                EnsureLoaded();
                foreach (var kv in values)
                {
                    if (string.IsNullOrEmpty(kv.Key)) continue;
                    if (kv.Value == null) { _values.Remove(kv.Key); continue; }
                    var stored = new StoredValue();
                    if (kv.Value is long l) { stored.Kind = "long"; stored.Value = l.ToString(CultureInfo.InvariantCulture); }
                    else if (kv.Value is int i) { stored.Kind = "int"; stored.Value = i.ToString(CultureInfo.InvariantCulture); }
                    else if (kv.Value is bool b) { stored.Kind = "bool"; stored.Value = b ? "true" : "false"; }
                    else { stored.Kind = "string"; stored.Value = kv.Value.ToString(); }
                    _values[kv.Key] = stored;
                }
                Save();
            }
        }

        public static void RemoveMany(IEnumerable<string> keys)
        {
            if (keys == null) return;
            lock (Lock)
            {
                EnsureLoaded();
                bool changed = false;
                foreach (var key in keys)
                {
                    if (!string.IsNullOrEmpty(key) && _values.Remove(key)) changed = true;
                }
                if (changed) Save();
            }
        }

        public static void Remove(string key)
        {
            if (string.IsNullOrEmpty(key)) return;
            lock (Lock)
            {
                EnsureLoaded();
                if (_values.Remove(key)) Save();
            }
        }

        public static int GetInt(string key, int fallback = 0)
        {
            var value = Get(key);
            if (value is int i) return i;
            if (value is long l) return (int)l;
            if (value is string s && int.TryParse(s, out var parsed)) return parsed;
            return fallback;
        }

        public static string GetString(string key, string fallback = null)
        {
            return Get(key) as string ?? fallback;
        }

        public static string SettingsFilePath(string fileName) => Path.Combine(AppPaths.ConfigDir, fileName);
    }

    /// <summary>ApplicationDataContainer.Values-compatible facade.</summary>
    public sealed class LocalValueSet
    {
        public object this[string key]
        {
            get => LocalStore.Get(key);
            set => LocalStore.Set(key, value);
        }

        public bool ContainsKey(string key) => LocalStore.Get(key) != null;
        public void Remove(string key) => LocalStore.Remove(key);
    }

    public static class LocalSettings
    {
        private static readonly LocalValueSet _values = new LocalValueSet();
        public static LocalValueSet Values => _values;
    }
}
