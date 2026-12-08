using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Wavelit.Core.Desktop;

/// <summary>Current conditions for the weather widget. Temperatures in °C (the page converts to °F).</summary>
public sealed record WeatherNow(double Temperature, string Symbol, double High, double Low, string Place, DateTimeOffset Updated);

/// <summary>
/// Weather for the desktop widget, with no key or account:
/// <list type="bullet">
/// <item>Forecasts: MET Norway Locationforecast 2.0 "compact" (CC BY 4.0; commercial use allowed; identifying
/// User-Agent required; at most one request per place every 30 minutes here, well inside their terms).</item>
/// <item>City search: OpenStreetMap Nominatim (one search per user action, identifying User-Agent, attribution).</item>
/// </list>
/// Only the place the user picked is ever sent, rounded to 2 decimals (~1 km).
/// </summary>
public sealed class WeatherClient(IHttpClientFactory http, ILogger<WeatherClient> logger)
{
    public const string HttpClientName = "weather";
    public static readonly TimeSpan RefreshEvery = TimeSpan.FromMinutes(30);
    public const string Attribution = "Weather data from MET Norway (CC BY 4.0). City search © OpenStreetMap contributors.";

    public async Task<IReadOnlyList<WeatherPlace>> SearchAsync(string query, CancellationToken ct)
    {
        query = query.Trim();
        if (query.Length is < 2 or > 100) return [];
        string url = "https://nominatim.openstreetmap.org/search?format=jsonv2&limit=6&featureType=settlement&q=" + Uri.EscapeDataString(query);
        try
        {
            using var doc = JsonDocument.Parse(await http.CreateClient(HttpClientName).GetStringAsync(url, ct).ConfigureAwait(false));
            return ParsePlaces(doc.RootElement);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning("City search failed: {Error}", ex.Message);
            return [];
        }
    }

    public async Task<WeatherNow?> ForecastAsync(WeatherPlace place, CancellationToken ct)
    {
        var p = place.Rounded();
        string url = string.Create(CultureInfo.InvariantCulture,
            $"https://api.met.no/weatherapi/locationforecast/2.0/compact?lat={p.Latitude:0.##}&lon={p.Longitude:0.##}");
        try
        {
            using var doc = JsonDocument.Parse(await http.CreateClient(HttpClientName).GetStringAsync(url, ct).ConfigureAwait(false));
            return ParseForecast(doc.RootElement, p.Name, DateTimeOffset.UtcNow);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning("Weather update failed: {Error}", ex.Message);
            return null;
        }
    }

    /// <summary>Nominatim results → places ("Calgary, Alberta, Canada" shortened to its first and last parts).</summary>
    internal static IReadOnlyList<WeatherPlace> ParsePlaces(JsonElement root)
    {
        var list = new List<WeatherPlace>();
        if (root.ValueKind != JsonValueKind.Array) return list;
        foreach (var r in root.EnumerateArray())
        {
            if (!double.TryParse(r.TryGetProperty("lat", out var la) ? la.GetString() : null, NumberStyles.Float, CultureInfo.InvariantCulture, out double lat)
                || !double.TryParse(r.TryGetProperty("lon", out var lo) ? lo.GetString() : null, NumberStyles.Float, CultureInfo.InvariantCulture, out double lon))
                continue;
            string display = r.TryGetProperty("display_name", out var d) ? d.GetString() ?? "" : "";
            var parts = display.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            string name = parts.Length switch { 0 => "", 1 => parts[0], 2 => $"{parts[0]}, {parts[1]}", _ => $"{parts[0]}, {parts[^2]}, {parts[^1]}" };
            var place = new WeatherPlace(name, lat, lon);
            if (place.IsValid && !list.Any(x => x.Name == place.Name)) list.Add(place.Rounded());
        }
        return list;
    }

    /// <summary>MET Norway compact forecast → now, with the high and low over the next 24 hours.</summary>
    internal static WeatherNow? ParseForecast(JsonElement root, string place, DateTimeOffset now)
    {
        if (!root.TryGetProperty("properties", out var props) || !props.TryGetProperty("timeseries", out var series)) return null;
        double? current = null;
        string symbol = "";
        double hi = double.MinValue, lo = double.MaxValue;
        foreach (var step in series.EnumerateArray())
        {
            if (!step.TryGetProperty("time", out var t) || !DateTimeOffset.TryParse(t.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time)) continue;
            if (time < now.AddHours(-1)) continue;
            if (time > now.AddHours(24)) break;
            if (!step.TryGetProperty("data", out var data) || !data.TryGetProperty("instant", out var inst)
                || !inst.TryGetProperty("details", out var det) || !det.TryGetProperty("air_temperature", out var at) || !at.TryGetDouble(out double temp))
                continue;
            hi = Math.Max(hi, temp);
            lo = Math.Min(lo, temp);
            if (current is null)
            {
                current = temp;
                foreach (var key in new[] { "next_1_hours", "next_6_hours", "next_12_hours" })
                    if (data.TryGetProperty(key, out var next) && next.TryGetProperty("summary", out var sum) && sum.TryGetProperty("symbol_code", out var sc))
                    {
                        symbol = sc.GetString() ?? "";
                        break;
                    }
            }
        }
        if (current is null) return null;
        return new WeatherNow(Math.Round(current.Value, 1), symbol, Math.Round(hi, 1), Math.Round(lo, 1), place, now);
    }
}
