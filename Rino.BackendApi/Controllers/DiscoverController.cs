using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Rino.Managers;

namespace Rino.BackendApi.Controllers
{
    /// <summary>
    /// Rendimiento en Google Discover (Search Console). Igual que Trends: basta con tener sesión, y el esquema JWT se pide
    /// de forma explícita porque AddIdentity deja la cookie como esquema por defecto.
    /// </summary>
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
    [Route("api/Discover")]
    public class DiscoverController : BaseApiController
    {
        private readonly IDiscoverManager _discoverManager;

        public DiscoverController(IDiscoverManager discoverManager)
        {
            _discoverManager = discoverManager;
        }

        /// <summary>Los últimos <paramref name="days"/> días (1 a 28; por defecto, el de la configuración). <paramref name="source"/>: discover (por defecto), news o web.</summary>
        [HttpGet]
        public async Task<IActionResult> Get(int? days = null, string source = null)
        {
            return await TryJsonResultAsync(async () => Ok(CMSResponse(await _discoverManager.GetPerformance(days, source))));
        }

        /// <summary>Páginas con clics desde la Búsqueda de Google (hasta 500), para encontrar notas viejas que siguen trayendo lectores.</summary>
        [HttpGet("Pages")]
        public async Task<IActionResult> Pages(int? days = null)
        {
            return await TryJsonResultAsync(async () => Ok(CMSResponse(await _discoverManager.GetPages(days))));
        }

        /// <summary>Búsquedas de Google que llevan al sitio.</summary>
        [HttpGet("Queries")]
        public async Task<IActionResult> Queries(int? days = null)
        {
            return await TryJsonResultAsync(async () => Ok(CMSResponse(await _discoverManager.GetQueries(days))));
        }

        /// <summary>Evolución diaria de una página (<paramref name="url"/>, del sitio configurado) en los últimos <paramref name="days"/> días (3 a 28, por defecto 14).</summary>
        [HttpGet("Daily")]
        public async Task<IActionResult> Daily(string url, int? days = null, string source = null)
        {
            return await TryJsonResultAsync(async () => Ok(CMSResponse(await _discoverManager.GetPageDaily(url, days, source))));
        }
    }
}
