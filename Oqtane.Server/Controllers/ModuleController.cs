using System.Collections.Generic;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Oqtane.Models;
using Oqtane.Shared;
using System.Linq;
using Oqtane.Enums;
using Oqtane.Infrastructure;
using Oqtane.Repository;
using Oqtane.Security;
using System.Net;
using System.IO;
using Oqtane.Providers;
using System.Threading.Tasks;

namespace Oqtane.Controllers
{
    [Route(ControllerRoutes.ApiRoute)]
    public class ModuleController : Controller
    {
        private readonly IModuleRepository _modules;
        private readonly IPageModuleRepository _pageModules;
        private readonly IPageRepository _pages;
        private readonly IModuleDefinitionRepository _moduleDefinitions;
        private readonly ISettingRepository _settings;
        private readonly IFolderRepository _folders;
        private readonly IFileRepository _files;
        private readonly IUserPermissions _userPermissions;
        private readonly ISyncManager _syncManager;
        private readonly ILogManager _logger;
        private readonly IStorageProviderFactory _storageProviderFactory;
        private readonly Alias _alias;

        public ModuleController(
            IModuleRepository modules,
            IPageModuleRepository pageModules,
            IPageRepository pages,
            IModuleDefinitionRepository moduleDefinitions,
            ISettingRepository settings,
            IFolderRepository folders,
            IFileRepository files,
            IUserPermissions userPermissions,
            ITenantManager tenantManager,
            ISyncManager syncManager,
            ILogManager logger,
            IStorageProviderFactory storageProviderFactory)
        {
            _modules = modules; 
            _pageModules = pageModules;
            _pages = pages;
            _moduleDefinitions = moduleDefinitions;
            _settings = settings;
            _folders = folders;
            _files = files;
            _userPermissions = userPermissions;
            _syncManager = syncManager;
            _logger = logger;
            _storageProviderFactory = storageProviderFactory;
            _alias = tenantManager.GetAlias();
        }

        // GET: api/<controller>?siteid=x
        [HttpGet]
        public IEnumerable<Module> Get(string siteid)
        {
            List<Module> modules = new List<Module>();

            int SiteId;
            if (int.TryParse(siteid, out SiteId) && SiteId == _alias.SiteId)
            {
                List<ModuleDefinition> moduledefinitions = _moduleDefinitions.GetModuleDefinitions(SiteId).ToList();
                List<Setting> settings = _settings.GetSettings(EntityNames.Module).ToList();

                foreach (PageModule pagemodule in _pageModules.GetPageModules(SiteId))
                {
                    if (_userPermissions.IsAuthorized(User, PermissionNames.View, pagemodule.Module.PermissionList))
                    {
                        Module module = new Module();
                        module.SiteId = pagemodule.Module.SiteId;
                        module.ModuleDefinitionName = pagemodule.Module.ModuleDefinitionName;
                        module.AllPages = pagemodule.Module.AllPages;
                        module.PermissionList = pagemodule.Module.PermissionList;
                        module.CreatedBy = pagemodule.Module.CreatedBy;
                        module.CreatedOn = pagemodule.Module.CreatedOn;
                        module.ModifiedBy = pagemodule.Module.ModifiedBy;
                        module.ModifiedOn = pagemodule.Module.ModifiedOn;
                        module.DeletedBy = pagemodule.DeletedBy;
                        module.DeletedOn = pagemodule.DeletedOn;
                        module.IsDeleted = pagemodule.IsDeleted;

                        module.PageModuleId = pagemodule.PageModuleId;
                        module.ModuleId = pagemodule.ModuleId;
                        module.PageId = pagemodule.PageId;
                        module.Title = pagemodule.Title;
                        module.Pane = pagemodule.Pane;
                        module.Order = pagemodule.Order;
                        module.ContainerType = pagemodule.ContainerType;
                        module.EffectiveDate = pagemodule.EffectiveDate;
                        module.ExpiryDate = pagemodule.ExpiryDate;
                        module.Header = pagemodule.Header;
                        module.Footer = pagemodule.Footer;

                        module.ModuleDefinition = _moduleDefinitions.FilterModuleDefinition(moduledefinitions.Find(item => item.ModuleDefinitionName == module.ModuleDefinitionName));

                        module.Settings = settings.Where(item => item.EntityId == pagemodule.ModuleId)
                            .Where(item => !item.IsPrivate || _userPermissions.IsAuthorized(User, PermissionNames.Edit, pagemodule.Module.PermissionList))
                            .ToDictionary(setting => setting.SettingName, setting => setting.SettingValue);

                        modules.Add(module);
                    }
                    modules = modules.OrderBy(item => item.PageId).ThenBy(item => item.Pane).ThenBy(item => item.Order).ToList();
                }
            }
            else
            {
                _logger.Log(LogLevel.Error, this, LogFunction.Security, "Unauthorized Module Get Attempt {SiteId}", siteid);
                HttpContext.Response.StatusCode = (int)HttpStatusCode.Forbidden;
                modules = null;
            }

            return modules;
        }

        // GET api/<controller>/5
        [HttpGet("{id}")]
        public Module Get(int id)
        {
            Module module = _modules.GetModule(id);
            if (module != null && module.SiteId == _alias.SiteId && _userPermissions.IsAuthorized(User,PermissionNames.View, module.PermissionList))
            {
                List<ModuleDefinition> moduledefinitions = _moduleDefinitions.GetModuleDefinitions(module.SiteId).ToList();
                module.ModuleDefinition = _moduleDefinitions.FilterModuleDefinition(moduledefinitions.Find(item => item.ModuleDefinitionName == module.ModuleDefinitionName));
                module.Settings = _settings.GetSettings(EntityNames.Module, id)
                    .Where(item => !item.IsPrivate || _userPermissions.IsAuthorized(User, PermissionNames.Edit, module.PermissionList))
                    .ToDictionary(setting => setting.SettingName, setting => setting.SettingValue);
                return module;
            }
            else
            {
                if (module != null)
                {
                    _logger.Log(LogLevel.Error, this, LogFunction.Security, "Unauthorized Module Get Attempt {ModuleId}", id);
                    HttpContext.Response.StatusCode = (int)HttpStatusCode.Forbidden;
                }
                else
                {
                    HttpContext.Response.StatusCode = (int)HttpStatusCode.NotFound;
                }
                return null;
            }
        }

        // POST api/<controller>
        [HttpPost]
        [Authorize(Roles = RoleNames.Registered)]
        public Module Post([FromBody] Module module)
        {
            var moduleDefinitions = _moduleDefinitions.GetModuleDefinitions(module.SiteId).ToList();
            var moduleDefinition = moduleDefinitions.Find(item => item.ModuleDefinitionName == module.ModuleDefinitionName);
            if (ModelState.IsValid && module.SiteId == _alias.SiteId && _userPermissions.IsAuthorized(User, module.SiteId, EntityNames.Page, module.PageId, PermissionNames.Edit) && moduleDefinition != null && moduleDefinition.IsEnabled && _userPermissions.IsAuthorized(User, module.SiteId, EntityNames.ModuleDefinition, moduleDefinition.ModuleDefinitionId, PermissionNames.Utilize))
            {
                var moduleDefinition = _moduleDefinitions.GetModuleDefinition(module.ModuleDefinitionName, module.SiteId);
                if (moduleDefinition != null && _userPermissions.IsValid(User, module.SiteId, EntityNames.Module, module.ModuleId, moduleDefinition.PermissionNames, module.PermissionList))
                {
                    module = _modules.AddModule(module);
                    _syncManager.AddSyncEvent(_alias, EntityNames.Module, module.ModuleId, SyncEventActions.Create);
                    _syncManager.AddSyncEvent(_alias, EntityNames.Site, _alias.SiteId, SyncEventActions.Refresh);
                    _logger.Log(LogLevel.Information, this, LogFunction.Create, "Module Added {Module}", module);
                }
                else
                {
                    _logger.Log(LogLevel.Error, this, LogFunction.Security, "Unauthorized Module Post Attempt {Module}", module);
                    HttpContext.Response.StatusCode = (int)HttpStatusCode.Forbidden;
                    module = null;
                }
            }
            else
            {
                _logger.Log(LogLevel.Error, this, LogFunction.Security, "Unauthorized Module Post Attempt {Module}", module);
                HttpContext.Response.StatusCode = (int)HttpStatusCode.Forbidden;
                module = null;
            }
            return module;
        }

        // PUT api/<controller>/5
        [HttpPut("{id}")]
        [Authorize(Roles = RoleNames.Registered)]
        public Module Put(int id, [FromBody] Module module)
        {
            var existing = _modules.GetModule(module.ModuleId, false);
            if (ModelState.IsValid && module.SiteId == _alias.SiteId && module.ModuleId == id
                && existing != null && existing.SiteId == module.SiteId && existing.ModuleDefinitionName == module.ModuleDefinitionName
                && _userPermissions.IsAuthorized(User, module.SiteId, EntityNames.Module, module.ModuleId, PermissionNames.Edit))
            {
                var moduleDefinition = _moduleDefinitions.GetModuleDefinition(module.ModuleDefinitionName, module.SiteId);
                if (moduleDefinition != null && _userPermissions.IsValid(User, module.SiteId, EntityNames.Module, module.ModuleId, moduleDefinition.PermissionNames, module.PermissionList))
                {
                    module = _modules.UpdateModule(module);

                    if (existing.AllPages != module.AllPages)
                    {
                        var pageModules = _pageModules.GetPageModules(module.SiteId).ToList();
                        if (module.AllPages)
                        {
                            var pageModule = _pageModules.GetPageModule(module.PageModuleId);
                            var pages = _pages.GetPages(module.SiteId).ToList();
                            foreach (Page page in pages)
                            {
                                if (!pageModules.Exists(item => item.ModuleId == module.ModuleId && item.PageId == page.PageId) && !page.Path.StartsWith("admin/"))
                                {
                                    _pageModules.AddPageModule(new PageModule { PageId = page.PageId, ModuleId = pageModule.ModuleId, Title = pageModule.Title, Pane = pageModule.Pane, Order = pageModule.Order, ContainerType = pageModule.ContainerType, EffectiveDate = pageModule.EffectiveDate, ExpiryDate = pageModule.ExpiryDate });
                                }
                            }
                        }
                        else
                        {
                            foreach (var pageModule in pageModules)
                            {
                                if (pageModule.ModuleId == module.ModuleId && pageModule.PageModuleId != module.PageModuleId)
                                {
                                    _pageModules.DeletePageModule(pageModule.PageModuleId);
                                }
                            }
                        }
                    }

                    _syncManager.AddSyncEvent(_alias, EntityNames.Module, module.ModuleId, SyncEventActions.Update);
                    _syncManager.AddSyncEvent(_alias, EntityNames.Site, _alias.SiteId, SyncEventActions.Refresh);
                    _logger.Log(LogLevel.Information, this, LogFunction.Update, "Module Updated {Module}", module);
                }
                else
                {
                    _logger.Log(LogLevel.Error, this, LogFunction.Security, "Unauthorized Module Put Attempt {Module}", module);
                    HttpContext.Response.StatusCode = (int)HttpStatusCode.Forbidden;
                    module = null;
                }

            }
            else
            {
                _logger.Log(LogLevel.Error, this, LogFunction.Security, "Unauthorized Module Put Attempt {Module}", module);
                HttpContext.Response.StatusCode = (int)HttpStatusCode.Forbidden;
                module = null;
            }
            return module;
        }

        // DELETE api/<controller>/5
        [HttpDelete("{id}")]
        [Authorize(Roles = RoleNames.Registered)]
        public void Delete(int id)
        {
            var module = _modules.GetModule(id);
            if (module != null && module.SiteId == _alias.SiteId && _userPermissions.IsAuthorized(User, module.SiteId, EntityNames.Module, module.ModuleId, PermissionNames.Edit))
            {
                _modules.DeleteModule(id);
                _syncManager.AddSyncEvent(_alias, EntityNames.Module, module.ModuleId, SyncEventActions.Delete);
                _syncManager.AddSyncEvent(_alias, EntityNames.Site, _alias.SiteId, SyncEventActions.Refresh);
                _logger.Log(LogLevel.Information, this, LogFunction.Delete, "Module Deleted {ModuleId}", id);
            }
            else
            {
                _logger.Log(LogLevel.Error, this, LogFunction.Security, "Unauthorized Module Delete Attempt {ModuleId}", id);
                HttpContext.Response.StatusCode = (int)HttpStatusCode.Forbidden;
            }
        }

        // GET api/<controller>/export?moduleid=x&pageid=y
        [HttpGet("export")]
        [Authorize(Roles = RoleNames.Registered)]
        public string Export(int moduleid, int pageid)
        {
            string content = "";
            var pageModule = _pageModules.GetPageModule(pageid, moduleid);
            if (pageModule != null && pageModule.Module.SiteId == _alias.SiteId && _userPermissions.IsAuthorized(User, pageModule.Module.SiteId, EntityNames.Module, moduleid, PermissionNames.Edit))
            {
                content = _modules.ExportModule(moduleid);
                if (!string.IsNullOrEmpty(content))
                {
                    _logger.Log(LogLevel.Information, this, LogFunction.Read, "Module Content Exported {ModuleId}", moduleid);
                }
                else
                {
                    _logger.Log(LogLevel.Warning, this, LogFunction.Read, "No Module Content Exported {ModuleId}", moduleid);
                }
            }
            else
            {
                _logger.Log(LogLevel.Error, this, LogFunction.Security, "Unauthorized Module Export Attempt {ModuleId}", moduleid);
                HttpContext.Response.StatusCode = (int)HttpStatusCode.Forbidden;
            }
            return content;
        }

        // POST api/<controller>/export?moduleid=x&pageid=y&folderid=z&filename=a
        [HttpPost("export")]
        [Authorize(Roles = RoleNames.Registered)]
        public async Task<int> Export(int moduleid, int pageid, int folderid, string filename)
        {
            var fileid = -1;
            var pageModule = _pageModules.GetPageModule(pageid, moduleid);
            if (pageModule != null && pageModule.Module.SiteId == _alias.SiteId && _userPermissions.IsAuthorized(User, pageModule.Module.SiteId, EntityNames.Module, moduleid, PermissionNames.Edit) &&
                _userPermissions.IsAuthorized(User, pageModule.Module.SiteId, EntityNames.Folder, folderid, PermissionNames.Edit) && !string.IsNullOrEmpty(filename))
            {
                // get content
                var content = _modules.ExportModule(pageModule.Module, "Export Module");

                // get folder
                var folder = _folders.GetFolder(folderid, false);
                var folderProvider = _storageProviderFactory.GetProvider(folder);

                // create json file
                filename = Utilities.GetFriendlyUrl(Path.GetFileNameWithoutExtension(filename)) + ".json";
                using var stream  = new MemoryStream();
                using var writer = new StreamWriter(stream);
                await writer.WriteAsync(content);
                await writer.FlushAsync();

                stream.Position = 0;
                await folderProvider.AddFileAsync(folder, filename, stream);
                var fileSize = (int)stream.Length;
                // register file
                var file = _files.GetFile(folderid, filename);
                if (file == null)
                {
                    file = new Models.File { FolderId = folderid, Name = filename, Extension = "json", Size = fileSize, ImageWidth = 0, ImageHeight = 0 };
                    _files.AddFile(file);
                }
                else
                {
                    file.Size = fileSize;
                    _files.UpdateFile(file);
                }
                fileid = file.FileId;

                _logger.Log(LogLevel.Information, this, LogFunction.Read, "Content Exported For Module {ModuleId} To Folder {FolderId}", moduleid, folderid);
            }
            else
            {
                _logger.Log(LogLevel.Error, this, LogFunction.Security, "Unauthorized Export Attempt For Module {Module} To Folder {FolderId}", moduleid, folderid);
                HttpContext.Response.StatusCode = (int)HttpStatusCode.Forbidden;
            }

            return fileid;
        }

        // POST api/<controller>/import?moduleid=x&pageid=y
        [HttpPost("import")]
        [Authorize(Roles = RoleNames.Registered)]
        public bool Import(int moduleid, int pageid, [FromBody] string content)
        {
            bool success = false;
            var pageModule = _pageModules.GetPageModule(pageid, moduleid);
            if (ModelState.IsValid && pageModule != null && pageModule.Module.SiteId == _alias.SiteId && _userPermissions.IsAuthorized(User, pageModule.Module.SiteId, EntityNames.Module, moduleid, PermissionNames.Edit))
            {
                success = _modules.ImportModule(pageModule.Module, content, "Import Module");
                if (success)
                {
                    _logger.Log(LogLevel.Information, this, LogFunction.Update, "Module Content Imported {ModuleId}", moduleid);
                }
                else
                {
                    _logger.Log(LogLevel.Warning, this, LogFunction.Update, "Module Content Import Failed {ModuleId}", moduleid);
                }
            }
            else
            {
                _logger.Log(LogLevel.Error, this, LogFunction.Security, "Unauthorized Module Import Attempt {ModuleId}", moduleid);
                HttpContext.Response.StatusCode = (int)HttpStatusCode.Forbidden;
            }
            return success;
        }
    }
}
