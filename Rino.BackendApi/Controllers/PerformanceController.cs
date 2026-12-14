using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Rino.Managers;

namespace Rino.BackendApi.Controllers
{
    /// <summary>
    /// Rendimiento por periodista. Muestra datos de personas, así que es solo para administradores: alcanza con el rol,
    /// sin acciones cargadas en la base.
    /// </summary>
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme, Policy = "AdministratorPolicy")]
    [Route("api/Performance")]
    public class PerformanceController : BaseApiController
    {
        private readonly IPerformanceManager _performanceManager;

        public PerformanceController(IPerformanceManager performanceManager)
        {
            _performanceManager = performanceManager;
        }

        /// <summary>Notas publicadas entre <paramref name="from"/> y <paramref name="to"/> (yyyy-MM-dd) con su lectura.</summary>
        [HttpGet]
        public async Task<IActionResult> Get(string from = null, string to = null)
        {
            return await TryJsonResultAsync(async () => Ok(CMSResponse(await _performanceManager.Get(from, to))));
        }
    }
}
