using System;
using System.IO;
using System.Text;

namespace TurzxSensorBridge.Shared
{
    public sealed class ShellyConfig
    {
        public bool Enabled { get; set; }
        public string Host { get; set; } = string.Empty;

        public static string DefaultConfigDir => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "TurzxSensorBridge");

        public static string DefaultConfigPath => Path.Combine(DefaultConfigDir, "shelly.json");

        public ShellyConfig Clone()
        {
            return new ShellyConfig
            {
                Enabled = Enabled,
                Host = Host ?? string.Empty
            };
        }

        public static ShellyConfig Load(string path)
        {
            var cfg = new ShellyConfig();
            try
            {
                if (!File.Exists(path))
                    return cfg;

                string json = File.ReadAllText(path, Encoding.UTF8);
                string enabled = ExtractBool(json, "enabled");
                if (!string.IsNullOrEmpty(enabled))
                    cfg.Enabled = string.Equals(enabled, "true", StringComparison.OrdinalIgnoreCase);

                string host = ExtractString(json, "host");
                if (!string.IsNullOrEmpty(host))
                    cfg.Host = host.Trim();
            }
            catch
            {
                // Ignore malformed config; SensorConfig will show an empty host.
            }
            return cfg;
        }

        public void Save(string path)
        {
            string dir = Path.GetDirectoryName(path) ?? DefaultConfigDir;
            Directory.CreateDirectory(dir);
            string json =
                "{\n" +
                "  \"enabled\": " + (Enabled ? "true" : "false") + ",\n" +
                "  \"host\": \"" + Escape(Host ?? string.Empty) + "\"\n" +
                "}\n";
            File.WriteAllText(path, json, new UTF8Encoding(false));
        }

        private static string Escape(string value)
        {
            return value
                .Replace("\\", "\\\\")
                .Replace("\"", "\\\"")
                .Replace("\r", "\\r")
                .Replace("\n", "\\n")
                .Replace("\t", "\\t");
        }

        private static string ExtractBool(string json, string key)
        {
            int keyIdx = json.IndexOf($"\"{key}\"", StringComparison.OrdinalIgnoreCase);
            if (keyIdx < 0) return string.Empty;

            int colonIdx = json.IndexOf(':', keyIdx + key.Length + 2);
            if (colonIdx < 0) return string.Empty;

            int pos = colonIdx + 1;
            while (pos < json.Length && char.IsWhiteSpace(json[pos])) pos++;
            if (pos + 4 <= json.Length && string.Compare(json, pos, "true", 0, 4, StringComparison.OrdinalIgnoreCase) == 0)
                return "true";
            if (pos + 5 <= json.Length && string.Compare(json, pos, "false", 0, 5, StringComparison.OrdinalIgnoreCase) == 0)
                return "false";
            return string.Empty;
        }

        private static string ExtractString(string json, string key)
        {
            int keyIdx = json.IndexOf($"\"{key}\"", StringComparison.OrdinalIgnoreCase);
            if (keyIdx < 0) return string.Empty;

            int colonIdx = json.IndexOf(':', keyIdx + key.Length + 2);
            if (colonIdx < 0) return string.Empty;

            int quote = json.IndexOf('"', colonIdx + 1);
            if (quote < 0) return string.Empty;

            var sb = new StringBuilder();
            for (int i = quote + 1; i < json.Length; i++)
            {
                char c = json[i];
                if (c == '"')
                    return sb.ToString();
                if (c == '\\' && i + 1 < json.Length)
                {
                    char next = json[++i];
                    switch (next)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'r': sb.Append('\r'); break;
                        case 'n': sb.Append('\n'); break;
                        case 't': sb.Append('\t'); break;
                        default: sb.Append(next); break;
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }
            return string.Empty;
        }
    }
}
