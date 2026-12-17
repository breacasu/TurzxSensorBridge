using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using LibreHwAccess;

namespace TurzxSensorBridge.Shared
{
    /// <summary>
    /// Local HTTP API provider for a Shelly Plug S Gen3 (Gen2/Gen3 RPC).
    /// Reads Switch.GetStatus?id=0 and exposes the current wall power in watts.
    /// </summary>
    public sealed class ShellyProvider : IDisposable
    {
        public const string DeviceName = "Shelly Plug S Gen3";
        public const string WallPowerLabel = "Wall Power";
        public const string WallPowerReadingType = "Power";

        private readonly HttpClient _http;
        private readonly object _sync = new object();

        public string LastError { get; private set; } = string.Empty;

        public ShellyProvider()
        {
            var handler = new HttpClientHandler
            {
                UseProxy = false,
                AllowAutoRedirect = true
            };
            _http = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromMilliseconds(700)
            };
            _http.DefaultRequestHeaders.Connection.Add("keep-alive");
        }

        public List<LibreSensorReading> ReadSensors(ShellyConfig config)
        {
            var result = new List<LibreSensorReading>();
            if (config == null || !config.Enabled || string.IsNullOrWhiteSpace(config.Host))
                return result;

            string? baseUrl = NormalizeBaseUrl(config.Host);
            if (baseUrl == null)
            {
                LastError = "Invalid Shelly host";
                return result;
            }

            try
            {
                string url = baseUrl + "/rpc/Switch.GetStatus?id=0";
                string json;
                lock (_sync)
                {
                    json = _http.GetStringAsync(url).GetAwaiter().GetResult();
                }

                double? power = ExtractNumber(json, "apower");
                if (!power.HasValue)
                {
                    LastError = "Response missing apower";
                    return result;
                }

                LastError = string.Empty;
                result.Add(new LibreSensorReading
                {
                    DeviceName = DeviceName,
                    LabelOrig = WallPowerLabel,
                    LabelUser = WallPowerLabel,
                    Value = power.Value,
                    Unit = "W",
                    ReadingType = WallPowerReadingType
                });
            }
            catch (Exception ex)
            {
                LastError = ex.GetBaseException().Message;
            }

            return result;
        }

        private static string? NormalizeBaseUrl(string host)
        {
            string value = (host ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(value))
                return null;

            if (!value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                value = "http://" + value;
            }

            if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
                string.IsNullOrWhiteSpace(uri.Host))
            {
                return null;
            }

            return uri.GetLeftPart(UriPartial.Authority);
        }

        private static double? ExtractNumber(string json, string key)
        {
            int keyIdx = json.IndexOf($"\"{key}\"", StringComparison.OrdinalIgnoreCase);
            if (keyIdx < 0) return null;

            int colonIdx = json.IndexOf(':', keyIdx + key.Length + 2);
            if (colonIdx < 0) return null;

            int valStart = colonIdx + 1;
            while (valStart < json.Length && char.IsWhiteSpace(json[valStart])) valStart++;
            if (valStart >= json.Length) return null;

            int valEnd = valStart;
            while (valEnd < json.Length &&
                   (char.IsDigit(json[valEnd]) || json[valEnd] == '.' || json[valEnd] == '-' ||
                    json[valEnd] == '+' || json[valEnd] == 'e' || json[valEnd] == 'E'))
            {
                valEnd++;
            }

            if (valEnd <= valStart) return null;
            string number = json.Substring(valStart, valEnd - valStart);
            if (double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
                return value;
            return null;
        }

        public void Dispose()
        {
            _http.Dispose();
        }
    }
}
