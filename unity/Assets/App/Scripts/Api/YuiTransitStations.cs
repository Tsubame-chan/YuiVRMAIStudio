using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace YuiPhysicalAI.Api
{
    /// <summary>Resolves one rail station without losing the identifiers of its individual lines.</summary>
    public static class YuiTransitStations
    {
        private const int MaxCandidates = 30;
        private const double MaxSeparationMetres = 400;
        private static readonly Regex StationId = new Regex(
            @"\A[A-Za-z0-9][A-Za-z0-9._-]*:[\p{L}0-9_][\p{L}0-9_.:-]*\z", RegexOptions.CultureInvariant);

        public static string[] Resolve(string json, string stationName)
        {
            if (string.IsNullOrWhiteSpace(stationName) || stationName.Length > 80 ||
                string.IsNullOrEmpty(json) || json.Length > 128 * 1024)
                return Array.Empty<string>();

            string name = stationName.Trim();
            if (name.EndsWith("駅", StringComparison.Ordinal))
                name = name.Substring(0, name.Length - 1).TrimEnd();
            if (name.Length == 0) return Array.Empty<string>();

            try
            {
                var settings = new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error };
                var stations = JObject.Parse(json, settings)["stations"] as JArray;
                if (stations == null || stations.Count > MaxCandidates) return Array.Empty<string>();

                var exact = new List<JObject>();
                var suffixed = new List<JObject>();
                foreach (JToken token in stations)
                {
                    if (!(token is JObject row) || (string)row["kind"] != "station") continue;
                    string label = (string)row["name"];
                    if (label == name) exact.Add(row);
                    else if (label == name + "駅") suffixed.Add(row);
                }

                var ids = new List<string>();
                var points = new List<(double lat, double lon)>();
                foreach (var row in exact.Count > 0 ? exact : suffixed)
                {
                    string id = (string)row["id"];
                    if (string.IsNullOrEmpty(id) || id.Length > 256 || !StationId.IsMatch(id) ||
                        id.StartsWith("geo:", StringComparison.OrdinalIgnoreCase) ||
                        (row["feedId"] != null && (string)row["feedId"] != id.Substring(0, id.IndexOf(':'))) ||
                        !Coordinate(row["lat"], 20, 46, out double lat) ||
                        !Coordinate(row["lon"], 122, 154, out double lon))
                        return Array.Empty<string>();

                    // Compare every pair. A chain of nearby namesakes is not a single station.
                    foreach (var point in points)
                    {
                        double north = (lat - point.lat) * 111195;
                        double east = (lon - point.lon) * 111195 * Math.Cos((lat + point.lat) * Math.PI / 360);
                        if (north * north + east * east > MaxSeparationMetres * MaxSeparationMetres)
                            return Array.Empty<string>();
                    }
                    points.Add((lat, lon));
                    if (!ids.Contains(id)) ids.Add(id);
                }
                return ids.ToArray();
            }
            catch (JsonException) { return Array.Empty<string>(); }
            catch (ArgumentException) { return Array.Empty<string>(); }
            catch (OverflowException) { return Array.Empty<string>(); }
        }

        private static bool Coordinate(JToken value, double min, double max, out double result)
        {
            result = 0;
            if (value == null || (value.Type != JTokenType.Integer && value.Type != JTokenType.Float))
                return false;
            result = (double)value;
            return result >= min && result <= max;
        }
    }
}
