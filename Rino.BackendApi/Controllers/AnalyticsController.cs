using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Rino.Managers;

namespace Rino.BackendApi.Controllers
{
    /// <summary>
    /// Lecturas de Google Analytics. Igual que Trends y Discover: basta con tener sesión, y el esquema JWT se pide de forma
    /// explícita porque AddIdentity deja la cookie como esquema por defecto.
    /// </summary>
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
    [Route("api/Analytics")]
    public class AnalyticsController : BaseApiController
    {
        private readonly IAnalyticsManager _analyticsManager;

        public AnalyticsController(IAnalyticsManager analyticsManager)
        {
            _analyticsManager = analyticsManager;
        }

        /// <summary>Páginas con lectores en los últimos <paramref name="minutes"/> minutos (5 a 30, por defecto 30).</summary>
        [HttpGet("Live")]
        public async Task<IActionResult> Live(int? minutes = null)
        {
            return await TryJsonResultAsync(async () => Ok(CMSResponse(await _analyticsManager.GetLive(minutes))));
        }

        /// <summary>De dónde llegan los lectores (canal) en todo el sitio y en las notas más leídas.</summary>
        [HttpGet("Sources")]
        public async Task<IActionResult> Sources(int? days = null)
        {
            return await TryJsonResultAsync(async () => Ok(CMSResponse(await _analyticsManager.GetSources(days))));
        }

        /// <summary>Vistas por hora del día, promedio de un día.</summary>
        [HttpGet("Hours")]
        public async Task<IActionResult> Hours(int? days = null)
        {
            return await TryJsonResultAsync(async () => Ok(CMSResponse(await _analyticsManager.GetHours(days))));
        }
    }
}
