using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Rino.Dtos.Configuration;
using Rino.Utils.Configuration;

namespace Rino.Utils.Solr
{
    public static class SolrHelper
    {
        private static readonly HttpClient StatusClient = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

        // Un solo cliente para las consultas: reutiliza las conexiones. Abrir una por consulta
        // agota los puertos del contenedor cuando sube el tráfico.
        private static readonly HttpClient QueryClient = new HttpClient(new SocketsHttpHandler
        {
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        });

        /// <summary>Si Solr falla, deja el error en el log y devuelve un objeto vacío.</summary>
        public static async Task<dynamic> ExecuteQuery(SolrCore core, string q, SolrConfig config)
        {
            try
            {
                return await Select(core, q, config);
            }
            catch (System.Exception ex)
            {
                LogFailure(core, ex);
                return JsonConvert.DeserializeObject<dynamic>("{}");
            }
        }

        /// <summary>
        /// Para respuestas que van directo al cliente: si Solr no responde lanza
        /// <see cref="SolrUnavailableException"/>, para no entregar un vacío como si fuera un dato.
        /// Una consulta mal armada (4xx) sigue devolviendo un objeto vacío.
        /// </summary>
        public static async Task<dynamic> ExecuteQueryStrict(SolrCore core, string q, SolrConfig config)
        {
            try
            {
                return await Select(core, q, config);
            }
            catch (System.Exception ex)
            {
                LogFailure(core, ex);

                var status = (ex as HttpRequestException)?.StatusCode;
                if (status >= HttpStatusCode.BadRequest && status < HttpStatusCode.InternalServerError)
                    return JsonConvert.DeserializeObject<dynamic>("{}");

                throw new SolrUnavailableException(ex);
            }
        }

        private static async Task<dynamic> Select(SolrCore core, string q, SolrConfig config)
        {
            var solrCoreUrl = GetCoreUrl(core, config);

            if (string.IsNullOrWhiteSpace(solrCoreUrl) || string.IsNullOrWhiteSpace(q))
                return JsonConvert.DeserializeObject<dynamic>("{}");

            if (q.Contains("wt="))
            {
                q = q.Replace("wt=json", string.Empty).Replace("wt=xml", string.Empty).Replace("wt=python", string.Empty)
                     .Replace("wt=ruby", string.Empty).Replace("wt=php", string.Empty).Replace("wt=csv", string.Empty);
            }

            var address = string.Format("{0}select?{1}&wt=json", solrCoreUrl, q.Replace("?", ""));
            var body = await QueryClient.GetStringAsync(new Uri(address));
            return JsonConvert.DeserializeObject(body);
        }

        private static void LogFailure(SolrCore core, System.Exception ex)
        {
            Console.Error.WriteLine($"Solr {core}: {ex.GetType().Name}: {ex.Message} {ex.InnerException?.Message}");
        }

        public static async Task<dynamic> DataImport(SolrCore core, SolrConfig config, bool isFull = false)
        {
            var solrCoreUrl = GetCoreUrl(core, config);

            if (!string.IsNullOrWhiteSpace(solrCoreUrl))
            {
                if (isFull)
                {
                    var address = string.Format("{0}dataimport?command=full-import", solrCoreUrl);

                    using (var client = new WebClient())
                    {
                        try
                        {
                            var response = await Task.FromResult((client.DownloadString(new Uri(address))));
                            if (response.Contains("<int name=\"status\">0</int>"))
                                return true;
                        }
                        catch (WebException)
                        { }
                        catch (System.Exception)
                        { }
                    }
                }
                else
                {
                    var address = string.Format("{0}dataimport?command=delta-import", solrCoreUrl);

                    using (var client = new WebClient())
                    {
                        try
                        {
                            var response = await Task.FromResult((client.DownloadString(new Uri(address))));
                            if (response.Contains("<int name=\"status\">0</int>"))
                                return true;
                        }
                        catch (WebException)
                        { }
                        catch (System.Exception)
                        { }
                    }
                }
            }

            return false;
        }

        private const int DefaultImportTimeoutMs = 20000;
        private const int DefaultPollMs = 250;

        public static async Task<bool> DataImportAndWait(SolrCore core, SolrConfig config, bool isFull = false, int timeoutMs = DefaultImportTimeoutMs)
        {
            var solrCoreUrl = GetCoreUrl(core, config);
            if (string.IsNullOrWhiteSpace(solrCoreUrl))
                return false;

            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);

            if (!await WaitForImportIdle(core, config, RemainingMs(deadline)))
                return false;

            var imported = await DataImport(core, config, isFull);
            if (imported != true)
                return false;

            return await WaitForImportIdle(core, config, RemainingMs(deadline));
        }

        public static async Task<bool> WaitForImportIdle(SolrCore core, SolrConfig config, int timeoutMs = DefaultImportTimeoutMs, int pollMs = DefaultPollMs)
        {
            var solrCoreUrl = GetCoreUrl(core, config);
            if (string.IsNullOrWhiteSpace(solrCoreUrl))
                return false;

            var address = string.Format("{0}dataimport?command=status&wt=json", solrCoreUrl);
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);

            while (true)
            {
                try
                {
                    var body = await StatusClient.GetStringAsync(address);
                    var status = JObject.Parse(body).Value<string>("status");

                    if (!string.Equals(status, "busy", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                catch (System.Exception)
                {
                    return false;
                }

                if (DateTime.UtcNow >= deadline)
                    return false;

                await Task.Delay(Math.Min(pollMs, Math.Max(1, RemainingMs(deadline))));
            }
        }

        private static int RemainingMs(DateTime deadline)
        {
            var remaining = (deadline - DateTime.UtcNow).TotalMilliseconds;
            return remaining <= 0 ? 0 : (int)remaining;
        }

        public static async Task<dynamic> DeleteDocumentById(SolrCore core, int id, SolrConfig config)
        {
            var solrCoreUrl = GetCoreUrl(core, config);

            if (!string.IsNullOrWhiteSpace(solrCoreUrl))
            {
                var address = string.Format("{0}update?stream.body=<delete><query>Id:{1}</query></delete>&commit=true", solrCoreUrl, id);

                using (var client = new WebClient())
                {
                    try
                    {
                        var response = await Task.FromResult((client.DownloadString(new Uri(address))));
                        if (response.Contains("<int name=\"status\">0</int>"))
                            return true;
                    }
                    catch (WebException)
                    { }
                    catch (System.Exception)
                    { }
                }
            }

            return false;
        }

        public static async Task<dynamic> DeleteDocumentByQuery(SolrCore core, string q, SolrConfig config)
        {
            var solrCoreUrl = GetCoreUrl(core, config);

            if (!string.IsNullOrWhiteSpace(solrCoreUrl))
            {
                var address = string.Format("{0}update?stream.body=<delete><query>{1}</query></delete>&commit=true", solrCoreUrl, q);

                using (var client = new WebClient())
                {
                    try
                    {
                        var response = await Task.FromResult((client.DownloadString(new Uri(address))));
                        if (response.Contains("<int name=\"status\">0</int>"))
                            return true;
                    }
                    catch (WebException)
                    { }
                    catch (System.Exception)
                    { }
                }
            }

            return false;
        }

        public static async Task<dynamic> DeleteAllDocuments(SolrCore core, SolrConfig config)
        {
            var solrCoreUrl = GetCoreUrl(core,config);

            if (!string.IsNullOrWhiteSpace(solrCoreUrl))
            {
                var address = string.Format("{0}update?stream.body=<delete><query>*:*</query></delete>&commit=true", solrCoreUrl);

                using (var client = new WebClient())
                {
                    try
                    {
                        var response = await Task.FromResult((client.DownloadString(new Uri(address))));
                        if (response.Contains("<int name=\"status\">0</int>"))
                            return true;
                    }
                    catch (WebException)
                    { }
                    catch (System.Exception)
                    { }
                }
            }

            return false;
        }

        public static async Task<bool> AddLayoutInstanceByNode(SolrCore core, object obj, SolrConfig config)
        {
            var solrCoreUrl = GetCoreUrl(core, config);

            if (!string.IsNullOrWhiteSpace(solrCoreUrl))
            {
                var address = string.Format("{0}update?commit=true", solrCoreUrl);

                using (var client = new HttpClient())
                {
                    try
                    {

                        var json = JsonConvert.SerializeObject(obj, new Newtonsoft.Json.Converters.IsoDateTimeConverter() { DateTimeFormat = "yyyy-MM-ddTHH:mm:ssZ" });
                        var stringContent = new StringContent(json, Encoding.UTF8, "application/json");

                        var result = await client.PostAsync(address, stringContent);

                        if (result.IsSuccessStatusCode)
                            return true;
                    }
                    catch (WebException)
                    { }
                    catch (System.Exception)
                    { }
                }
            }

            return false;
        }

        public static async Task<dynamic> GetLayoutInstanceByNodeId(int? nodeId, SolrConfig config)
        {
            var solrCoreUrl = GetCoreUrl(SolrCore.LAYOUTINSTANCEBYNODE, config);

            if (!string.IsNullOrWhiteSpace(solrCoreUrl) && nodeId != null)
            {
                string address = string.Format("{0}select?q=NodeId:{1}&wt=json", solrCoreUrl, nodeId);

                using (var client = new WebClient() { Encoding = Encoding.UTF8 })
                {
                    try
                    {
                        var result = await Task.FromResult(client.DownloadString(new Uri(address)));
                        return JsonConvert.DeserializeObject(result.ToString());
                    }
                    catch (WebException)
                    { }
                    catch (System.Exception)
                    { }
                }
            }

            return await Task.FromResult(JsonConvert.DeserializeObject<dynamic>("{}"));
        }

        private static string GetCoreUrl(SolrCore core, SolrConfig config)
        {
            switch (core)
            {
                case SolrCore.AUTHOR: return $"{config.Url}{config.SolrCore.Author}/";
                case SolrCore.CATEGORY: return $"{config.Url}{config.SolrCore.Category}/";
                case SolrCore.GALLERY: return $"{config.Url}{config.SolrCore.Gallery}/";
                case SolrCore.KEYWORD: return $"{config.Url}{config.SolrCore.Keywords}/";
                case SolrCore.LAYOUT: return $"{config.Url}{config.SolrCore.Layout}/";
                case SolrCore.LAYOUTINSTANCE: return $"{config.Url}{config.SolrCore.LayoutInstance}/";
                case SolrCore.LAYOUTINSTANCEBYNODE: return $"{config.Url}{config.SolrCore.LayoutInstanceByNode}/";
                case SolrCore.MEDIA: return $"{config.Url}{config.SolrCore.Media}/";
                case SolrCore.NEWS: return $"{config.Url}{config.SolrCore.News}/";
                case SolrCore.PAGE: return $"{config.Url}{config.SolrCore.Pages}/";
                case SolrCore.NODE: return $"{config.Url}{config.SolrCore.Node}/";
                case SolrCore.USER: return $"{config.Url}{config.SolrCore.User}/";
                case SolrCore.PROGRAMMINGGUIDE: return $"{config.Url}{config.SolrCore.ProgrammingGuide}/";
                case SolrCore.CHANNEL: return $"{config.Url}{config.SolrCore.Channel}/";
                case SolrCore.URLREDIRECT: return $"{config.Url}{config.SolrCore.URLRedirect}/";
                case SolrCore.THEME: return $"{config.Url}{config.SolrCore.Theme}/";
                case SolrCore.WIDGET: return $"{config.Url}{config.SolrCore.Widget}/";
                case SolrCore.PRINTEDITION: return $"{config.Url}{config.SolrCore.PrintEdition}/";
                case SolrCore.SETTINGSCORE: return $"{config.Url}{config.SolrCore.SettingsCore}/";
                case SolrCore.MENU: return $"{config.Url}{config.SolrCore.Menu}/";
            }

            return string.Empty;
        }
    }

    public class SolrUnavailableException : System.Exception
    {
        public SolrUnavailableException(System.Exception inner) : base("El buscador no está disponible.", inner) { }
    }

    public enum SolrCore
    {
        AUTHOR,
        CATEGORY,
        GALLERY,
        KEYWORD,
        LAYOUT,
        LAYOUTINSTANCE,
        LAYOUTINSTANCEBYNODE,
        MEDIA,
        PRINTEDITION,
        NEWS,
        PAGE,
        NODE,
        USER,
        PROGRAMMINGGUIDE,
        CHANNEL,
        URLREDIRECT,
        THEME,
        WIDGET,
        ACCESSTYPE,
        SETTINGSCORE,
        MENU
    }
}
