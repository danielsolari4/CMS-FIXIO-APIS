using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Rino.Dtos;
using Rino.Dtos.Configuration;
using Rino.Utils.Logging;

namespace Rino.Managers
{
    public interface IAnalyticsManager
    {
        /// <summary>Páginas con lectores en los últimos <paramref name="minutes"/> minutos (5 a 30, por defecto 30) y el total de lectores. No lanza: los fallos vuelven en Status/Message.</summary>
        Task<LiveReadersDto> GetLive(int? minutes);

        /// <summary>De dónde llegan los lectores (canal) en todo el sitio y en las notas más leídas de los últimos <paramref name="days"/> días (1 a 28, por defecto 7).</summary>
        Task<TrafficSourcesDto> GetSources(int? days);

        /// <summary>Vistas por hora del día, promedio de un día, en los últimos <paramref name="days"/> días completos (7 a 90, por defecto 28).</summary>
        Task<ReadingHoursDto> GetHours(int? days);

        /// <summary>Vistas por canal y tiempo de lectura de cada nota, desde <paramref name="from"/> hasta hoy. No lanza ni cachea: lo hace quien arma el informe.</summary>
        Task<NoteReadingReportDto> GetNoteReading(DateTime from);
    }

    /// <summary>
    /// Lecturas de Google Analytics 4 (Analytics Data API): tiempo real, origen del tráfico y horas de lectura. Usa el archivo de
    /// credenciales de Search Console; la autorización tiene que incluir el permiso de lectura de Analytics.
    /// </summary>
    public class AnalyticsManager : IAnalyticsManager
    {
        private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromSeconds(30);
        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        private static readonly Regex DigitsOnly = new Regex(@"^\d{1,20}$", RegexOptions.Compiled);
        private static readonly ConcurrentDictionary<string, Entry> Cache = new ConcurrentDictionary<string, Entry>();
        private static readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);
        private const int CacheLimit = 200;
        private const int NoteRows = 15;

        private readonly AppSettings _settings;

        public AnalyticsManager(AppSettings appSettings)
        {
            _settings = appSettings ?? new AppSettings();
        }

        private class Entry
        {
            public object Data;
            public DateTime NextTryUtc;
            public string LastError;
        }

        private string CredentialsPath => _settings.SearchConsole?.CredentialsPath;
        private string PropertyId => _settings.Analytics?.PropertyId?.Trim();
        private bool Configured => !string.IsNullOrWhiteSpace(CredentialsPath) && !string.IsNullOrWhiteSpace(PropertyId);
        private string SiteBase => SiteBaseOf(_settings.SearchConsole?.SiteUrl);

        // ------------------------------------------------------------------ caché

        /// <summary>
        /// Una consulta a Google por clave cada <paramref name="ttl"/>, compartida por todos los que miran el tablero. Si falla, reintenta a
        /// los 30 s y mientras tanto devuelve lo último leído bien, marcado como desactualizado.
        /// </summary>
        private async Task<T> Cached<T>(string key, TimeSpan ttl, Func<Task<T>> fetch, Action<T, bool, string> mark, Func<string, T> failed) where T : class
        {
            if (Cache.TryGetValue(key, out var cached) && DateTime.UtcNow < cached.NextTryUtc)
                return Snapshot(cached, mark, failed);

            await Gate.WaitAsync();
            try
            {
                if (Cache.TryGetValue(key, out cached) && DateTime.UtcNow < cached.NextTryUtc)
                    return Snapshot(cached, mark, failed);

                var entry = cached ?? new Entry();
                try
                {
                    entry.Data = await fetch();
                    entry.LastError = null;
                    entry.NextTryUtc = DateTime.UtcNow + ttl;
                }
                catch (System.Exception ex)
                {
                    CMSLogger.Info("Analytics: " + ex.Message);
                    entry.LastError = ex is AnalyticsException || ex is GoogleAuthException ? ex.Message : "No se pudo leer Google Analytics.";
                    entry.NextTryUtc = DateTime.UtcNow + RetryAfterFailure;
                }
                if (Cache.Count >= CacheLimit && !Cache.ContainsKey(key)) Cache.Clear();
                Cache[key] = entry;
                return Snapshot(entry, mark, failed);
            }
            finally
            {
                Gate.Release();
            }
        }

        private static T Snapshot<T>(Entry entry, Action<T, bool, string> mark, Func<string, T> failed) where T : class
        {
            if (entry.Data is T data)
            {
                mark(data, entry.LastError != null, entry.LastError);
                return data;
            }
            return failed(entry.LastError);
        }

        private class AnalyticsException : System.Exception
        {
            public AnalyticsException(string message) : base(message) { }
        }

        private TimeSpan ReportTtl => TimeSpan.FromMinutes(Math.Max(_settings.Analytics?.ReportCacheMinutes ?? 15, 1));

        /// <summary>POST a la Analytics Data API (runReport o runRealtimeReport) con el token vigente.</summary>
        private async Task<JObject> Post(string method, JObject body)
        {
            var token = await GoogleAuth.GetToken(Http, CredentialsPath);
            var url = "https://analyticsdata.googleapis.com/v1beta/properties/" + PropertyId + ":" + method;
            using (var request = new HttpRequestMessage(HttpMethod.Post, url))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                request.Content = new StringContent(body.ToString(), Encoding.UTF8, "application/json");
                using (var response = await Http.SendAsync(request))
                {
                    var text = await response.Content.ReadAsStringAsync();
                    if (!response.IsSuccessStatusCode)
                        throw new AnalyticsException(GoogleAuth.GoogleError("Google Analytics", (int)response.StatusCode, text));
                    return JObject.Parse(text);
                }
            }
        }

        private LiveReadersDto Off(string message = null) => new LiveReadersDto { Status = message == null ? "not_configured" : "error", Message = message, FetchedAt = DateTime.UtcNow };

        // ------------------------------------------------------------------ tiempo real

        public async Task<LiveReadersDto> GetLive(int? minutes)
        {
            if (!Configured) return Off();
            var m = Math.Min(Math.Max(minutes ?? 30, 5), 30);
            if (!DigitsOnly.IsMatch(PropertyId))
                return new LiveReadersDto { Status = "error", Message = "El ID de la propiedad de Analytics tiene que ser un número.", Minutes = m, FetchedAt = DateTime.UtcNow };

            return await Cached("live:" + m, TimeSpan.FromSeconds(Math.Max(_settings.Analytics?.CacheSeconds ?? 30, 5)), () => QueryLive(m),
                (d, stale, err) => { d.Stale = stale; d.Message = err; },
                err => new LiveReadersDto { Status = "error", Message = err, Minutes = m, FetchedAt = DateTime.UtcNow });
        }

        private async Task<LiveReadersDto> QueryLive(int minutes)
        {
            var body = new JObject
            {
                ["dimensions"] = new JArray(new JObject { ["name"] = "unifiedScreenName" }),
                ["metrics"] = new JArray(new JObject { ["name"] = "activeUsers" }),
                ["orderBys"] = new JArray(new JObject { ["metric"] = new JObject { ["metricName"] = "activeUsers" }, ["desc"] = true }),
                ["metricAggregations"] = new JArray("TOTAL"),
                ["minuteRanges"] = new JArray(new JObject { ["startMinutesAgo"] = minutes - 1, ["endMinutesAgo"] = 0 }),
                ["limit"] = 60,
            };
            return Parse(await Post("runRealtimeReport", body), minutes);
        }

        /// <summary>
        /// Une las filas de un mismo título, descarta "(not set)" y ordena por lectores. El total es el que informa Analytics para
        /// todo el sitio: sumar las filas contaría dos veces a quien lee dos páginas.
        /// </summary>
        internal static LiveReadersDto Parse(JObject json, int minutes)
        {
            var byTitle = new Dictionary<string, LivePageDto>(StringComparer.Ordinal);
            foreach (var row in (json["rows"] as JArray) ?? new JArray())
            {
                var title = ((string)row["dimensionValues"]?[0]?["value"])?.Trim();
                if (string.IsNullOrWhiteSpace(title) || title == "(not set)") continue;
                var users = Int((string)row["metricValues"]?[0]?["value"]);

                if (byTitle.TryGetValue(title, out var existing)) existing.ActiveUsers += users;
                else byTitle[title] = new LivePageDto { Title = title, ActiveUsers = users };
            }

            var total = int.TryParse((string)json["totals"]?[0]?["metricValues"]?[0]?["value"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var t)
                ? t
                : byTitle.Values.Sum(x => x.ActiveUsers);

            return new LiveReadersDto
            {
                Status = "ok",
                Minutes = minutes,
                FetchedAt = DateTime.UtcNow,
                TotalActiveUsers = total,
                Rows = byTitle.Values.OrderByDescending(x => x.ActiveUsers).Take(30).ToList(),
            };
        }

        private static int Int(string value) => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;

        // ------------------------------------------------------------------ origen del tráfico

        public async Task<TrafficSourcesDto> GetSources(int? days)
        {
            var d = Math.Min(Math.Max(days ?? 7, 1), 28);
            if (!Configured) return new TrafficSourcesDto { Status = "not_configured", Days = d, FetchedAt = DateTime.UtcNow };
            if (!DigitsOnly.IsMatch(PropertyId))
                return new TrafficSourcesDto { Status = "error", Message = "El ID de la propiedad de Analytics tiene que ser un número.", Days = d, FetchedAt = DateTime.UtcNow };

            return await Cached("sources:" + d, ReportTtl, () => QuerySources(d),
                (x, stale, err) => { x.Stale = stale; x.Message = err; },
                err => new TrafficSourcesDto { Status = "error", Message = err, Days = d, FetchedAt = DateTime.UtcNow });
        }

        private static JArray Range(int days) => new JArray(new JObject { ["startDate"] = (days - 1) + "daysAgo", ["endDate"] = "today" });

        private async Task<TrafficSourcesDto> QuerySources(int days)
        {
            var channel = new JObject { ["name"] = "sessionDefaultChannelGroup" };
            var views = new JArray(new JObject { ["name"] = "screenPageViews" });
            var byViews = new JArray(new JObject { ["metric"] = new JObject { ["metricName"] = "screenPageViews" }, ["desc"] = true });

            var site = await Post("runReport", new JObject { ["dateRanges"] = Range(days), ["dimensions"] = new JArray(channel), ["metrics"] = views, ["orderBys"] = byViews, ["limit"] = 50 });
            // Las notas más leídas están mezcladas con portada, en vivo, etc.: se piden muchas filas y se filtran las que son notas.
            var pages = await Post("runReport", new JObject
            {
                ["dateRanges"] = Range(days),
                ["dimensions"] = new JArray(new JObject { ["name"] = "pagePath" }, channel),
                ["metrics"] = views,
                ["orderBys"] = byViews,
                ["limit"] = 5000,
            });
            return ParseSources(site, pages, days, SiteBase);
        }

        internal static string ChannelKey(string group)
        {
            switch ((group ?? "").Trim())
            {
                case "Organic Search": return "search";
                case "Organic Social": return "social";
                case "Direct": return "direct";
                case "Referral": return "referral";
                default: return "other";
            }
        }

        private static void Add(ChannelViewsDto target, string group, int views)
        {
            switch (ChannelKey(group))
            {
                case "search": target.Search += views; break;
                case "social": target.Social += views; break;
                case "direct": target.Direct += views; break;
                case "referral": target.Referral += views; break;
                default: target.Other += views; break;
            }
        }

        /// <summary>Reparto del sitio y de las <see cref="NoteRows"/> notas con más vistas. Solo cuentan las páginas que son notas.</summary>
        internal static TrafficSourcesDto ParseSources(JObject site, JObject pages, int days, string siteBase)
        {
            var result = new TrafficSourcesDto { Status = "ok", Days = days, FetchedAt = DateTime.UtcNow };
            foreach (var row in (site["rows"] as JArray) ?? new JArray())
                Add(result.Site, (string)row["dimensionValues"]?[0]?["value"], Int((string)row["metricValues"]?[0]?["value"]));

            var notes = new Dictionary<int, NoteSourceDto>();
            foreach (var row in (pages["rows"] as JArray) ?? new JArray())
            {
                var path = ((string)row["dimensionValues"]?[0]?["value"])?.Trim();
                if (string.IsNullOrEmpty(path)) continue;
                var id = DiscoverManager.ExtractNewsId("https://sitio.invalid" + (path.StartsWith("/") ? path : "/" + path));
                if (id == null) continue;

                if (!notes.TryGetValue(id.Value, out var note))
                {
                    var clean = path.Split('?')[0];
                    notes[id.Value] = note = new NoteSourceDto { Path = clean, NewsId = id, Url = siteBase != null ? siteBase + (clean.StartsWith("/") ? clean : "/" + clean) : null };
                }
                Add(note.Views, (string)row["dimensionValues"]?[1]?["value"], Int((string)row["metricValues"]?[0]?["value"]));
            }

            result.Notes = notes.Values.OrderByDescending(n => n.Views.Total).Take(NoteRows).ToList();
            return result;
        }

        /// <summary>"https://www.teletica.com" a partir de la propiedad de Search Console (URL o sc-domain:), o null si no se puede deducir.</summary>
        internal static string SiteBaseOf(string siteUrl)
        {
            var site = (siteUrl ?? "").Trim();
            if (site.StartsWith("sc-domain:", StringComparison.OrdinalIgnoreCase))
            {
                var domain = site.Substring("sc-domain:".Length).Trim().ToLowerInvariant();
                return domain.Length > 0 ? "https://www." + domain : null;
            }
            return Uri.TryCreate(site, UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https") ? u.GetLeftPart(UriPartial.Authority) : null;
        }

        // ------------------------------------------------------------------ lectura por nota

        private const int ReadingPage = 100000;
        private const int ReadingMaxRows = 600000;

        public async Task<NoteReadingReportDto> GetNoteReading(DateTime from)
        {
            if (!Configured) return new NoteReadingReportDto { Status = "not_configured" };
            if (!DigitsOnly.IsMatch(PropertyId))
                return new NoteReadingReportDto { Status = "error", Message = "El ID de la propiedad de Analytics tiene que ser un número." };

            var report = new NoteReadingReportDto { Status = "ok" };
            try
            {
                for (var offset = 0; offset < ReadingMaxRows; offset += ReadingPage)
                {
                    var json = await Post("runReport", new JObject
                    {
                        ["dateRanges"] = new JArray(new JObject { ["startDate"] = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ["endDate"] = "today" }),
                        ["dimensions"] = new JArray(new JObject { ["name"] = "pagePath" }, new JObject { ["name"] = "sessionDefaultChannelGroup" }),
                        ["metrics"] = new JArray(new JObject { ["name"] = "screenPageViews" }, new JObject { ["name"] = "userEngagementDuration" }),
                        // Solo rutas que pueden ser notas: ".../titulo_123".
                        ["dimensionFilter"] = new JObject { ["filter"] = new JObject { ["fieldName"] = "pagePath", ["stringFilter"] = new JObject { ["matchType"] = "PARTIAL_REGEXP", ["value"] = "_[0-9]+" } } },
                        ["offset"] = offset,
                        ["limit"] = ReadingPage,
                    });
                    AddReading(report, json);
                    if (offset + ReadingPage >= ((int?)json["rowCount"] ?? 0)) break;
                }
                return report;
            }
            catch (System.Exception ex)
            {
                CMSLogger.Info("Analytics: " + ex.Message);
                return new NoteReadingReportDto { Status = "error", Message = ex is AnalyticsException || ex is GoogleAuthException ? ex.Message : "No se pudo leer Google Analytics." };
            }
        }

        /// <summary>Suma a cada nota sus filas: una nota tiene varias rutas (cambio de título, AMP) y un canal por fila.</summary>
        internal static void AddReading(NoteReadingReportDto report, JObject json)
        {
            report.TimeZone = (string)json["metadata"]?["timeZone"] ?? report.TimeZone;
            foreach (var row in (json["rows"] as JArray) ?? new JArray())
            {
                var path = ((string)row["dimensionValues"]?[0]?["value"])?.Trim();
                if (string.IsNullOrEmpty(path)) continue;
                var id = DiscoverManager.ExtractNewsId("https://sitio.invalid" + (path.StartsWith("/") ? path : "/" + path));
                if (id == null) continue;

                if (!report.Notes.TryGetValue(id.Value, out var note)) report.Notes[id.Value] = note = new NoteReadingDto();
                Add(note.Views, (string)row["dimensionValues"]?[1]?["value"], Int((string)row["metricValues"]?[0]?["value"]));
                if (double.TryParse((string)row["metricValues"]?[1]?["value"], NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
                    note.Seconds += seconds;
            }
        }

        // ------------------------------------------------------------------ horas de lectura

        public async Task<ReadingHoursDto> GetHours(int? days)
        {
            var d = Math.Min(Math.Max(days ?? 28, 7), 90);
            if (!Configured) return new ReadingHoursDto { Status = "not_configured", Days = d, FetchedAt = DateTime.UtcNow };
            if (!DigitsOnly.IsMatch(PropertyId))
                return new ReadingHoursDto { Status = "error", Message = "El ID de la propiedad de Analytics tiene que ser un número.", Days = d, FetchedAt = DateTime.UtcNow };

            return await Cached("hours:" + d, ReportTtl, () => QueryHours(d),
                (x, stale, err) => { x.Stale = stale; x.Message = err; },
                err => new ReadingHoursDto { Status = "error", Message = err, Days = d, FetchedAt = DateTime.UtcNow });
        }

        private async Task<ReadingHoursDto> QueryHours(int days)
        {
            // Días completos (hasta ayer): con hoy a medias las últimas horas saldrían más bajas de lo normal.
            var json = await Post("runReport", new JObject
            {
                ["dateRanges"] = new JArray(new JObject { ["startDate"] = days + "daysAgo", ["endDate"] = "yesterday" }),
                ["dimensions"] = new JArray(new JObject { ["name"] = "hour" }),
                ["metrics"] = new JArray(new JObject { ["name"] = "screenPageViews" }),
                ["limit"] = 30,
            });
            return ParseHours(json, days);
        }

        /// <summary>24 horas (0 a 23) con las vistas de un día promedio; ignora "(other)" y completa con ceros las horas sin datos.</summary>
        internal static ReadingHoursDto ParseHours(JObject json, int days)
        {
            var total = new long[24];
            foreach (var row in (json["rows"] as JArray) ?? new JArray())
                if (int.TryParse((string)row["dimensionValues"]?[0]?["value"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var h) && h >= 0 && h < 24)
                    total[h] += Int((string)row["metricValues"]?[0]?["value"]);

            return new ReadingHoursDto
            {
                Status = "ok",
                Days = days,
                TimeZone = (string)json["metadata"]?["timeZone"],
                FetchedAt = DateTime.UtcNow,
                Hours = Enumerable.Range(0, 24).Select(h => new HourViewsDto { Hour = h, Views = (int)Math.Round(total[h] / (double)Math.Max(days, 1)) }).ToList(),
            };
        }
    }
}
