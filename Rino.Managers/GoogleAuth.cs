using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace Rino.Managers
{
    /// <summary>Fallo de autenticación con Google. El mensaje es apto para mostrar: nunca lleva la llave ni rutas del servidor.</summary>
    internal class GoogleAuthException : System.Exception
    {
        public GoogleAuthException(string message) : base(message) { }
    }

    /// <summary>
    /// Token de acceso de Google para leer Search Console y Analytics con el mismo archivo de credenciales. Sin librerías de Google.
    /// Dos formatos de archivo: usuario autorizado (client_id, client_secret, refresh_token: la sesión de un propietario;
    /// los permisos son los que se aceptaron al autorizar) o cuenta de servicio (client_email, private_key: se firma un JWT RS256).
    /// </summary>
    internal static class GoogleAuth
    {
        internal const string TokenUrl = "https://oauth2.googleapis.com/token";
        internal const string SearchConsoleScope = "https://www.googleapis.com/auth/webmasters.readonly";
        internal const string AnalyticsScope = "https://www.googleapis.com/auth/analytics.readonly";

        private class CachedToken
        {
            public string Value;
            public DateTime ExpiresUtc;
        }

        private static readonly ConcurrentDictionary<string, CachedToken> Tokens = new ConcurrentDictionary<string, CachedToken>();
        private static readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);

        /// <summary>Token vigente para el archivo de credenciales; se renueva con un minuto de margen.</summary>
        internal static async Task<string> GetToken(HttpClient http, string credentialsPath)
        {
            if (Tokens.TryGetValue(credentialsPath, out var cached) && DateTime.UtcNow < cached.ExpiresUtc - TimeSpan.FromMinutes(1))
                return cached.Value;

            await Gate.WaitAsync();
            try
            {
                if (Tokens.TryGetValue(credentialsPath, out cached) && DateTime.UtcNow < cached.ExpiresUtc - TimeSpan.FromMinutes(1))
                    return cached.Value;

                if (!File.Exists(credentialsPath))
                    throw new GoogleAuthException("No se encontró el archivo de credenciales de Google.");

                var key = JObject.Parse(File.ReadAllText(credentialsPath));

                Dictionary<string, string> form;
                var refreshToken = (string)key["refresh_token"];
                if (!string.IsNullOrWhiteSpace(refreshToken))
                {
                    var clientId = (string)key["client_id"];
                    var clientSecret = (string)key["client_secret"];
                    if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret))
                        throw new GoogleAuthException("El archivo de credenciales no tiene client_id o client_secret.");
                    form = new Dictionary<string, string>
                    {
                        ["grant_type"] = "refresh_token",
                        ["client_id"] = clientId,
                        ["client_secret"] = clientSecret,
                        ["refresh_token"] = refreshToken,
                    };
                }
                else
                {
                    var email = (string)key["client_email"];
                    var pem = (string)key["private_key"];
                    if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(pem))
                        throw new GoogleAuthException("El archivo de credenciales no es de una cuenta de servicio ni de un usuario autorizado.");
                    form = new Dictionary<string, string>
                    {
                        ["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer",
                        ["assertion"] = BuildAssertion(email, pem, DateTime.UtcNow, SearchConsoleScope + " " + AnalyticsScope),
                    };
                }

                using (var content = new FormUrlEncodedContent(form))
                using (var response = await http.PostAsync(TokenUrl, content))
                {
                    var text = await response.Content.ReadAsStringAsync();
                    if (!response.IsSuccessStatusCode)
                        throw new GoogleAuthException(GoogleError("Google (autenticación)", (int)response.StatusCode, text));

                    var json = JObject.Parse(text);
                    var token = (string)json["access_token"];
                    if (string.IsNullOrEmpty(token)) throw new GoogleAuthException("Google no entregó un token de acceso.");
                    Tokens[credentialsPath] = new CachedToken { Value = token, ExpiresUtc = DateTime.UtcNow + TimeSpan.FromSeconds((int?)json["expires_in"] ?? 3600) };
                    return token;
                }
            }
            finally
            {
                Gate.Release();
            }
        }

        /// <summary>"Quién respondió N: motivo", con el motivo recortado y sin saltos de línea.</summary>
        internal static string GoogleError(string who, int status, string body)
        {
            string detail = null;
            try
            {
                var json = JObject.Parse(body);
                detail = (string)json["error"]?["message"] ?? (string)json["error_description"] ?? (json["error"]?.Type == JTokenType.String ? (string)json["error"] : null);
            }
            catch (System.Exception) { /* cuerpo que no es JSON: se informa solo el código */ }

            detail = detail?.Replace('\n', ' ').Trim();
            if (detail != null && detail.Length > 200) detail = detail.Substring(0, 200);
            return $"{who} respondió {status}" + (string.IsNullOrEmpty(detail) ? "." : ": " + detail);
        }

        /// <summary>JWT RS256 de la cuenta de servicio, como lo pide Google: header.claims.firma en Base64Url.</summary>
        internal static string BuildAssertion(string clientEmail, string privateKeyPem, DateTime nowUtc, string scope)
        {
            var iat = new DateTimeOffset(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc)).ToUnixTimeSeconds();
            var header = new JObject { ["alg"] = "RS256", ["typ"] = "JWT" };
            var claims = new JObject
            {
                ["iss"] = clientEmail,
                ["scope"] = scope,
                ["aud"] = TokenUrl,
                ["iat"] = iat,
                ["exp"] = iat + 3600,
            };

            var signingInput = Base64Url(Encoding.UTF8.GetBytes(header.ToString(Newtonsoft.Json.Formatting.None)))
                               + "." + Base64Url(Encoding.UTF8.GetBytes(claims.ToString(Newtonsoft.Json.Formatting.None)));

            using (var rsa = RSA.Create())
            {
                rsa.ImportFromPem(privateKeyPem);
                var signature = rsa.SignData(Encoding.ASCII.GetBytes(signingInput), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                return signingInput + "." + Base64Url(signature);
            }
        }

        private static string Base64Url(byte[] bytes) =>
            Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
