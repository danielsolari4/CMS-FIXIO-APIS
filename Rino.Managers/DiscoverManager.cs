using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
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
    public interface IDiscoverManager
    {
        /// <summary>Rendimiento por página de los últimos <paramref name="days"/> días (por defecto, el de la configuración). <paramref name="source"/>: "discover" (por defecto), "news" (Google News) o "web" (Búsqueda). No lanza: los fallos vuelven en Status/Message.</summary>
        Task<DiscoverDto> GetPerformance(int? days, string source = null);

        /// <summary>Páginas con clics desde la Búsqueda de Google (hasta 500), para encontrar notas viejas que siguen trayendo lectores.</summary>
        Task<DiscoverDto> GetPages(int? days);

        /// <summary>Búsquedas de Google que llevan al sitio (hasta 100), con posición media.</summary>
        Task<SearchQueriesDto> GetQueries(int? days);

        /// <summary>Evolución día a día de una página, de los últimos <paramref name="days"/> días (3 a 28, por defecto 14). La página tiene que ser del sitio configurado.</summary>
        Task<DiscoverDailyDto> GetPageDaily(string pageUrl, int? days, string source = null);

        /// <summary>Clics desde Discover de cada nota, desde <paramref name="from"/> hasta hoy. No lanza ni cachea: lo hace quien arma el informe.</summary>
        Task<NoteClicksDto> GetNoteClicks(DateTime from);
    }

    /// <summary>
    /// Lee el informe de Discover de la API de Search Console (searchAnalytics.query, type=discover) con una cuenta de servicio.
    /// La cuenta tiene que estar agregada a la propiedad en Search Console con permiso "Restringido". No usa librerías de Google:
    /// firma el JWT de la cuenta de servicio y lo cambia por un token de acceso (flujo documentado de OAuth 2.0 para servidores).
    /// </summary>
    public class DiscoverManager : IDiscoverManager
    {
        private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromMinutes(2);
        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

        // Rutas del front que llevan "_<numero>" pero NO son notas (el número es de otro tipo de contenido).
        private static readonly HashSet<string> NotNewsRoutes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "api", "auth", "autor", "buscar", "clima", "contrasena", "login", "multimedia", "preview-news", "privacidad",
            "programa", "programacion", "registro", "rss", "service", "tag", "sitemaps", "solicitud-eliminacion-usuario",
        };
        private static readonly Regex NewsSegment = new Regex(@"^.+_(\d+)$", RegexOptions.Compiled);

        private static readonly ConcurrentDictionary<string, Entry> Cache = new ConcurrentDictionary<string, Entry>();
        private static readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);
        private const int CacheLimit = 400;

        private readonly SearchConsoleSettings _cfg;

        public DiscoverManager(AppSettings appSettings)
        {
            _cfg = appSettings?.SearchConsole ?? new SearchConsoleSettings();
        }

        private class Entry
        {
            public object Data;
            public DateTime NextTryUtc;
            public string LastError;
        }

        private bool Configured => !string.IsNullOrWhiteSpace(_cfg.CredentialsPath) && !string.IsNullOrWhiteSpace(_cfg.SiteUrl);

        private static int Clamp(int value, int min, int max) => Math.Min(Math.Max(value, min), max);

        /// <summary>"discover" (por defecto), "news" → googleNews, "web". Cualquier otra cosa cae en discover: no se pasa texto libre a Google.</summary>
        internal static string ReportType(string source)
        {
            switch ((source ?? "").Trim().ToLowerInvariant())
            {
                case "news":
                case "googlenews": return "googleNews";
                case "web": return "web";
                default: return "discover";
            }
        }

        /// <summary>
        /// Caché por clave (CacheMinutes) con un solo pedido a Google a la vez. Si Google falla, reintenta a los 2 minutos y mientras tanto
        /// devuelve lo último leído bien, marcado como desactualizado.
        /// </summary>
        private async Task<T> Cached<T>(string key, Func<Task<T>> fetch, Action<T, bool, string> mark, Func<string, T> failed) where T : class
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
                    entry.NextTryUtc = DateTime.UtcNow + TimeSpan.FromMinutes(Math.Max(_cfg.CacheMinutes, 1));
                }
                catch (System.Exception ex)
                {
                    CMSLogger.Info("Search Console: " + ex.Message);
                    entry.LastError = Friendly(ex);
                    entry.NextTryUtc = DateTime.UtcNow + RetryAfterFailure;
                }
                if (Cache.Count >= CacheLimit && !Cache.ContainsKey(key)) Cache.Clear(); // tope simple: evita crecer sin límite con URL distintas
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

        public Task<DiscoverDto> GetPerformance(int? days, string source = null) => Performance(days, ReportType(source), null);

        public Task<DiscoverDto> GetPages(int? days) => Performance(days, "web", 500);

        private async Task<DiscoverDto> Performance(int? days, string type, int? rowLimit)
        {
            if (!Configured) return new DiscoverDto { Status = "not_configured", FetchedAt = DateTime.UtcNow };

            var d = Clamp(days ?? _cfg.Days, 1, 28);
            var limit = rowLimit ?? Clamp(_cfg.RowLimit, 1, 100);
            return await Cached($"perf|{type}|{d}|{limit}",
                () => Query(d, type, limit),
                (x, stale, message) => { x.Stale = stale; x.Message = message; },
                message => new DiscoverDto { Status = "error", Message = message, Days = d, FetchedAt = DateTime.UtcNow });
        }

        public async Task<SearchQueriesDto> GetQueries(int? days)
        {
            if (!Configured) return new SearchQueriesDto { Status = "not_configured", FetchedAt = DateTime.UtcNow };

            var d = Clamp(days ?? _cfg.Days, 1, 28);
            return await Cached($"queries|{d}",
                () => QueryQueries(d),
                (x, stale, message) => { x.Stale = stale; x.Message = message; },
                message => new SearchQueriesDto { Status = "error", Message = message, Days = d, FetchedAt = DateTime.UtcNow });
        }

        /// <summary>Mensaje apto para mostrar: lo que dice Google o un texto fijo. Nunca la llave ni rutas del servidor.</summary>
        private static string Friendly(System.Exception ex) =>
            ex is DiscoverException || ex is GoogleAuthException ? ex.Message : "No se pudo leer Search Console.";

        private class DiscoverException : System.Exception
        {
            public DiscoverException(string message) : base(message) { }
        }

        // ------------------------------------------------------------------ clics por nota

        private const int ClicksPage = 25000;
        private const int ClicksMaxRows = 100000;

        public async Task<NoteClicksDto> GetNoteClicks(DateTime from)
        {
            if (!Configured) return new NoteClicksDto { Status = "not_configured" };

            var report = new NoteClicksDto { Status = "ok" };
            try
            {
                var (_, end) = DateRange(DateTime.UtcNow, 1);
                for (var start = 0; start < ClicksMaxRows; start += ClicksPage)
                {
                    var json = await Post(new JObject
                    {
                        ["startDate"] = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        ["endDate"] = end,
                        ["dimensions"] = new JArray("page"),
                        ["type"] = "discover",
                        ["dataState"] = "all",
                        ["rowLimit"] = ClicksPage,
                        ["startRow"] = start,
                    });
                    if (AddClicks(report, json) < ClicksPage) break;
                }
                return report;
            }
            catch (System.Exception ex)
            {
                CMSLogger.Info("Search Console: " + ex.Message);
                return new NoteClicksDto { Status = "error", Message = Friendly(ex) };
            }
        }

        /// <summary>Suma los clics de las páginas que son notas y devuelve cuántas filas trajo la respuesta.</summary>
        internal static int AddClicks(NoteClicksDto report, JObject json)
        {
            var rows = (json["rows"] as JArray) ?? new JArray();
            foreach (var row in rows)
            {
                var id = ExtractNewsId((string)row["keys"]?.FirstOrDefault());
                if (id == null) continue;
                report.Clicks.TryGetValue(id.Value, out var sum);
                report.Clicks[id.Value] = sum + (int)Math.Round((double?)row["clicks"] ?? 0);
            }
            return rows.Count;
        }

        // ------------------------------------------------------------------ consulta

        private async Task<DiscoverDto> Query(int days, string type, int rowLimit)
        {
            var (start, end) = DateRange(DateTime.UtcNow, days);
            var body = new JObject
            {
                ["startDate"] = start,
                ["endDate"] = end,
                ["dimensions"] = new JArray("page"),
                ["type"] = type,
                ["dataState"] = "all",
                ["rowLimit"] = rowLimit,
            };
            return ParseResponse(await Post(body), days, start, end);
        }

        private async Task<SearchQueriesDto> QueryQueries(int days)
        {
            var (start, end) = DateRange(DateTime.UtcNow, days);
            var body = new JObject
            {
                ["startDate"] = start,
                ["endDate"] = end,
                ["dimensions"] = new JArray("query"),
                ["type"] = "web",
                ["dataState"] = "all",
                ["rowLimit"] = 100,
            };
            return ParseQueries(await Post(body), days, start, end);
        }

        internal static SearchQueriesDto ParseQueries(JObject json, int days, string start, string end)
        {
            var rows = new List<SearchQueryRowDto>();
            foreach (var row in (json["rows"] as JArray) ?? new JArray())
            {
                var query = (string)row["keys"]?.FirstOrDefault();
                if (string.IsNullOrWhiteSpace(query)) continue;
                rows.Add(new SearchQueryRowDto
                {
                    Query = query,
                    Clicks = (int)Math.Round((double?)row["clicks"] ?? 0),
                    Impressions = (int)Math.Round((double?)row["impressions"] ?? 0),
                    Ctr = (double?)row["ctr"] ?? 0,
                    Position = Math.Round((double?)row["position"] ?? 0, 1),
                });
            }
            return new SearchQueriesDto
            {
                Status = "ok",
                Days = days,
                StartDate = start,
                EndDate = end,
                FetchedAt = DateTime.UtcNow,
                FirstIncompleteDate = (string)json["metadata"]?["first_incomplete_date"],
                Rows = rows,
            };
        }

        /// <summary>searchAnalytics.query de la propiedad configurada. Lanza DiscoverException con un mensaje apto para mostrar.</summary>
        private async Task<JObject> Post(JObject body)
        {
            var token = await GetToken();
            var url = "https://www.googleapis.com/webmasters/v3/sites/" + Uri.EscapeDataString(_cfg.SiteUrl.Trim()) + "/searchAnalytics/query";
            using (var request = new HttpRequestMessage(HttpMethod.Post, url))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                request.Content = new StringContent(body.ToString(), Encoding.UTF8, "application/json");
                using (var response = await Http.SendAsync(request))
                {
                    var text = await response.Content.ReadAsStringAsync();
                    if (!response.IsSuccessStatusCode)
                        throw new DiscoverException(GoogleError("Search Console", (int)response.StatusCode, text));
                    return JObject.Parse(text);
                }
            }
        }

        // ------------------------------------------------------------------ evolución diaria de una página

        public async Task<DiscoverDailyDto> GetPageDaily(string pageUrl, int? days, string source = null)
        {
            if (!Configured)
                return new DiscoverDailyDto { Status = "not_configured", Url = pageUrl, FetchedAt = DateTime.UtcNow };

            var d = Clamp(days ?? 14, 3, 28);
            if (!BelongsToSite(pageUrl, _cfg.SiteUrl))
                return new DiscoverDailyDto { Status = "error", Message = "La dirección no es de este sitio.", Url = pageUrl, Days = d, FetchedAt = DateTime.UtcNow };

            var type = ReportType(source);
            return await Cached($"daily|{type}|{d}|{pageUrl}",
                () => QueryDaily(pageUrl, d, type),
                (x, stale, message) => { x.Stale = stale; x.Message = message; },
                message => new DiscoverDailyDto { Status = "error", Message = message, Url = pageUrl, Days = d, FetchedAt = DateTime.UtcNow });
        }

        private async Task<DiscoverDailyDto> QueryDaily(string pageUrl, int days, string type)
        {
            var (start, end) = DateRange(DateTime.UtcNow, days);
            var body = new JObject
            {
                ["startDate"] = start,
                ["endDate"] = end,
                ["dimensions"] = new JArray("date"),
                ["type"] = type,
                ["dataState"] = "all",
                ["dimensionFilterGroups"] = new JArray(new JObject
                {
                    ["groupType"] = "and",
                    ["filters"] = new JArray(new JObject
                    {
                        ["dimension"] = "page",
                        ["operator"] = "equals",
                        ["expression"] = pageUrl,
                    }),
                }),
                ["rowLimit"] = 100,
            };
            return ParseDaily(await Post(body), pageUrl, days, start, end);
        }

        /// <summary>Completa con ceros los días que Search Console no informa, para que el gráfico no salte fechas.</summary>
        internal static DiscoverDailyDto ParseDaily(JObject json, string pageUrl, int days, string start, string end)
        {
            var byDate = new Dictionary<string, DiscoverDayDto>();
            foreach (var row in (json["rows"] as JArray) ?? new JArray())
            {
                var date = (string)row["keys"]?.FirstOrDefault();
                if (string.IsNullOrWhiteSpace(date)) continue;
                byDate[date] = new DiscoverDayDto
                {
                    Date = date,
                    Clicks = (int)Math.Round((double?)row["clicks"] ?? 0),
                    Impressions = (int)Math.Round((double?)row["impressions"] ?? 0),
                };
            }

            var series = new List<DiscoverDayDto>();
            if (DateTime.TryParseExact(start, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var from) &&
                DateTime.TryParseExact(end, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var to))
            {
                for (var day = from; day <= to; day = day.AddDays(1))
                {
                    var key = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    series.Add(byDate.TryGetValue(key, out var found) ? found : new DiscoverDayDto { Date = key });
                }
            }
            else series.AddRange(byDate.Values.OrderBy(x => x.Date, StringComparer.Ordinal));

            return new DiscoverDailyDto
            {
                Status = "ok",
                Url = pageUrl,
                Days = days,
                StartDate = start,
                EndDate = end,
                FetchedAt = DateTime.UtcNow,
                FirstIncompleteDate = (string)json["metadata"]?["first_incomplete_date"],
                Series = series,
            };
        }

        /// <summary>La página tiene que ser del sitio configurado (https://host/ o sc-domain:dominio): así el endpoint no sirve para consultar cualquier cosa.</summary>
        internal static bool BelongsToSite(string pageUrl, string siteUrl)
        {
            if (!Uri.TryCreate(pageUrl, UriKind.Absolute, out var page) || (page.Scheme != "http" && page.Scheme != "https")) return false;
            var site = (siteUrl ?? "").Trim();
            if (site.StartsWith("sc-domain:", StringComparison.OrdinalIgnoreCase))
            {
                var domain = site.Substring("sc-domain:".Length).Trim().ToLowerInvariant();
                var host = page.Host.ToLowerInvariant();
                return domain.Length > 0 && (host == domain || host.EndsWith("." + domain, StringComparison.Ordinal));
            }
            return Uri.TryCreate(site, UriKind.Absolute, out var s) && string.Equals(page.Host, s.Host, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Hasta hoy, en hora del Pacífico (así cuenta fechas Search Console), hacia atrás <paramref name="days"/> días.</summary>
        internal static (string Start, string End) DateRange(DateTime nowUtc, int days)
        {
            TimeZoneInfo pacific;
            try { pacific = TimeZoneInfo.FindSystemTimeZoneById("America/Los_Angeles"); }
            catch (TimeZoneNotFoundException)
            {
                try { pacific = TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time"); }
                catch (TimeZoneNotFoundException) { pacific = TimeZoneInfo.CreateCustomTimeZone("PT", TimeSpan.FromHours(-8), "PT", "PT"); }
            }
            var today = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc), pacific).Date;
            return (today.AddDays(-(Math.Max(days, 1) - 1)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }

        internal static DiscoverDto ParseResponse(JObject json, int days, string start, string end)
        {
            var rows = new List<DiscoverRowDto>();
            foreach (var row in (json["rows"] as JArray) ?? new JArray())
            {
                var url = (string)row["keys"]?.FirstOrDefault();
                if (string.IsNullOrWhiteSpace(url)) continue;
                rows.Add(new DiscoverRowDto
                {
                    Url = url,
                    Path = PathOf(url),
                    NewsId = ExtractNewsId(url),
                    Clicks = (int)Math.Round((double?)row["clicks"] ?? 0),
                    Impressions = (int)Math.Round((double?)row["impressions"] ?? 0),
                    Ctr = (double?)row["ctr"] ?? 0,
                });
            }

            return new DiscoverDto
            {
                Status = "ok",
                Days = days,
                StartDate = start,
                EndDate = end,
                FetchedAt = DateTime.UtcNow,
                FirstIncompleteDate = (string)json["metadata"]?["first_incomplete_date"],
                Rows = rows, // Google ya las entrega ordenadas por clics, de mayor a menor.
            };
        }

        private static string PathOf(string url) =>
            Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.AbsolutePath : url;

        /// <summary>
        /// Id de la nota para una URL del tipo https://www.dominio/seccion/titulo_123, o null si la página no es una nota
        /// (portada, etiquetas, autores, multimedia, programas: allí el número es de otro contenido y no se debe cruzar).
        /// </summary>
        internal static int? ExtractNewsId(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
            var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
            if (segments.Count > 0 && segments[0].Equals("amp", StringComparison.OrdinalIgnoreCase)) segments.RemoveAt(0);
            if (segments.Count < 2 || NotNewsRoutes.Contains(segments[0])) return null;

            var m = NewsSegment.Match(segments[1]);
            return m.Success && int.TryParse(m.Groups[1].Value, out var id) ? id : (int?)null;
        }

        // ------------------------------------------------------------------ autenticación

        private static string GoogleError(string who, int status, string body) => GoogleAuth.GoogleError(who, status, body);

        private Task<string> GetToken() => GoogleAuth.GetToken(Http, _cfg.CredentialsPath);
    }
}
