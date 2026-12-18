using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Rino.Dtos.Configuration
{
    public class AppSettings
    {
        public StructureJson StructureJson { get; set; }
        public Content Content { get; set; }
        public SolrConfig Solr { get; set; }
        public SMTP Smtp { get; set; }
        public Mail Mail { get; set; }
        public Resend Resend { get; set; }
        public Sitemap Sitemap { get; set; }
        public Weather Weather { get; set; }
        public Jwt Jwt { get; set; }
        public MediaSettings Media { get; set; }
        public Admin Admin { get; set; }
        public AmazonS3 AmazonS3 { get; set; }
        public TokenSettings TokenSettings { get; set; }
        public MongoDb MongoDb { get; set; }
        public NewsHistorySettings NewsHistory { get; set; } = new NewsHistorySettings();
        public MobileApp MobileApp { get; set; }
        public SyncLayout SyncLayout { get; set; }
        public CacheInvalidation CacheInvalidation { get; set; }
        public TrendsSettings Trends { get; set; }
        public SearchConsoleSettings SearchConsole { get; set; }
        public AnalyticsSettings Analytics { get; set; }
    }

    /// <summary>
    /// Rendimiento en Google Discover (clics, impresiones y CTR por nota), leído de la API de Search Console con una
    /// cuenta de servicio. Sin CredentialsPath o SiteUrl la función queda apagada y el admin oculta la tarjeta.
    /// La llave JSON NO va en el repo: se guarda fuera y acá solo va su ruta (user-secrets en local,
    /// variables appSettings__SearchConsole__* en el servidor).
    /// </summary>
    public class SearchConsoleSettings
    {
        /// <summary>Ruta del archivo JSON de la cuenta de servicio.</summary>
        public string CredentialsPath { get; set; }
        /// <summary>Propiedad tal como figura en Search Console: "https://www.teletica.com/" o "sc-domain:teletica.com".</summary>
        public string SiteUrl { get; set; }
        /// <summary>Período por defecto, en días.</summary>
        public int Days { get; set; } = 7;
        public int RowLimit { get; set; } = 100;
        /// <summary>Search Console no cobra ni limita a este ritmo, pero los datos cambian poco: una hora alcanza.</summary>
        public int CacheMinutes { get; set; } = 60;
    }

    /// <summary>
    /// Lecturas en tiempo real de Google Analytics 4 ("Lo que se lee ahora"). Usa el mismo archivo de credenciales que Search Console
    /// (SearchConsole:CredentialsPath), que tiene que haberse autorizado también con el permiso de lectura de Analytics.
    /// Sin PropertyId la función queda apagada y el admin oculta la tarjeta.
    /// </summary>
    public class AnalyticsSettings
    {
        /// <summary>ID numérico de la propiedad GA4 (Administrar → Detalles de la propiedad), sin el prefijo "properties/".</summary>
        public string PropertyId { get; set; }
        /// <summary>La lectura cambia segundo a segundo, pero Google limita las consultas en tiempo real: con 30 segundos sobra.</summary>
        public int CacheSeconds { get; set; } = 30;
        /// <summary>Origen del tráfico y horas de lectura (períodos de días): los datos cambian despacio, 15 minutos alcanzan.</summary>
        public int ReportCacheMinutes { get; set; } = 15;
    }

    /// <summary>
    /// Tendencias de Google en el inicio del admin. Sin SerpApiKey se usa solo el RSS gratuito (10 tendencias).
    /// La clave NO va en appsettings.json (se versiona): en local va en user-secrets (appSettings:Trends:SerpApiKey)
    /// y en el servidor en la variable de entorno appSettings__Trends__SerpApiKey.
    /// </summary>
    public class TrendsSettings
    {
        public string SerpApiKey { get; set; }
        /// <summary>Horas locales (hora de Costa Rica) en que se actualiza la lista completa. Una consulta por horario.</summary>
        public string RefreshHours { get; set; } = "6,10,14,18,22";
        /// <summary>Diferencia con UTC de esas horas. Costa Rica no tiene horario de verano: -6.</summary>
        public int UtcOffsetHours { get; set; } = -6;
        /// <summary>Tope de seguridad de consultas por día y por mes (el plan Free de SerpApi da 250 al mes).</summary>
        public int DailyLimit { get; set; } = 6;
        public int MonthlyLimit { get; set; } = 150;
        /// <summary>Carpeta donde se guarda la última lista y los contadores, para que reiniciar no gaste consultas.</summary>
        public string StoragePath { get; set; }
    }

    public class CacheInvalidation
    {
        /// <summary>
        /// Cada instancia de Next. A todas se les pide vencer la memoria y regenerar ISR; deben ser
        /// direcciones directas a cada nodo, no la URL pública que pasa por el balanceador.
        /// </summary>
        public List<string> Nodes { get; set; }
        /// <summary>Configuración vieja: se usa si Nodes no está definido.</summary>
        public List<string> Instances { get; set; }
        public string Url { get; set; }
        public string Token { get; set; }
        public string Endpoint { get; set; }
        /// <summary>Configuración vieja: se usa si Cdn no está definido.</summary>
        public bool? PurgeCdn { get; set; }
        public CacheInvalidationCdn Cdn { get; set; }
        public int? MaxAttempts { get; set; }
        public string SecretCacheKey { get; set; }
        public CacheInvalidationQueue Queue { get; set; }
        /// <summary>Purga de imágenes que se pisan con la misma URL (recorte en el admin).</summary>
        public CacheInvalidationImages Images { get; set; }
    }

    public class CacheInvalidationImages
    {
        /// <summary>false para no avisar al front después de un recorte. Por defecto true.</summary>
        public bool? Enabled { get; set; }
        /// <summary>
        /// Purgar Cloudflare (zona de las imágenes y zona del sitio). Por defecto true, aparte de Cdn.Enabled:
        /// así se puede purgar imágenes en un entorno que todavía no purga páginas.
        /// </summary>
        public bool? PurgeCdn { get; set; }
        /// <summary>Por defecto /api/ops/image-cache-refresh.</summary>
        public string Endpoint { get; set; }
    }

    public class CacheInvalidationCdn
    {
        /// <summary>false para clientes sin CDN.</summary>
        public bool? Enabled { get; set; }
        /// <summary>
        /// Front que purga el CDN (tiene el token de Cloudflare). Vacío o igual al último nodo: la
        /// purga viaja en la llamada a ese nodo. Otra URL: llamada aparte que solo purga el CDN.
        /// </summary>
        public string Url { get; set; }
    }

    public class CacheInvalidationQueue
    {
        public int? MaxAttempts { get; set; }
        public int? StuckMinutes { get; set; }
        public int? RetentionDays { get; set; }
        public int? SchemaRetryMinutes { get; set; }
    }

    public class MobileApp
    {
        public string VersionRequiredAndroid { get; set; }
        public string VersionRequiredIos { get; set; }
    }
    public class Admin
    {
        public string ConfirmUserRequestFEUrl { get; set; }
        public string ConfirmUserRequestUrl { get; set; }
        public string ResetPasswordRequestUrl { get; set; }
    }

    public class Weather
    {
        public string AllowCities { get; set; }
        public string Url { get; set; }
        public string Key { get; set; }
        public string AllowCitiesIds { get; set; }
        public string ImageUrl { get; set; }
    }

    public class StructureJson
    {
        public string Path { get; set; }
    }

    public class Sitemap
    {
        public string FolderPath { get; set; }
    }

    public class SyncLayout
    {
        public string Url { get; set; }
        public int TimeInMinutes { get; set; }
        public string Token { get; set; }
    }

    public class Content
    {
        public string ImageUrl { get; set; }
        public string FrontendUrl { get; set; }
        public string AdminUrl { get; set; }
        public string ApiBackendUrl { get; set; }
        public string TimeZone { get; set; }
    }

    public class AmazonS3
    {
        public string BucketName { get; set; }
        public string AccessKeyId { get; set; }
        public string SecretAccessKey { get; set; }
        public string S3ProductionUrl { get; set; }
        public string Region { get; set; }
        public bool ForcePathStyle { get; set; } = true;
        public bool UsePublicReadAcl { get; set; } = true;
        public bool DisablePayloadSigning { get; set; }
    }

    public class SolrConfig
    {
        public string Url { get; set; }
        public SolrCore SolrCore { get; set; }
        public string LayoutInstanceByNodeSecurityToken { get; set; }

    }

    public class SolrCore
    {
        public string Author { get; set; }
        public string Category { get; set; }
        public string Gallery { get; set; }
        public string Keywords { get; set; }
        public string Layout { get; set; }
        public string LayoutInstance { get; set; }
        public string LayoutInstanceByNode { get; set; }
        public string Media { get; set; }
        public string News { get; set; }
        public string Pages { get; set; }
        public string Node { get; set; }
        public string User { get; set; }
        public string ProgrammingGuide { get; set; }
        public string URLRedirect { get; set; }
        public string Channel { get; set; }
        public string Theme { get; set; }
        public string Widget { get; set; }
        public string PrintEdition { get; set; }
        public string SettingsCore { get; set; }
        public string Menu { get; set; }
    }

    public class SMTP
    {
        public int Port { get; set; }
        public string Host { get; set; }
        public bool EnableSsl { get; set; }
        public string UserName { get; set; }
        public string Password { get; set; }
        public bool UseDefaultCredentials { get; set; }
        public string FromAddress { get; set; }
        public string FromDisplayName { get; set; }
        public bool EnableEmailNotifications { get; set; }
        public string EnableEmailAddresses { get; set; }
        public string EmailTemplateLocation { get; set; }
    }

    public class Mail
    {
        public string Provider { get; set; }
    }

    public class Resend
    {
        public string ApiKey { get; set; }
        public string FromAddress { get; set; }
        public string FromDisplayName { get; set; }
    }

    public class MediaSettings
    {
        public bool RemoveAfterUpload { get; set; }
        public Sizes Sizes { get; set; }
        public Profile Profile { get; set; }
        public FileUpload FileUpload { get; set; }
        public Youtube Youtube { get; set; }
        public DailyMotion DailyMotion { get; set; }
        public Kaltura Kaltura { get; set; }
        public SoundCloud SoundCloud { get; set; }
        public Facebook Facebook { get; set; }
    }

    public class Jwt
    {
        public string Key { get; set; }
        public string Issuer { get; set; }
        public string SecretKey { get; set; }
        public int ExpiryDays { get; set; }
    }

    public class Size1
    {
        public int Width { get; set; }
        public int Height { get; set; }
    }

    public class Size2
    {
        public int Width { get; set; }
        public int Height { get; set; }
    }

    public class Size3
    {
        public int Width { get; set; }
        public int Height { get; set; }
    }

    public class Size4
    {
        public int Width { get; set; }
        public int Height { get; set; }
    }

    public class Size5
    {
        public int Width { get; set; }
        public int Height { get; set; }
    }

    public class Sizes
    {
        public string FolderPath { get; set; }
        public string FolderName { get; set; }
        public string OriginalFolderName { get; set; }
        public string ThumbsFileFolder { get; set; }
        public Size1 Size1 { get; set; }
        public Size2 Size2 { get; set; }
        public Size3 Size3 { get; set; }
        public Size4 Size4 { get; set; }
        public Size5 Size5 { get; set; }
        public Size5 Size6 { get; set; }
    }

    public class Profile
    {
        public string FolderPath { get; set; }
        public string FolderName { get; set; }
        public string ContentTypeAllowed { get; set; }
        public double MaxContentLength { get; set; }
    }

    public class FileUpload
    {
        public string FolderPath { get; set; }
        public string FolderName { get; set; }
        public string PrintEditionFolderName { get; set; }
        public int ImageQuality { get; set; }
        public string ContentTypeAllowed { get; set; }
        public int FileSizeBytes { get; set; }
    }

    public class Youtube
    {
        public string ImageUrl { get; set; }
        public string EmbedUrl { get; set; }
    }

    public class DailyMotion
    {
        public string ImageUrl { get; set; }
        public string EmbedUrl { get; set; }
    }

    public class Kaltura
    {
        public string ImageUrl { get; set; }
        public string EmbedUrl { get; set; }
    }

    public class SoundCloud
    {
        public string ImageUrl { get; set; }
        public string ImageSaveUrl { get; set; }
    }

    public class Facebook
    {
        public string EmbedUrl { get; set; }
        public string AppSecret { get; set; }
        public string AccessToken { get; set; }
    }

    public class TokenSettings
    {
        public int UserConfirmationDuration { get; set; }
        public int ResetPasswordDuration { get; set; }
    }
    public class MongoDb
    {
        public string ConnectionString { get; set; }
        public string GetMostReadExclude { get; set; }
        public string DatabaseName { get; set; }
        public string NameCollectionAssetsViewCount { get; set; }
        public string NameCollectionNewsViewStats { get; set; }
    }

    /// <summary>
    /// Historial de versiones de las notas. Cada guardado queda como una versión comprimida en Mongo (misma conexión que
    /// <see cref="MongoDb"/>, pero otra base, para poder borrarla sin tocar nada más). Apagado por defecto: cada cliente
    /// lo activa con <c>appSettings__newsHistory__enabled=true</c>. No entra en el respaldo de SQL.
    /// </summary>
    public class NewsHistorySettings
    {
        public bool Enabled { get; set; }
        /// <summary>Cuánto se conserva cada versión.</summary>
        public int RetentionDays { get; set; } = 365;
        public string DatabaseName { get; set; } = "cmsversions";
        public string CollectionName { get; set; } = "newsversions";
    }
}
