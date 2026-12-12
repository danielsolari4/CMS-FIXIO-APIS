using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Rino.Managers;

namespace Rino.BackendApi.Controllers
{
    /// <summary>
    /// Tendencias de Google. Basta con tener sesión (cualquier rol): es un dato del inicio del admin, no una pantalla
    /// con permiso propio, así que no usa HasPermissionPolicy (que exige una fila Controller/Action por rol).
    /// El esquema JWT se pide de forma explícita: AddIdentity deja la cookie como esquema por defecto y sin esto el
    /// Bearer del admin no se lee y todo llega como anónimo.
    /// </summary>
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
    [Route("api/Trends")]
    public class TrendsController : BaseApiController
    {
        private readonly ITrendsManager _trendsManager;

        public TrendsController(ITrendsManager trendsManager)
        {
            _trendsManager = trendsManager;
        }

        /// <summary>Tendencias de Google para un país (por defecto Costa Rica).</summary>
        [HttpGet]
        public async Task<IActionResult> Get(string geo = "CR")
        {
            return await TryJsonResultAsync(async () => Ok(CMSResponse(await _trendsManager.GetTrending(geo))));
        }
    }
}
