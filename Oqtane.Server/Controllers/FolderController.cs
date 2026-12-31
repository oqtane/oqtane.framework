using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.DependencyInjection;
using Oqtane.Enums;
using Oqtane.Infrastructure;
using Oqtane.Models;
using Oqtane.Providers;
using Oqtane.Repository;
using Oqtane.Security;
using Oqtane.Shared;

namespace Oqtane.Controllers
{
    [Route(ControllerRoutes.ApiRoute)]
    public class FolderController : Controller
    {
        private readonly IStorageProviderFactory _storageProviderFactory;
        private readonly IFolderRepository _folders;
        private readonly IUserPermissions _userPermissions;
        private readonly IFileRepository _files;
        private readonly IPermissionRepository _permissionRepository;
        private readonly ISyncManager _syncManager;
        private readonly ILogManager _logger;
        private readonly IServiceProvider _serviceProvider;
        private readonly Alias _alias;

        public FolderController(
            IStorageProviderFactory storageProviderFactory,
            IFolderRepository folders,
            IUserPermissions userPermissions,
            IFileRepository files,
            ISyncManager syncManager,
            ILogManager logger,
            ITenantManager tenantManager,
            IServiceProvider serviceProvider,
            IPermissionRepository permissionRepository)
        {
            _storageProviderFactory = storageProviderFactory;
            _folders = folders;
            _userPermissions = userPermissions;
            _files = files;
            _permissionRepository = permissionRepository;
            _syncManager = syncManager;
            _logger = logger;
            _serviceProvider = serviceProvider;
            _alias = tenantManager.GetAlias();
        }

        // GET: api/<controller>?siteid=x&includeuserfolder=y
        [HttpGet]
        public IEnumerable<Folder> Get(string siteid, string includeuserfolder)
        {
            bool includeUserFolder = true;
            if (!string.IsNullOrEmpty(includeuserfolder) && bool.TryParse(includeuserfolder, out bool result))
            {
                includeUserFolder = result;
            }

            List<Folder> folders = new List<Folder>();
            int SiteId;
            if (int.TryParse(siteid, out SiteId) && SiteId == _alias.SiteId)
            {
                var hierarchy = _folders.GetFolders(SiteId, _userPermissions.GetUser(User).UserId).ToList();
                foreach (Folder folder in hierarchy)
                {
                    // note that Browse permission is used for this method
                    if (_userPermissions.IsAuthorized(User, PermissionNames.Browse, folder.PermissionList))
                    {
                        if (includeUserFolder || !folder.Path.StartsWith(Constants.UserFolderPath))
                        {
                            folders.Add(folder);
                        }
                    }
                }
            }
            else
            {
                _logger.Log(LogLevel.Error, this, LogFunction.Security, "Unauthorized Folder Get Attempt {SiteId}", siteid);
                HttpContext.Response.StatusCode = (int)HttpStatusCode.Forbidden;
                folders = null;
            }
            return folders;
        }

        // GET api/<controller>/5
        [HttpGet("{id}")]
        public Folder Get(int id)
        {
            Folder folder = _folders.GetFolder(id);
            if (folder != null && folder.SiteId == _alias.SiteId && _userPermissions.IsAuthorized(User, PermissionNames.View, folder.PermissionList))
            {
                return folder;
            }
            else
            {
                if (folder != null)
                {
                    _logger.Log(LogLevel.Error, this, LogFunction.Security, "Unauthorized Folder Get Attempt {FolderId}", id);
                    HttpContext.Response.StatusCode = (int)HttpStatusCode.Forbidden;
                }
                else
                {
                    HttpContext.Response.StatusCode = (int)HttpStatusCode.NotFound;
                }
                return null;
            }
        }

        // GET api/<controller>/path/x/?path=y
        [HttpGet("path/{siteId}")]
        public Folder GetByPath(int siteId, string path)
        {
            var folderPath = WebUtility.UrlDecode(path).Replace("\\", "/"); // handle legacy path format
            folderPath = (folderPath == "/") ? "" : folderPath;
            if (!folderPath.EndsWith("/") && folderPath != "")
            {
                folderPath += "/";
            }
            Folder folder = _folders.GetFolder(siteId, folderPath, _userPermissions.GetUser(User).UserId);
            if (folder != null && folder.SiteId == _alias.SiteId && _userPermissions.IsAuthorized(User, PermissionNames.View, folder.PermissionList))
            {
                return folder;
            }
            else
            {
                if (folder != null)
                {
                    _logger.Log(LogLevel.Error, this, LogFunction.Security, "Unauthorized Folder Get Attempt {Path} For Site {SiteId}", path, siteId);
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
        public async Task<Folder> Post([FromBody] Folder folder)
        {
            if (ModelState.IsValid && folder.SiteId == _alias.SiteId &&
                _userPermissions.IsValid(User, folder.SiteId, EntityNames.Folder, folder.FolderId, folder.PermissionList))
            {
                List<Permission> permissions = new List<Permission>();
                if (folder.ParentId != null)
                {
                    // validate parent folder exists and belongs to this site
                    var parent = _folders.GetFolder(folder.ParentId.Value);
                    if (parent != null && parent.SiteId == _alias.SiteId)
                    {
                        permissions = parent.PermissionList;
                    }
                }
                else
                {
                    permissions = new List<Permission> {
                        new Permission(PermissionNames.Edit, RoleNames.Admin, true),
                    };
                }
                // user must have access to parent folder
                if (_userPermissions.IsAuthorized(User, PermissionNames.Edit, permissions))
                {
                    // folder must have parentid and name must be valid
                    if (folder.ParentId != null && folder.IsPathValid())
                    {
                        // generate folder path
                        Folder parent = _folders.GetFolder(folder.ParentId.Value);
                        folder.Path = Utilities.UrlCombine(parent.Path, folder.Name);
                        if (!folder.Path.EndsWith("/"))
                        {
                            folder.Path = folder.Path + "/";
                        }

                        // set default storage provider if not specified
                        if (string.IsNullOrEmpty(folder.StorageProviderType))
                        {
                            folder.StorageProviderType = Constants.PrivateStorageProvider;
                        }

                        // system folders cannot be created through API
                        folder.IsSystem = false;

                        // add folder
                        folder = _folders.AddFolder(folder);

                        //create the folder in the provider
                        var folderProvider = _storageProviderFactory.GetProvider(folder);
                        await folderProvider.CreateFolderAsync(folder);

                        _syncManager.AddSyncEvent(_alias, EntityNames.Folder, folder.FolderId, SyncEventActions.Create);
                        _logger.Log(LogLevel.Information, this, LogFunction.Create, "Folder Added {Folder}", folder);
                    }
                    else
                    {
                        _logger.Log(LogLevel.Information, this, LogFunction.Create, "Folder Does Not Have Parent or Name Not Valid {Folder}", folder);
                        HttpContext.Response.StatusCode = (int)HttpStatusCode.Forbidden;
                        folder = null;
                    }
                }
                else
                {
                    _logger.Log(LogLevel.Error, this, LogFunction.Security, "Unauthorized Folder Post Attempt {Folder}", folder);
                    HttpContext.Response.StatusCode = (int)HttpStatusCode.Forbidden;
                    folder = null;
                }
            }
            else
            {
                _logger.Log(LogLevel.Error, this, LogFunction.Security, "Unauthorized Folder Post Attempt {Folder}", folder);
                HttpContext.Response.StatusCode = (int)HttpStatusCode.Forbidden;
                folder = null;
            }
            return folder;
        }

        // PUT api/<controller>/5
        [HttpPut("{id}")]
        [Authorize(Roles = RoleNames.Registered)]
        public async Task<Folder> PutAsync(int id, [FromBody] Folder folder)
        {
            var existing = _folders.GetFolder(id, false);
            if (ModelState.IsValid && folder.FolderId == id && folder.SiteId == _alias.SiteId &&
                existing != null && existing.SiteId == folder.SiteId && folder.FolderId != folder.ParentId &&
                _userPermissions.IsAuthorized(User, folder.SiteId, EntityNames.Folder, folder.FolderId, PermissionNames.Edit) &&
                _userPermissions.IsValid(User, folder.SiteId, EntityNames.Folder, folder.FolderId, folder.PermissionList))
            {
                List<Permission> permissions = new List<Permission>();
                if (folder.ParentId != null)
                {
                    // validate parent folder exists and belongs to this site
                    var parent = _folders.GetFolder(folder.ParentId.Value);
                    if (parent != null && parent.SiteId == _alias.SiteId)
                    {
                        permissions = parent.PermissionList;
                    }
                }
                else
                {
                    permissions = new List<Permission> {
                        new Permission(PermissionNames.Edit, RoleNames.Admin, true),
                    };
                }

                // folder name must be valid and user must have access to parent folder
                if (folder.IsPathValid() && _userPermissions.IsAuthorized(User, PermissionNames.Edit, permissions))
                {
                    if (folder.ParentId != null)
                    {
                        // generate folder path
                        Folder parent = _folders.GetFolder(folder.ParentId.Value);
                        folder.Path = Utilities.UrlCombine(parent.Path, folder.Name);
                        if (!folder.Path.EndsWith("/"))
                        {
                            folder.Path = folder.Path + "/";
                        }
                    }
                    else
                    {
                        folder.Path = ""; // only root folder has no parent
                    }

                    if (existing.IsSystem)
                    {
                        // system folders have some properties that cannot be changed
                        folder.ParentId = existing.ParentId;
                        folder.Name = existing.Name;
                        folder.Path = existing.Path;
                        folder.StorageProviderType = existing.StorageProviderType;
                        folder.PermissionList = existing.PermissionList;
                    }
                    else
                    {
                        // system folders cannot be created through API
                        folder.IsSystem = false;
                    }

                    // update folder
                    folder = _folders.UpdateFolder(folder);

                    // update all child folder paths
                    if (folder.Path != existing.Path) 
                    {
                        UpdateChildFoldersPath(folder);
                    }

                    // update folder provider
                    var folderProvider = _storageProviderFactory.GetProvider(folder);

                    //only move the folder if both the source and new storage providers are default storage providers and the folder exists in the source provider
                    if (existing.Path != folder.Path && existing.StorageProviderType == folder.StorageProviderType && await folderProvider.FolderExistsAsync(existing))
                    {
                        await folderProvider.MoveFolderAsync(existing, folder.Path);
                    }

                    _syncManager.AddSyncEvent(_alias, EntityNames.Folder, folder.FolderId, SyncEventActions.Update);
                    _logger.Log(LogLevel.Information, this, LogFunction.Update, "Folder Updated {Folder}", folder);

                    if (folder.UpdateSubfolderPermissions)
                    {
                        UpdateSubfoldersRecursively(folder.SiteId, folder.FolderId);
                        _logger.Log(LogLevel.Information, this, LogFunction.Update, "Subfolder Permissions Updated {Folder}", folder);
                    }
                }
                else
                {
                    _logger.Log(LogLevel.Information, this, LogFunction.Create, "Folder Name Not Valid or User Not Authorized To Access Folder {Folder}", folder);
                    HttpContext.Response.StatusCode = (int)HttpStatusCode.Forbidden;
                    folder = null;
                }
            }
            else
            {
                _logger.Log(LogLevel.Error, this, LogFunction.Security, "Unauthorized Folder Put Attempt  {Folder}", folder);
                HttpContext.Response.StatusCode = (int)HttpStatusCode.Forbidden;
                folder = null;
            }

            return folder;
        }

        private void UpdateSubfoldersRecursively(int siteId, int parentId)
        {
            var permissions = _permissionRepository.GetPermissions(siteId, EntityNames.Folder, parentId).ToList();

            foreach (var subfolder in _folders.GetFolders(siteId).Where(item => item.ParentId == parentId).ToList())
            {
                // remove existing permissions
                _permissionRepository.DeletePermissions(siteId, EntityNames.Folder, subfolder.FolderId);

                // add parent permissions
                foreach (Permission permission in permissions)
                {
                    _permissionRepository.AddPermission(new Permission
                    {
                        SiteId = siteId,
                        EntityName = EntityNames.Folder,
                        EntityId = subfolder.FolderId,
                        PermissionName = permission.PermissionName,
                        RoleId = permission.RoleId,
                        UserId = permission.UserId,
                        IsAuthorized = permission.IsAuthorized
                    });
                }

                _syncManager.AddSyncEvent(_alias, EntityNames.Folder, subfolder.FolderId, SyncEventActions.Update);

                if (_folders.GetFolders(siteId).Where(item => item.ParentId == subfolder.FolderId).Any())
                {
                    UpdateSubfoldersRecursively(siteId, subfolder.FolderId);
                }
            }
        }

        // DELETE api/<controller>/5
        [HttpDelete("{id}")]
        [Authorize(Roles = RoleNames.Registered)]
        public async Task Delete(int id)
        {
            var folder = _folders.GetFolder(id, false);
            if (folder != null && folder.SiteId == _alias.SiteId && _userPermissions.IsAuthorized(User, folder.SiteId, EntityNames.Folder, id, PermissionNames.Edit) && !folder.IsSystem)
            {
                var folderProvider = _storageProviderFactory.GetProvider(folder);
                if (folderProvider != null)
                {
                    await folderProvider.DeleteFolderAsync(folder);
                }

                // remove files from database
                foreach (var file in _files.GetFiles(id))
                {
                    _files.DeleteFile(file.FileId);
                }

                _folders.DeleteFolder(id);
                _syncManager.AddSyncEvent(_alias, EntityNames.Folder, folder.FolderId, SyncEventActions.Delete);
                _logger.Log(LogLevel.Information, this, LogFunction.Delete, "Folder Deleted {FolderId}", id);
            }
            else
            {
                _logger.Log(LogLevel.Error, this, LogFunction.Security, "Unauthorized Folder Delete Attempt {FolderId}", id);
                HttpContext.Response.StatusCode = (int)HttpStatusCode.Forbidden;
            }
        }

        [HttpGet("storageproviders")]
        public IList<StorageProvider> GetProviders()
        {
            return _serviceProvider.GetServices<IStorageProvider>()
                .Select(i => new StorageProvider
                {
                    DisplayName = i.DisplayName,
                    Type = $"{i.GetType().FullName}, {i.GetType().Assembly.GetName().Name}",
                    ControlType = i.SettingControlType
                })
                .OrderBy(i => i.Type switch
                {
                    Constants.PublicStorageProvider => 1,
                    Constants.PrivateStorageProvider => 2,
                    _ => 3
                })
                .ThenBy(i => i.DisplayName)
                .ToList();

        }

        private void UpdateChildFoldersPath(Folder folder)
        {
            var childFolders = _folders.GetFolders(folder.SiteId).Where(i => i.ParentId == folder.FolderId);
            foreach(var childFolder in childFolders)
            {
                childFolder.Path = Utilities.UrlCombine(folder.Path, childFolder.Name);
                if (!childFolder.Path.EndsWith("/"))
                {
                    childFolder.Path = childFolder.Path + "/";
                }
                _folders.UpdateFolder(childFolder);

                UpdateChildFoldersPath(childFolder);
            }
        }
    }
}
