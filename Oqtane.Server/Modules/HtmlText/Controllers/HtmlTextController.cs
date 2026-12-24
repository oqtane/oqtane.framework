using System.Collections.Generic;
using System.Net;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Oqtane.Controllers;
using Oqtane.Documentation;
using Oqtane.Enums;
using Oqtane.Infrastructure;
using Oqtane.Models;
using Oqtane.Modules.HtmlText.Services;
using Oqtane.Repository;
using Oqtane.Shared;

namespace Oqtane.Modules.HtmlText.Controllers
{
    [Route(ControllerRoutes.ApiRoute)]
    [PrivateApi("Mark HtmlText classes as private, since it's not very useful in the public docs")]
    public class HtmlTextController : ModuleControllerBase
    {
        private readonly IHtmlTextService _htmlTextService;
        private readonly IModuleRepository _moduleRepository;
        private readonly Alias _alias;

        public HtmlTextController(IHtmlTextService htmlTextService, IModuleRepository moduleRepository, ITenantManager tenantManagerq, ILogManager logger, IHttpContextAccessor accessor) : base(logger, accessor)
        {
            _htmlTextService = htmlTextService;
            _moduleRepository = moduleRepository;
            _alias = tenantManagerq.GetAlias();
        }

        // GET: api/<controller>?moduleid=x
        [HttpGet]
        [Authorize(Policy = PolicyNames.EditModule)]
        public async Task<IEnumerable<Models.HtmlText>> Get(string moduleId)
        {
            if (int.TryParse(moduleId, out int ModuleId) && IsAuthorizedEntityId(EntityNames.Module, ModuleId) && IsSiteValid(ModuleId))
            {
                return await _htmlTextService.GetHtmlTextsAsync(ModuleId);
            }
            else
            {
                _logger.Log(LogLevel.Error, this, LogFunction.Security, "Unauthorized Html/Text Get Attempt {ModuleId}", moduleId);
                HttpContext.Response.StatusCode = (int)HttpStatusCode.Forbidden;
                return null;
            }
        }

        // GET api/<controller>/5?status=0
        [HttpGet("{moduleId}")]
        [Authorize(Policy = PolicyNames.ViewModule)]
        public async Task<Models.HtmlText> Get(int moduleId, int status)
        {
            if (IsAuthorizedEntityId(EntityNames.Module, moduleId) && IsSiteValid(moduleId))
            {
                return await _htmlTextService.GetHtmlTextAsync(moduleId, status);
            }
            else
            {
                _logger.Log(LogLevel.Error, this, LogFunction.Security, "Unauthorized Html/Text Get Attempt {ModuleId}", moduleId);
                HttpContext.Response.StatusCode = (int)HttpStatusCode.Forbidden;
                return null;
            }
        }

        // POST api/<controller>
        [HttpPost]
        [Authorize(Policy = PolicyNames.EditModule)]
        public async Task<Models.HtmlText> Post([FromBody] Models.HtmlText htmlText)
        {
            if (ModelState.IsValid && IsAuthorizedEntityId(EntityNames.Module, htmlText.ModuleId) && IsSiteValid(htmlText.ModuleId))
            {
                return await _htmlTextService.AddHtmlTextAsync(htmlText);
            }
            else
            {
                _logger.Log(LogLevel.Error, this, LogFunction.Security, "Unauthorized Html/Text Post Attempt {HtmlText}", htmlText);
                HttpContext.Response.StatusCode = (int)HttpStatusCode.Forbidden;
                return null;
            }
        }

        // PUT api/<controller>
        [HttpPut]
        [Authorize(Policy = PolicyNames.EditModule)]
        public async Task<Models.HtmlText> Put([FromBody] Models.HtmlText htmlText)
        {
            if (ModelState.IsValid && IsAuthorizedEntityId(EntityNames.Module, htmlText.ModuleId) && IsSiteValid(htmlText.ModuleId))
            {
                return await _htmlTextService.UpdateHtmlTextAsync(htmlText);
            }
            else
            {
                _logger.Log(LogLevel.Error, this, LogFunction.Security, "Unauthorized Html/Text Put Attempt {HtmlText}", htmlText);
                HttpContext.Response.StatusCode = (int)HttpStatusCode.Forbidden;
                return null;
            }
        }

        // DELETE api/<controller>/5
        [HttpDelete("{id}/{moduleId}")]
        [Authorize(Policy = PolicyNames.EditModule)]
        public async Task Delete(int id, int moduleId)
        {
            if (IsAuthorizedEntityId(EntityNames.Module, moduleId) && IsSiteValid(moduleId))
            {
                await _htmlTextService.DeleteHtmlTextAsync(id, moduleId);
            }
            else
            {
                _logger.Log(LogLevel.Error, this, LogFunction.Security, "Unauthorized Html/Text Delete Attempt {HtmlTextId}", id);
                HttpContext.Response.StatusCode = (int)HttpStatusCode.Forbidden;
            }
        }

        private bool IsSiteValid(int moduleId)
        {
            var module = _moduleRepository.GetModule(moduleId);
            return module.SiteId == _alias.SiteId;
        }
    }
}
