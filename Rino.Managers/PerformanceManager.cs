using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Rino.Dtos;
using Rino.Dtos.Configuration;
using Rino.Utils.Solr;
using SolrCore = Rino.Utils.Solr.SolrCore;

namespace Rino.Managers
{
    public interface IPerformanceManager
    {
        /// <summary>Notas publicadas entre <paramref name="from"/> y <paramref name="to"/> (yyyy-MM-dd; por defecto, los últimos 30 días; máximo 92) con su lectura.</summary>
        Task<PerformanceDto> Get(string from, string to);
    }

    /// <summary>
    /// Informe de rendimiento de la redacción: une las notas publicadas (Solr) con lo que se leyó de cada una (Analytics) y los clics
    /// de Discover (Search Console). No agrupa: el admin arma los totales por firma, así filtra por sección sin volver a consultar.
    /// </summary>
    public class PerformanceManager : IPerformanceManager
    {
        internal const int MaxDays = 92;
        private const int MaxNotes = 30000;
        private const int CacheLimit = 20;
        private static readonly ConcurrentDictionary<string, (DateTime Until, PerformanceDto Data)> Cache = new ConcurrentDictionary<string, (DateTime, PerformanceDto)>();
        private static readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);

        private readonly AppSettings _settings;
        private readonly IAnalyticsManager _analytics;
        private readonly IDiscoverManager _discover;

        public PerformanceManager(AppSettings appSettings, IAnalyticsManager analytics, IDiscoverManager discover)
        {
            _settings = appSettings;
            _analytics = analytics;
            _discover = discover;
        }

        public async Task<PerformanceDto> Get(string from, string to)
        {
            var (first, last) = Range(from, to, DateTime.UtcNow);
            var key = Day(first) + "|" + Day(last);
            if (Cache.TryGetValue(key, out var hit) && DateTime.UtcNow < hit.Until) return hit.Data;

            // De a uno: son consultas grandes y así dos personas abriendo la pantalla no las duplican.
            await Gate.WaitAsync();
            try
            {
                if (Cache.TryGetValue(key, out hit) && DateTime.UtcNow < hit.Until) return hit.Data;

                var data = await Build(first, last);
                if (data.Status == "ok")
                {
                    // Con una fuente caída se guarda poco, para reintentar pronto.
                    var whole = data.AnalyticsStatus != "error" && data.DiscoverStatus != "error";
                    var minutes = whole ? Math.Max(_settings.Analytics?.ReportCacheMinutes ?? 15, 1) : 1;
                    if (Cache.Count >= CacheLimit) Cache.Clear();
                    Cache[key] = (DateTime.UtcNow.AddMinutes(minutes), data);
                }
                return data;
            }
            finally
            {
                Gate.Release();
            }
        }

        private async Task<PerformanceDto> Build(DateTime first, DateTime last)
        {
            // A la vez: son las dos consultas lentas y no dependen una de otra.
            var readingTask = _analytics.GetNoteReading(first);
            var clicksTask = _discover.GetNoteClicks(first);
            await Task.WhenAll(readingTask, clicksTask);
            var reading = readingTask.Result;
            var clicks = clicksTask.Result;
            var zone = Zone(reading.TimeZone ?? _settings.Content?.TimeZone);

            var response = await SolrHelper.ExecuteQuery(SolrCore.NEWS, Query(first, last, zone, DateTime.UtcNow), _settings.Solr);
            var docs = (response as JObject)?["response"]?["docs"] as JArray;
            var result = new PerformanceDto
            {
                Status = docs == null ? "error" : "ok",
                Message = docs == null ? "No se pudieron leer las notas del buscador." : null,
                From = Day(first),
                To = Day(last),
                FetchedAt = DateTime.UtcNow,
                AnalyticsStatus = reading.Status,
                AnalyticsMessage = reading.Message,
                DiscoverStatus = clicks.Status,
                DiscoverMessage = clicks.Message,
            };
            if (docs == null) return result;

            result.Truncated = ((int?)((JObject)response)["response"]["numFound"] ?? 0) > docs.Count;
            result.Notes = Join(docs, reading.Notes, clicks.Clicks);
            return result;
        }

        /// <summary>Fechas válidas y ordenadas: sin datos, los últimos 30 días; nunca más de <see cref="MaxDays"/> ni días futuros.</summary>
        internal static (DateTime First, DateTime Last) Range(string from, string to, DateTime nowUtc)
        {
            var today = nowUtc.Date;
            var last = Parse(to) ?? today;
            if (last > today) last = today;
            var first = Parse(from) ?? last.AddDays(-29);
            if (first > last) first = last;
            if ((last - first).Days >= MaxDays) first = last.AddDays(1 - MaxDays);
            return (first, last);
        }

        private static DateTime? Parse(string day) =>
            DateTime.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : (DateTime?)null;

        private static string Day(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        private static TimeZoneInfo Zone(string id)
        {
            try
            {
                return string.IsNullOrWhiteSpace(id) ? TimeZoneInfo.Utc : TimeZoneInfo.FindSystemTimeZoneById(id);
            }
            catch (TimeZoneNotFoundException)
            {
                return TimeZoneInfo.Utc;
            }
        }

        /// <summary>Notas publicadas en los días pedidos (hora local del medio); las programadas para más adelante no cuentan.</summary>
        internal static string Query(DateTime first, DateTime last, TimeZoneInfo zone, DateTime nowUtc)
        {
            string Utc(DateTime local) => TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), zone).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            var start = Utc(first);
            var end = Utc(last.AddDays(1));
            var now = nowUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            var until = string.CompareOrdinal(end, now) > 0 ? now : end;
            return "q=Status:PUBLISHED AND IsDeleted:false AND IsPrivate:false AND PublicationDate:[" + start + " TO " + until + "}"
                + "&fl=Id,Title_en,Nodes_en,Nodes_Id,AuthorName,PublicationDate&sort=PublicationDate desc&rows=" + MaxNotes;
        }

        internal static List<PerformanceNoteDto> Join(JArray docs, Dictionary<int, NoteReadingDto> reading, Dictionary<int, int> clicks)
        {
            var notes = new List<PerformanceNoteDto>(docs.Count);
            foreach (var doc in docs)
            {
                var id = (int?)doc["Id"] ?? 0;
                if (id <= 0) continue;
                var note = new PerformanceNoteDto
                {
                    Id = id,
                    Title = (string)doc["Title_en"] ?? "(sin título)",
                    Authors = Texts(doc["AuthorName"]),
                    Sections = Texts(doc["Nodes_en"]),
                    SectionIds = (doc["Nodes_Id"] as JArray)?.Select(x => (int)x).ToList() ?? new List<int>(),
                    Published = ((DateTime?)doc["PublicationDate"] ?? DateTime.MinValue).ToUniversalTime(),
                };
                if (reading.TryGetValue(id, out var read))
                {
                    note.Channels = read.Views;
                    note.Seconds = (int)Math.Round(read.Seconds);
                }
                if (clicks.TryGetValue(id, out var discover)) note.Discover = discover;
                notes.Add(note);
            }
            return notes;
        }

        private static List<string> Texts(JToken value) =>
            (value as JArray)?.Select(x => ((string)x)?.Trim()).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList() ?? new List<string>();
    }
}
