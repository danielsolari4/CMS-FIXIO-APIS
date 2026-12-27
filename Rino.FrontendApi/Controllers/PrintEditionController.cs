using System.Threading.Tasks;
using System.Web;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Rino.Dtos;
using Rino.Dtos.Configuration;
using Rino.Managers;
using Rino.Utils.Solr;
using SolrCore = Rino.Utils.Solr.SolrCore;

namespace Rino.FrontendApi.Controllers
{
    [AllowAnonymous]
    [Route("api/PrintEdition")]
    public class PrintEditionController : BaseApiController
    {
        private readonly IPrintEditionManager _manager;
        private readonly INewsManager _managerNews;
        private readonly AppSettings _appSettings;

        public PrintEditionController(IPrintEditionManager manager, INewsManager managerNews, AppSettings appSettings)
        {
            _manager = manager;
            _managerNews = managerNews;
            _appSettings = appSettings;
        }

        [HttpGet("{id:int}")]
        public async Task<IActionResult> Get(int id)
        {
            return await TryJsonResultAsync(async () =>
            {
                var PrintEdition = await _manager.GetById(id);

                if (PrintEdition == null)
                    return NotFound();



                return Ok(CMSResponse(PrintEdition));
            });
        }

        
        [HttpGet]
        [HttpGet("GetAll")]
        public async Task<IActionResult> GetAll(PaginationDto pagination)
        {
            return await TryJsonResultAsync(async () =>
            {
                LoadPagination(pagination, await _manager.Count());
                return Ok(CMSResponse(await _manager.GetAll(pagination.Skip(), pagination.Take()), pagination));
            });
        }

        [HttpGet]
        [Route("GetAllSolr")]
        
        
        public async Task<IActionResult> GetAllSolr()
        {
            return await TryJsonResultAsync(async () =>
            {
                return Ok(await SolrHelper.ExecuteQueryStrict(SolrCore.PRINTEDITION, HttpUtility.UrlDecode(HttpContext.Request.QueryString.ToString()), _appSettings.Solr));
            });
        }
    }
}
