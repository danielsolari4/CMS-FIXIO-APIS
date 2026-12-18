using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Rino.Dtos;
using Rino.Managers;

namespace Rino.BackendApi.Controllers
{
    /// <summary>Historial de versiones de las notas. Lo guarda NewsController al guardar una nota; acá solo se lee.</summary>
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
    [Route("api/NewsVersion")]
    public class NewsVersionController : BaseApiController
    {
        private readonly INewsHistoryManager _history;

        public NewsVersionController(INewsHistoryManager history)
        {
            _history = history;
        }

        /// <summary>Si el cliente tiene el historial activado. Lo usa el admin para mostrar u ocultar el botón.</summary>
        [HttpGet("Status")]
        public IActionResult Status() => Ok(CMSResponse(new { enabled = _history.Enabled }));

        [HttpGet("List")]
        [Authorize(Policy = "NewsHistoryPolicy")]
        public async Task<IActionResult> List(int newsId, string search = null, string status = null, DateTime? from = null,
            DateTime? to = null, string sort = "LastModificationDate", string dir = "desc", int page = 0, int pageSize = 20)
        {
            return await TryJsonResultAsync(async () =>
            {
                if (!_history.Enabled)
                    return NotFound();

                var result = await _history.ListAsync(new NewsVersionQueryDto
                {
                    NewsId = newsId,
                    Search = search,
                    Status = status,
                    From = from,
                    To = to,
                    Sort = sort,
                    Descending = !string.Equals(dir, "asc", StringComparison.OrdinalIgnoreCase),
                    Page = page,
                    PageSize = pageSize
                });
                return Ok(CMSResponse(result));
            });
        }

        [HttpGet("Statuses")]
        [Authorize(Policy = "NewsHistoryPolicy")]
        public async Task<IActionResult> Statuses(int newsId)
        {
            return await TryJsonResultAsync(async () =>
            {
                if (!_history.Enabled)
                    return NotFound();

                return Ok(CMSResponse(await _history.StatusesAsync(newsId)));
            });
        }

        [HttpGet("Detail")]
        [Authorize(Policy = "NewsHistoryPolicy")]
        public async Task<IActionResult> Detail(string id)
        {
            return await TryJsonResultAsync(async () =>
            {
                if (!_history.Enabled)
                    return NotFound();

                var version = await _history.GetAsync(id);
                return version == null ? NotFound() : Ok(CMSResponse(version));
            });
        }
    }
}
