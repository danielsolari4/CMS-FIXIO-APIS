using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;
using Newtonsoft.Json;
using Rino.Dtos;
using Rino.Dtos.Configuration;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Rino.Managers
{
    public interface INewsHistoryManager
    {
        /// <summary>Apagado por defecto: cada cliente lo activa en su configuración.</summary>
        bool Enabled { get; }

        /// <summary>
        /// Anota la nota tal como quedó guardada. Escribe en segundo plano y nunca falla: si Mongo no responde,
        /// el guardado de la nota sigue igual y solo queda un aviso en el log.
        /// </summary>
        void Save(NewsDto news, string user);

        Task<NewsVersionListDto> ListAsync(NewsVersionQueryDto query);
        Task<List<string>> StatusesAsync(int newsId);
        Task<NewsVersionDetailDto> GetAsync(string id);
    }

    public class NewsHistoryManager : INewsHistoryManager
    {
        // Si Mongo no contesta, se deja de intentar un rato en vez de acumular escrituras colgadas.
        private static readonly TimeSpan PauseAfterFailure = TimeSpan.FromSeconds(60);
        // Mongo no admite documentos de más de 16 MB.
        private const int MaxCompressedBytes = 12 * 1024 * 1024;

        private static readonly SemaphoreSlim InitLock = new SemaphoreSlim(1, 1);
        private static IMongoCollection<BsonDocument> _collection;
        private static long _pausedUntilTicks;

        private readonly AppSettings _settings;
        private readonly ILogger<NewsHistoryManager> _logger;

        public NewsHistoryManager(AppSettings settings, ILogger<NewsHistoryManager> logger)
        {
            _settings = settings;
            _logger = logger;
        }

        public bool Enabled =>
            _settings?.NewsHistory?.Enabled == true &&
            !string.IsNullOrWhiteSpace(_settings.MongoDb?.ConnectionString);

        public void Save(NewsDto news, string user)
        {
            if (!Enabled || news == null || news.Id <= 0)
                return;

            // Se serializa acá, en el hilo de la petición: después la nota puede cambiar.
            string json;
            try
            {
                json = JsonConvert.SerializeObject(news);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "No se pudo serializar la versión de la nota {NewsId}", news.Id);
                return;
            }

            var id = news.Id;
            var title = news.Content?.FirstOrDefault()?.Title ?? string.Empty;
            var status = news.Status ?? string.Empty;
            _ = Task.Run(() => WriteAsync(id, title, status, user ?? string.Empty, json));
        }

        public async Task WriteAsync(int newsId, string title, string status, string user, string json)
        {
            if (DateTime.UtcNow.Ticks < Interlocked.Read(ref _pausedUntilTicks))
                return;

            try
            {
                var collection = await GetCollectionAsync();
                var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));

                // Guardar sin cambiar nada no genera una versión nueva.
                var last = await collection
                    .Find(Builders<BsonDocument>.Filter.Eq("newsId", newsId))
                    .Sort(Builders<BsonDocument>.Sort.Descending("savedAt"))
                    .Project<BsonDocument>(Builders<BsonDocument>.Projection.Include("hash"))
                    .Limit(1)
                    .FirstOrDefaultAsync();
                if (last != null && last.GetValue("hash", BsonNull.Value) == hash)
                    return;

                var data = Compress(json);
                if (data.Length > MaxCompressedBytes)
                {
                    _logger.LogWarning("La versión de la nota {NewsId} pesa {Bytes} bytes comprimida: no se guarda", newsId, data.Length);
                    return;
                }

                var now = DateTime.UtcNow;
                var retentionDays = Math.Max(1, _settings.NewsHistory.RetentionDays);
                await collection.InsertOneAsync(new BsonDocument
                {
                    { "newsId", newsId },
                    { "title", Trim(title, 1000) },
                    { "status", Trim(status, 50) },
                    { "user", Trim(user, 200) },
                    { "savedAt", now },
                    // El índice con vencimiento borra cada versión sola cuando llega esta fecha.
                    { "expireAt", now.AddDays(retentionDays) },
                    { "hash", hash },
                    { "data", new BsonBinaryData(data) }
                });
            }
            catch (Exception ex)
            {
                Interlocked.Exchange(ref _pausedUntilTicks, DateTime.UtcNow.Add(PauseAfterFailure).Ticks);
                _logger.LogWarning(ex, "No se pudo guardar la versión de la nota {NewsId} (se reintenta en {Seconds} s)", newsId, (int)PauseAfterFailure.TotalSeconds);
            }
        }

        public async Task<NewsVersionListDto> ListAsync(NewsVersionQueryDto query)
        {
            var collection = await GetCollectionAsync();
            var f = Builders<BsonDocument>.Filter;
            var filter = f.Eq("newsId", query.NewsId);

            if (!string.IsNullOrWhiteSpace(query.Status))
                filter &= f.Eq("status", query.Status);

            foreach (var word in (query.Search ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries))
                filter &= f.Regex("title", new BsonRegularExpression(Regex.Escape(word), "i"));

            if (query.From.HasValue)
                filter &= f.Gte("savedAt", query.From.Value.Date);
            if (query.To.HasValue)
                filter &= f.Lt("savedAt", query.To.Value.Date.AddDays(1));

            var s = Builders<BsonDocument>.Sort;
            var byDate = query.Descending ? s.Descending("savedAt") : s.Ascending("savedAt");
            var sort = string.Equals(query.Sort, "Title", StringComparison.OrdinalIgnoreCase)
                ? s.Combine(query.Descending ? s.Descending("title") : s.Ascending("title"), s.Descending("savedAt"))
                : byDate;

            var pageSize = Math.Clamp(query.PageSize, 1, 100);
            var total = await collection.CountDocumentsAsync(filter);
            var docs = await collection
                .Find(filter)
                .Sort(sort)
                .Skip(Math.Max(0, query.Page) * pageSize)
                .Limit(pageSize)
                .Project<BsonDocument>(Builders<BsonDocument>.Projection.Exclude("data").Exclude("hash").Exclude("expireAt"))
                .ToListAsync();

            return new NewsVersionListDto
            {
                Total = total,
                Rows = docs.Select(d => new NewsVersionRowDto
                {
                    Id = d["_id"].AsObjectId.ToString(),
                    NewsId = d.GetValue("newsId", 0).ToInt32(),
                    Title = Str(d, "title"),
                    Status = Str(d, "status"),
                    LastModificationUser = Str(d, "user"),
                    LastModificationDate = DateTime.SpecifyKind(d["savedAt"].ToUniversalTime(), DateTimeKind.Utc)
                }).ToList()
            };
        }

        public async Task<List<string>> StatusesAsync(int newsId)
        {
            var collection = await GetCollectionAsync();
            var values = await collection
                .Distinct<string>("status", Builders<BsonDocument>.Filter.Eq("newsId", newsId))
                .ToListAsync();
            return values.Where(v => !string.IsNullOrWhiteSpace(v)).OrderBy(v => v).ToList();
        }

        public async Task<NewsVersionDetailDto> GetAsync(string id)
        {
            if (!ObjectId.TryParse(id, out var objectId))
                return null;

            var collection = await GetCollectionAsync();
            var doc = await collection
                .Find(Builders<BsonDocument>.Filter.Eq("_id", objectId))
                .Project<BsonDocument>(Builders<BsonDocument>.Projection.Include("newsId").Include("data"))
                .FirstOrDefaultAsync();
            if (doc == null)
                return null;

            return new NewsVersionDetailDto
            {
                Id = id,
                NewsId = doc.GetValue("newsId", 0).ToInt32(),
                Content = Decompress(doc["data"].AsBsonBinaryData.Bytes)
            };
        }

        private async Task<IMongoCollection<BsonDocument>> GetCollectionAsync()
        {
            if (_collection != null)
                return _collection;

            await InitLock.WaitAsync();
            try
            {
                if (_collection != null)
                    return _collection;

                var mongo = MongoClientSettings.FromConnectionString(_settings.MongoDb.ConnectionString);
                // El default es 30 s: con Mongo caído cada pantalla del historial quedaba colgada ese tiempo.
                mongo.ServerSelectionTimeout = TimeSpan.FromSeconds(3);

                var history = _settings.NewsHistory;
                var collection = new MongoClient(mongo)
                    .GetDatabase(history.DatabaseName)
                    .GetCollection<BsonDocument>(history.CollectionName);

                var keys = Builders<BsonDocument>.IndexKeys;
                await collection.Indexes.CreateManyAsync(new[]
                {
                    new CreateIndexModel<BsonDocument>(keys.Ascending("newsId").Descending("savedAt")),
                    new CreateIndexModel<BsonDocument>(keys.Ascending("expireAt"), new CreateIndexOptions { ExpireAfter = TimeSpan.Zero })
                });

                _collection = collection;
                return collection;
            }
            finally
            {
                InitLock.Release();
            }
        }

        private static string Str(BsonDocument d, string key)
            => d.TryGetValue(key, out var v) && !v.IsBsonNull ? v.ToString() : string.Empty;

        private static string Trim(string value, int max)
            => string.IsNullOrEmpty(value) || value.Length <= max ? value ?? string.Empty : value.Substring(0, max);

        private static byte[] Compress(string text)
        {
            var raw = Encoding.UTF8.GetBytes(text);
            using var output = new MemoryStream();
            using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
                gzip.Write(raw, 0, raw.Length);
            return output.ToArray();
        }

        private static string Decompress(byte[] bytes)
        {
            using var input = new MemoryStream(bytes);
            using var gzip = new GZipStream(input, CompressionMode.Decompress);
            using var reader = new StreamReader(gzip, Encoding.UTF8);
            return reader.ReadToEnd();
        }
    }
}
