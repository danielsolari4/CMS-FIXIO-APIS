using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Rino.Dtos;
using Rino.Dtos.Configuration;
using Rino.Utils.Logging;

namespace Rino.Managers
{
    public interface ITrendsManager
    {
        /// <summary>Búsquedas en tendencia de Google para un país (código de 2 letras). Usa caché y no lanza si Google falla.</summary>
        Task<TrendsDto> GetTrending(string geo);
    }

    /// <summary>
    /// Dos fuentes:
    ///  1. Lista completa (SerpApi, "Trending Now"): con volumen, % de subida, estado y categoría. Es de pago por consulta,
    ///     así que se consulta solo en horarios fijos (TrendsSettings.RefreshHours), se guarda en disco y tiene topes diarios/mensuales.
    ///  2. Respaldo gratuito: el RSS público de Google Trends, que solo entrega 10 y no es API oficial. También aporta las noticias
    ///     asociadas, que SerpApi no incluye sin otra consulta.
    /// Si no hay clave, o se agotan los topes, o falla SerpApi, se sigue mostrando lo último guardado y, en su defecto, el RSS.
    /// </summary>
    public class TrendsManager : ITrendsManager
    {
        private static readonly TimeSpan RssFresh = TimeSpan.FromMinutes(15);
        private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromMinutes(30);
        private static readonly XNamespace Ht = "https://trends.google.com/trending/rss";
        private static readonly Regex GeoCode = new Regex("^[A-Z]{2}$", RegexOptions.Compiled);
        private static readonly HttpClient Http = CreateClient(10);
        private static readonly HttpClient SerpHttp = CreateClient(30);

        private static readonly ConcurrentDictionary<string, RssEntry> RssCache = new ConcurrentDictionary<string, RssEntry>();
        private static readonly ConcurrentDictionary<string, SemaphoreSlim> Locks = new ConcurrentDictionary<string, SemaphoreSlim>();
        private static readonly ConcurrentDictionary<string, SerpState> SerpCache = new ConcurrentDictionary<string, SerpState>();

        private readonly TrendsSettings _cfg;

        public TrendsManager(AppSettings appSettings)
        {
            _cfg = appSettings?.Trends ?? new TrendsSettings();
        }

        // ------------------------------------------------------------------ estado

        private class RssEntry
        {
            public TrendsDto Data;
            public DateTime NextTryUtc;
            public bool LastFailed;
        }

        /// <summary>Lo que se guarda en disco: última lista buena y contadores, para que reiniciar la API no gaste consultas.</summary>
        private class SerpState
        {
            public DateTime? FetchedAtUtc { get; set; }
            public List<TrendItemDto> Items { get; set; } = new List<TrendItemDto>();
            public string DayKey { get; set; }
            public int DayCount { get; set; }
            public string MonthKey { get; set; }
            public int MonthCount { get; set; }
            public DateTime? NextTryUtc { get; set; }
            public bool LastFailed { get; set; }
        }

        private static HttpClient CreateClient(int seconds)
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(seconds) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (compatible; RinoCMS)");
            return client;
        }

        // ------------------------------------------------------------------ entrada

        public async Task<TrendsDto> GetTrending(string geo)
        {
            geo = (geo ?? "CR").Trim().ToUpperInvariant();
            if (!GeoCode.IsMatch(geo)) geo = "CR";

            var rss = await GetRss(geo);
            var serp = string.IsNullOrWhiteSpace(_cfg.SerpApiKey) ? null : await GetSerp(geo);
            return Compose(geo, serp, rss);
        }

        private TrendsDto Compose(string geo, SerpState serp, TrendsDto rss)
        {
            var next = string.IsNullOrWhiteSpace(_cfg.SerpApiKey) ? (DateTime?)null : NextSlotUtc(DateTime.UtcNow);

            if (serp != null && serp.Items.Count > 0)
            {
                // Las noticias salen del RSS cuando el título coincide (no cuesta consultas).
                var news = rss.Items.GroupBy(i => Normalize(i.Title)).ToDictionary(g => g.Key, g => g.First().News);
                var items = serp.Items.Select(i => new TrendItemDto
                {
                    Title = i.Title, Traffic = i.Traffic, TrafficValue = i.TrafficValue, IncreasePercent = i.IncreasePercent,
                    Active = i.Active, PublishedAt = i.PublishedAt, EndedAt = i.EndedAt, Category = i.Category, Url = i.Url,
                    News = news.TryGetValue(Normalize(i.Title), out var n) ? n : new List<TrendNewsDto>(),
                }).ToList();

                return new TrendsDto
                {
                    Geo = geo, Source = "serpapi", Items = items, FetchedAt = serp.FetchedAtUtc ?? DateTime.UtcNow,
                    NextRefreshAt = next, Stale = serp.LastFailed,
                };
            }

            return new TrendsDto
            {
                Geo = geo, Source = "rss", Items = rss.Items, FetchedAt = rss.FetchedAt, NextRefreshAt = next, Stale = rss.Stale,
            };
        }

        private static string Normalize(string title) => (title ?? "").Trim().ToLowerInvariant();

        private static string ExploreUrl(string query, string geo) =>
            $"https://trends.google.com/trends/explore?q={Uri.EscapeDataString(query)}&geo={geo}&date=now%201-d&hl=es";

        // ------------------------------------------------------------------ horarios

        /// <summary>Horas locales de actualización ("6,10,14,18,22"), ordenadas. Valores inválidos se ignoran.</summary>
        internal static List<int> ParseHours(string value)
        {
            var hours = (value ?? "").Split(',', ';', ' ')
                .Select(s => int.TryParse(s, out var h) ? h : -1)
                .Where(h => h >= 0 && h <= 23)
                .Distinct().OrderBy(h => h).ToList();
            return hours.Count > 0 ? hours : new List<int> { 6, 10, 14, 18, 22 };
        }

        /// <summary>Último horario programado que ya pasó (UTC).</summary>
        internal static DateTime LatestSlotUtc(DateTime nowUtc, IList<int> hours, int utcOffsetHours)
        {
            var offset = TimeSpan.FromHours(utcOffsetHours);
            var local = nowUtc + offset;
            var best = DateTime.MinValue;
            foreach (var day in new[] { local.Date, local.Date.AddDays(-1) })
                foreach (var h in hours)
                {
                    var slot = day.AddHours(h);
                    if (slot <= local && slot > best) best = slot;
                }
            return DateTime.SpecifyKind(best - offset, DateTimeKind.Utc);
        }

        /// <summary>Próximo horario programado (UTC).</summary>
        internal static DateTime NextSlotUtc(DateTime nowUtc, IList<int> hours, int utcOffsetHours)
        {
            var offset = TimeSpan.FromHours(utcOffsetHours);
            var local = nowUtc + offset;
            var best = DateTime.MaxValue;
            foreach (var day in new[] { local.Date, local.Date.AddDays(1) })
                foreach (var h in hours)
                {
                    var slot = day.AddHours(h);
                    if (slot > local && slot < best) best = slot;
                }
            return DateTime.SpecifyKind(best - offset, DateTimeKind.Utc);
        }

        private DateTime NextSlotUtc(DateTime nowUtc) => NextSlotUtc(nowUtc, ParseHours(_cfg.RefreshHours), _cfg.UtcOffsetHours);

        // ------------------------------------------------------------------ lista completa (SerpApi)

        private string StateFile(string geo)
        {
            var dir = string.IsNullOrWhiteSpace(_cfg.StoragePath)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RinoCMS", "trends")
                : _cfg.StoragePath;
            return Path.Combine(dir, $"serpapi-{geo}.json");
        }

        private SerpState LoadState(string geo)
        {
            try
            {
                var file = StateFile(geo);
                if (File.Exists(file))
                    return JsonConvert.DeserializeObject<SerpState>(File.ReadAllText(file)) ?? new SerpState();
            }
            catch (System.Exception ex)
            {
                CMSLogger.Info("Trends: no se pudo leer el estado guardado: " + ex.Message);
            }
            return new SerpState();
        }

        private void SaveState(string geo, SerpState state)
        {
            try
            {
                var file = StateFile(geo);
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                var tmp = file + ".tmp";
                File.WriteAllText(tmp, JsonConvert.SerializeObject(state));
                File.Move(tmp, file, true);
            }
            catch (System.Exception ex)
            {
                // Sin disco los contadores viven solo en memoria: un reinicio los pierde, pero no se rompe nada.
                CMSLogger.Info("Trends: no se pudo guardar el estado: " + ex.Message);
            }
        }

        private async Task<SerpState> GetSerp(string geo)
        {
            var now = DateTime.UtcNow;
            var hours = ParseHours(_cfg.RefreshHours);

            var state = SerpCache.GetOrAdd(geo, LoadState);
            if (!NeedsRefresh(state, now, hours)) return state;

            var gate = Locks.GetOrAdd("serp-" + geo, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync();
            try
            {
                state = SerpCache.GetOrAdd(geo, LoadState);
                now = DateTime.UtcNow;
                if (!NeedsRefresh(state, now, hours)) return state;

                // Se cuenta el intento antes de llamar: si algo se cuelga o falla igual no se pasa del tope.
                var local = now + TimeSpan.FromHours(_cfg.UtcOffsetHours);
                var day = local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                var month = local.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                if (state.DayKey != day) { state.DayKey = day; state.DayCount = 0; }
                if (state.MonthKey != month) { state.MonthKey = month; state.MonthCount = 0; }
                state.DayCount++;
                state.MonthCount++;

                try
                {
                    state.Items = await FetchSerp(geo);
                    state.FetchedAtUtc = now;
                    state.LastFailed = false;
                    state.NextTryUtc = null;
                }
                catch (System.Exception ex)
                {
                    // No se registra la URL: lleva la clave.
                    CMSLogger.Info("Trends: SerpApi falló: " + ex.GetType().Name);
                    state.LastFailed = true;
                    state.NextTryUtc = now + RetryAfterFailure;
                }
                SaveState(geo, state);
                return state;
            }
            finally
            {
                gate.Release();
            }
        }

        private bool NeedsRefresh(SerpState state, DateTime nowUtc, IList<int> hours)
        {
            if (state.NextTryUtc.HasValue && nowUtc < state.NextTryUtc.Value) return false;

            var local = nowUtc + TimeSpan.FromHours(_cfg.UtcOffsetHours);
            var day = local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var month = local.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            var dayCount = state.DayKey == day ? state.DayCount : 0;
            var monthCount = state.MonthKey == month ? state.MonthCount : 0;
            if (dayCount >= _cfg.DailyLimit || monthCount >= _cfg.MonthlyLimit) return false;

            if (!state.FetchedAtUtc.HasValue || state.Items.Count == 0) return true;
            return state.FetchedAtUtc.Value < LatestSlotUtc(nowUtc, hours, _cfg.UtcOffsetHours);
        }

        private async Task<List<TrendItemDto>> FetchSerp(string geo)
        {
            var url = "https://serpapi.com/search.json?engine=google_trends_trending_now&hours=24&hl=es"
                      + "&geo=" + geo + "&api_key=" + Uri.EscapeDataString(_cfg.SerpApiKey.Trim());
            using (var response = await SerpHttp.GetAsync(url))
            {
                var body = await response.Content.ReadAsStringAsync();
                var json = JObject.Parse(body);
                if (!response.IsSuccessStatusCode || json["error"] != null)
                    throw new InvalidOperationException("SerpApi respondió " + (int)response.StatusCode);
                return ParseSerp(json, geo);
            }
        }

        internal static List<TrendItemDto> ParseSerp(JObject json, string geo)
        {
            var list = new List<TrendItemDto>();
            foreach (var t in (json["trending_searches"] as JArray) ?? new JArray())
            {
                var query = ((string)t["query"] ?? "").Trim();
                if (query.Length == 0) continue;
                var volume = (int?)t["search_volume"] ?? 0;
                list.Add(new TrendItemDto
                {
                    Title = query,
                    TrafficValue = volume,
                    Traffic = FormatTraffic(volume),
                    IncreasePercent = (int?)t["increase_percentage"],
                    Active = (bool?)t["active"],
                    PublishedAt = FromUnix((long?)t["start_timestamp"]),
                    EndedAt = FromUnix((long?)t["end_timestamp"]),
                    Category = (string)t["categories"]?.FirstOrDefault()?["name"],
                    Url = ExploreUrl(query, geo),
                });
            }
            return list;
        }

        private static DateTime? FromUnix(long? seconds) =>
            seconds.HasValue ? DateTimeOffset.FromUnixTimeSeconds(seconds.Value).UtcDateTime : (DateTime?)null;

        /// <summary>200 → "200+", 1000 → "1K+", 10000 → "10K+", 2000000 → "2M+", como la tabla de Google.</summary>
        internal static string FormatTraffic(int volume)
        {
            if (volume <= 0) return "";
            if (volume >= 1_000_000) return (volume / 1_000_000) + "M+";
            if (volume >= 1_000) return (volume / 1_000) + "K+";
            return volume + "+";
        }

        // ------------------------------------------------------------------ respaldo gratuito (RSS)

        private async Task<TrendsDto> GetRss(string geo)
        {
            if (RssCache.TryGetValue(geo, out var cached) && DateTime.UtcNow < cached.NextTryUtc)
                return RssSnapshot(cached, geo);

            var gate = Locks.GetOrAdd("rss-" + geo, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync();
            try
            {
                if (RssCache.TryGetValue(geo, out cached) && DateTime.UtcNow < cached.NextTryUtc)
                    return RssSnapshot(cached, geo);

                var entry = cached ?? new RssEntry();
                try
                {
                    var xml = await Http.GetStringAsync($"https://trends.google.com/trending/rss?geo={geo}");
                    entry.Data = ParseRss(xml, geo);
                    entry.LastFailed = false;
                    entry.NextTryUtc = DateTime.UtcNow + RssFresh;
                }
                catch (System.Exception ex)
                {
                    CMSLogger.Info("Trends: RSS falló: " + ex.Message);
                    entry.LastFailed = true;
                    entry.NextTryUtc = DateTime.UtcNow + TimeSpan.FromMinutes(2);
                }
                RssCache[geo] = entry;
                return RssSnapshot(entry, geo);
            }
            finally
            {
                gate.Release();
            }
        }

        private static TrendsDto RssSnapshot(RssEntry entry, string geo)
        {
            if (entry.Data == null)
                return new TrendsDto { Geo = geo, FetchedAt = DateTime.UtcNow, Stale = true };

            return new TrendsDto { Geo = entry.Data.Geo, Items = entry.Data.Items, FetchedAt = entry.Data.FetchedAt, Stale = entry.LastFailed };
        }

        internal static TrendsDto ParseRss(string xml, string geo)
        {
            var doc = XDocument.Parse(xml);
            var items = doc.Descendants("item").Select(item =>
            {
                var traffic = (string)item.Element(Ht + "approx_traffic") ?? "";
                DateTime? published = null;
                if (DateTimeOffset.TryParse((string)item.Element("pubDate"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var when))
                    published = when.UtcDateTime;

                var title = ((string)item.Element("title") ?? "").Trim();
                return new TrendItemDto
                {
                    Title = title,
                    Traffic = traffic,
                    TrafficValue = ParseTraffic(traffic),
                    PublishedAt = published,
                    Url = ExploreUrl(title, geo),
                    News = item.Elements(Ht + "news_item")
                        .Select(n => new TrendNewsDto
                        {
                            Title = ((string)n.Element(Ht + "news_item_title") ?? "").Trim(),
                            Url = (string)n.Element(Ht + "news_item_url"),
                            Source = (string)n.Element(Ht + "news_item_source"),
                        })
                        // El feed solo debe aportar enlaces web; cualquier otro esquema se descarta.
                        .Where(n => Uri.TryCreate(n.Url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps))
                        .ToList(),
                };
            })
            .Where(t => t.Title.Length > 0)
            .ToList();

            return new TrendsDto { Geo = geo, Source = "rss", Items = items, FetchedAt = DateTime.UtcNow };
        }

        /// <summary>"1000+" → 1000, "2K+" → 2000, "1M+" → 1000000.</summary>
        internal static int ParseTraffic(string traffic)
        {
            if (string.IsNullOrWhiteSpace(traffic)) return 0;
            var m = Regex.Match(traffic, @"([\d.,]+)\s*([KMkm]?)");
            if (!m.Success) return 0;
            if (!double.TryParse(m.Groups[1].Value.Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var n)) return 0;
            var factor = m.Groups[2].Value.ToUpperInvariant() == "K" ? 1_000d : m.Groups[2].Value.ToUpperInvariant() == "M" ? 1_000_000d : 1d;
            return (int)Math.Min(n * factor, int.MaxValue);
        }
    }
}
