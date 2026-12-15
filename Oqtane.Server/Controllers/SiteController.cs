using System.Collections.Generic;
using System.Net;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Oqtane.Enums;
using Oqtane.Infrastructure;
using Oqtane.Models;
using Oqtane.Services;
using Oqtane.Shared;

namespace Oqtane.Controllers
{
    [Route(ControllerRoutes.ApiRoute)]
    public class SiteController : Controller
    {
        private readonly ISiteService _siteService;
        private readonly ILogManager _logger;
        private readonly Alias _alias;

        public SiteController(ISiteService siteService, ILogManager logger, ITenantManager tenantManager)
        {
            _siteService = siteService;
            _logger = logger;
            _alias = tenantManager.GetAlias();
        }

        // GET: api/<controller>
        [HttpGet]
        [Authorize(Roles = RoleNames.Host)]
        public async Task<IEnumerable<Site>> Get()
        {
            return await _siteService.GetSitesAsync();
        }

        // GET api/<controller>/5
        [HttpGet("{id}")]
        public async Task<Site> Get(int id)
        {
            if (_alias.SiteId == id)
            {
                return await _siteService.GetSiteAsync(id);
            }
            else
            {
                _logger.Log(LogLevel.Error, this, LogFunction.Security, "Unauthorized Site Get Attempt {SiteId}", id);
                HttpContext.Response.StatusCode = (int)HttpStatusCode.Forbidden;
                return null;
            }
        }

        // POST api/<controller>
        [HttpPost]
        [Authorize(Roles = RoleNames.Host)]
        public async Task<Site> Post([FromBody] Site site)
        {
            if (ModelState.IsValid)
            {
                site = await _siteService.AddSiteAsync(site);
            }
            else
            {
                _logger.Log(LogLevel.Error, this, LogFunction.Security, "Unauthorized Site Post Attempt {Site}", site);
                HttpContext.Response.StatusCode = (int)HttpStatusCode.Forbidden;
                site = null;
            }
            return site;
        }

        // PUT api/<controller>/5
        [HttpPut("{id}")]
        [Authorize(Roles = RoleNames.Admin)]
        public async Task<Site> Put(int id, [FromBody] Site site)
        {
            if (ModelState.IsValid && _alias.SiteId == site.SiteId)
            {
                if (!User.IsInRole(RoleNames.Host))
                {
                    // only host users can modify some Site properties
                    var existing = await _siteService.GetSiteAsync(site.SiteId);
                    site.RenderMode = existing.RenderMode;
                    site.EnhancedNavigation = existing.EnhancedNavigation;
                    site.Runtime = existing.Runtime;
                    site.Prerender = existing.Prerender;
                    site.Hybrid = existing.Hybrid;
                }
                site = await _siteService.UpdateSiteAsync(site);
            }
            else
            {
                _logger.Log(LogLevel.Error, this, LogFunction.Security, "Unauthorized Site Put Attempt {Site}", site);
                HttpContext.Response.StatusCode = (int)HttpStatusCode.Forbidden;
                site = null;
            }
            return site;
        }

        // DELETE api/<controller>/5
        [HttpDelete("{id}")]
        [Authorize(Roles = RoleNames.Host)]
        public async Task Delete(int id)
        {
            await _siteService.DeleteSiteAsync(id);
        }

        // GET api/<controller>/modules/5/6
        [HttpGet("modules/{siteId}/{pageId}")]
        public async Task<IEnumerable<Module>> GetModules(int siteId, int pageId)
        {
            if (_alias.SiteId == siteId)
            {
                return await _siteService.GetModulesAsync(siteId, pageId);
            }
            else
            {
                _logger.Log(LogLevel.Error, this, LogFunction.Security, "Unauthorized Site Modules Get Attempt {SiteId} {PageId}", siteId, pageId);
                HttpContext.Response.StatusCode = (int)HttpStatusCode.Forbidden;
                return null;
            }
        }

        // GET api/<controller>/pages/5
        [HttpGet("pages/{siteId}")]
        [Authorize(Roles = RoleNames.Admin)]
        public async Task<IEnumerable<Page>> GetPages(int siteId)
        {
            if (_alias.SiteId == siteId)
            {
                return await _siteService.GetPagesAsync(siteId);
            }
            else
            {
                _logger.Log(LogLevel.Error, this, LogFunction.Security, "Unauthorized Site Pages Get Attempt {Site}", siteId);
                HttpContext.Response.StatusCode = (int)HttpStatusCode.Forbidden;
                return null;
            }
        }
    }
}
