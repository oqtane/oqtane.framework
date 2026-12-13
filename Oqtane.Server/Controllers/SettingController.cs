using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OAuth;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Oqtane.Enums;
using Oqtane.Infrastructure;
using Oqtane.Models;
using Oqtane.Repository;
using Oqtane.Security;
using Oqtane.Services;
using Oqtane.Shared;

namespace Oqtane.Controllers
{
    [Route(ControllerRoutes.ApiRoute)]
    public class SettingController : Controller
    {
        private readonly ISettingRepository _settings;
        private readonly IPageModuleRepository _pageModules;
        private readonly IRoleRepository _roles;
        private readonly IUserPermissions _userPermissions;
        private readonly IVisitorCookieService _visitorCookieService;
        private readonly ISyncManager _syncManager;

        private readonly IOptions<CookieAuthenticationOptions> _cookieOptions;
        private readonly IOptionsSnapshot<CookieAuthenticationOptions> _cookieOptionsSnapshot;
        private readonly IOptionsMonitorCache<CookieAuthenticationOptions> _cookieOptionsMonitorCache;

        private readonly IOptions<OpenIdConnectOptions> _oidcOptions;
        private readonly IOptionsSnapshot<OpenIdConnectOptions> _oidcOptionsSnapshot;
        private readonly IOptionsMonitorCache<OpenIdConnectOptions> _oidcOptionsMonitorCache;

        private readonly IOptions<OAuthOptions> _oauthOptions;
        private readonly IOptionsSnapshot<OAuthOptions> _oauthOptionsSnapshot;
        private readonly IOptionsMonitorCache<OAuthOptions> _oauthOptionsMonitorCache;

        private readonly IOptions<IdentityOptions> _identityOptions;
        private readonly IOptionsSnapshot<IdentityOptions> _identityOptionsSnapshot;
        private readonly IOptionsMonitorCache<IdentityOptions> _identityOptionsMonitorCache;

        private readonly ILogManager _logger;
        private readonly Alias _alias;

        // list of site setting names that are only available to the host user
        // this should be replaced in the future with a more robust approach such as a "HostOnly" property on the Setting model (which will require a major refactoring of the Setting API)
        private readonly string _hostSiteSettingNames = 
            // site settings
            "SMTPHost,SMTPPort,SMTPSSL,SMTPAuthentication,SMTPUsername,SMTPPassword,SMTPAuthority,SMTPClientId,SMTPClientSecret,SMTPScopes,SMTPSender,NotificationRetention," +
            // user management settings
            "LoginOptions:AllowSiteLogin,LoginOptions:TwoFactor,LoginOptions:LoginLink,LoginOptions:Passkeys,LoginOptions:RegisterUrl,LoginOptions:RequireConfirmedEmail,LoginOptions:ProfileDisplayName,LoginOptions:ProfileUrl,LoginOptions:CookieName,LoginOptions:CookieDomain,LoginOptions:CookieExpiration,LoginOptions:AlwaysRemember,LoginOptions:LogoutEverywhere,IdentityOptions:Password:RequiredLength,IdentityOptions:Password:RequiredUniqueChars,IdentityOptions:Password:RequireDigit,IdentityOptions:Password:RequireUppercase,IdentityOptions:Password:RequireLowercase,IdentityOptions:Password:RequireNonAlphanumeric,IdentityOptions:Lockout:MaxFailedAccessAttempts,IdentityOptions:Lockout:DefaultLockoutTimeSpan,ExternalLogin:Provider,ExternalLogin:ProviderType,ExternalLogin:ProviderName,ExternalLogin:Authority,ExternalLogin:MetadataUrl,ExternalLogin:AuthorizationUrl,ExternalLogin:TokenUrl,ExternalLogin:UserInfoUrl,ExternalLogin:ClientId,ExternalLogin:ClientSecret,ExternalLogin:AuthResponseType,ExternalLogin:RequireNonce,ExternalLogin:SingleLogout,ExternalLogin:Scopes,ExternalLogin:Parameters,ExternalLogin:PKCE,ExternalLogin:ReviewClaims,ExternalLogin:IdentifierClaimType,ExternalLogin:NameClaimType,ExternalLogin:EmailClaimType,ExternalLogin:RoleClaimType,ExternalLogin:RoleClaimMappings,ExternalLogin:SynchronizeRoles,ExternalLogin:ProfileClaimTypes,ExternalLogin:SaveTokens,ExternalLogin:DomainFilter,ExternalLogin:CreateUsers,ExternalLogin:VerifyUsers,ExternalLogin:AllowHostRole,JwtOptions:Secret,JwtOptions:Issuer,JwtOptions:Audience,JwtOptions:Lifetime";

        public SettingController(ISettingRepository settings, IPageModuleRepository pageModules, IRoleRepository roles, IUserPermissions userPermissions, IVisitorCookieService visitorCookieService, ITenantManager tenantManager, ISyncManager syncManager, 
            IOptions<CookieAuthenticationOptions> cookieOptions, IOptionsSnapshot<CookieAuthenticationOptions> cookieOptionsSnapshot, IOptionsMonitorCache<CookieAuthenticationOptions> cookieOptionsMonitorCache,
            IOptions<OpenIdConnectOptions> oidcOptions, IOptionsSnapshot<OpenIdConnectOptions> oidcOptionsSnapshot, IOptionsMonitorCache<OpenIdConnectOptions> oidcOptionsMonitorCache,
            IOptions<OAuthOptions> oauthOptions, IOptionsSnapshot<OAuthOptions> oauthOptionsSnapshot, IOptionsMonitorCache<OAuthOptions> oauthOptionsMonitorCache,
            IOptions<IdentityOptions> identityOptions, IOptionsSnapshot<IdentityOptions> identityOptionsSnapshot, IOptionsMonitorCache<IdentityOptions> identityOptionsMonitorCache, 
            ILogManager logger)
        {
            _settings = settings;
            _pageModules = pageModules;
            _roles = roles;
            _userPermissions = userPermissions;
            _visitorCookieService = visitorCookieService;
            _syncManager = syncManager;
            _cookieOptions = cookieOptions;
            _cookieOptionsSnapshot = cookieOptionsSnapshot;
            _cookieOptionsMonitorCache = cookieOptionsMonitorCache;
            _oidcOptions = oidcOptions;
            _oidcOptionsSnapshot = oidcOptionsSnapshot;
            _oidcOptionsMonitorCache = oidcOptionsMonitorCache;
            _oauthOptions = oauthOptions;
            _oauthOptionsSnapshot = oauthOptionsSnapshot;
            _oauthOptionsMonitorCache = oauthOptionsMonitorCache;
            _identityOptions = identityOptions;
            _identityOptionsSnapshot = identityOptionsSnapshot;
            _identityOptionsMonitorCache = identityOptionsMonitorCache;
            _logger = logger;
            _alias = tenantManager.GetAlias();
        }

        // GET: api/<controller>
        [HttpGet]
        public IEnumerable<Setting> Get(string entityName, int entityId)
        {
            List<Setting> settings = new List<Setting>();
            foreach(var setting in _settings.GetSettings(entityName, entityId))
            {
                if (IsAuthorized(entityName, entityId, PermissionNames.View, setting.SettingName))
                {
                    settings.Add(setting);
                }
            }
            if (FilterPrivate(entityName, entityId))
            {
                settings = settings.Where(item => !item.IsPrivate).ToList();
            }
            return settings;
        }

        // GET api/<controller>/5/xxx
        [HttpGet("{id}/{entityName}")]
        public Setting Get(int id, string entityName)
        {
            Setting setting = _settings.GetSetting(entityName, id);
            if (setting != null && IsAuthorized(setting.EntityName, setting.EntityId, PermissionNames.View, setting.SettingName))
            {
                if (FilterPrivate(entityName, setting.EntityId) && setting.IsPrivate)
                {
                    setting = null;
                }
                return setting;
            }
            else
            {
                if (setting != null && FormatName(entityName) != EntityNames.Visitor)
                {
                    _logger.Log(LogLevel.Error, this, LogFunction.Read, "User Not Authorized To Access SettingId {SettingId} For EntityName {EntityName} ", id, entityName);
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
        public Setting Post([FromBody] Setting setting)
        {
            if (ModelState.IsValid && IsAuthorized(setting.EntityName, setting.EntityId, PermissionNames.Edit, setting.SettingName))
            {
                setting = _settings.AddSetting(setting);
                AddSyncEvent(setting.EntityName, setting.EntityId, setting.SettingId, SyncEventActions.Create);
                _logger.Log(LogLevel.Information, this, LogFunction.Create, "Setting Added {Setting}", setting);
            }
            else
            {
                if (FormatName(setting.EntityName) != EntityNames.Visitor)
                {
                    _logger.Log(LogLevel.Error, this, LogFunction.Create, "User Not Authorized To Add Setting {Setting}", setting);
                    HttpContext.Response.StatusCode = (int)HttpStatusCode.Forbidden;
                }
                setting = null;
            }
            return setting;
        }

        // PUT api/<controller>/5
        [HttpPut("{id}")]
        public Setting Put(int id, [FromBody] Setting setting)
        {
            var existing = _settings.GetSetting(setting.EntityName, id);
            if (ModelState.IsValid && existing != null && IsAuthorized(existing.EntityName, existing.EntityId, PermissionNames.Edit, existing.SettingName) &&
                setting.SettingId == existing.SettingId && setting.EntityName == existing.EntityName && setting.EntityId == existing.EntityId && setting.SettingName == existing.SettingName)
            {
                setting = _settings.UpdateSetting(setting);
                AddSyncEvent(setting.EntityName, setting.EntityId, setting.SettingId, SyncEventActions.Update);
                _logger.Log(LogLevel.Information, this, LogFunction.Update, "Setting Updated {Setting}", setting);
            }
            else
            {
                if (FormatName(setting.EntityName) != EntityNames.Visitor)
                {
                    _logger.Log(LogLevel.Error, this, LogFunction.Update, "User Not Authorized To Update Setting {Setting}", setting);
                    HttpContext.Response.StatusCode = (int)HttpStatusCode.Forbidden;
                }
                setting = null;
            }
            return setting;
        }

        // PUT api/<controller>/site/1/settingname/x/false
        [HttpPut("{entityName}/{entityId}/{settingName}/{settingValue}/{isPrivate}")]
        public void Put(string entityName, int entityId, string settingName, string settingValue, bool isPrivate)
        {
            if (IsAuthorized(entityName, entityId, PermissionNames.Edit, settingName))
            {
                Setting setting = _settings.GetSetting(entityName, entityId, settingName);
                if (setting == null)
                {
                    setting = new Setting();
                    setting.EntityName = entityName;
                    setting.EntityId = entityId;
                    setting.SettingName = settingName;
                    setting.SettingValue = settingValue;
                    setting.IsPrivate = isPrivate;
                    setting = _settings.AddSetting(setting);
                    AddSyncEvent(setting.EntityName, setting.EntityId, setting.SettingId, SyncEventActions.Create);
                    _logger.Log(LogLevel.Information, this, LogFunction.Update, "Setting Created {Setting}", setting);
                }
                else
                {
                    if (setting.SettingValue != settingValue || setting.IsPrivate != isPrivate)
                    {
                        setting.SettingValue = settingValue;
                        setting.IsPrivate = isPrivate;
                        setting = _settings.UpdateSetting(setting);
                        AddSyncEvent(setting.EntityName, setting.EntityId, setting.SettingId, SyncEventActions.Update);
                        _logger.Log(LogLevel.Information, this, LogFunction.Update, "Setting Updated {Setting}", setting);
                    }
                }
            }
            else
            {
                _logger.Log(LogLevel.Error, this, LogFunction.Update, "User Not Authorized To Add Or Update Setting For {EntityName}:{EntityId}", entityName, entityId);
                HttpContext.Response.StatusCode = (int)HttpStatusCode.Forbidden;
            }
        }

        // PUT api/<controller>/site/1
        [HttpPut("{entityName}/{entityId}")]
        public void Put(string entityName, int entityId, [FromBody] List<Setting> settings)
        {
            if (ModelState.IsValid && settings != null && !settings.Any(item => item.EntityName != entityName || item.EntityId != entityId))
            {
                var existingSettings = _settings.GetSettings(entityName, entityId).ToList();
                foreach (Setting setting in settings)
                {
                    if (IsAuthorized(setting.EntityName, setting.EntityId, PermissionNames.Edit, setting.SettingName))
                    {
                        Setting existing = existingSettings.FirstOrDefault(item => item.SettingName.Equals(setting.SettingName, StringComparison.OrdinalIgnoreCase));
                        if (existing == null)
                        {
                            setting.SettingId = 0; // initialize
                            existing = _settings.AddSetting(setting);
                            AddSyncEvent(existing.EntityName, existing.EntityId, existing.SettingId, SyncEventActions.Create);
                            _logger.Log(LogLevel.Information, this, LogFunction.Update, "Setting Created {Setting}", existing);

                        }
                        else
                        {
                            // note that setting.SettingId will be 0 or -1 if the Settings were converted from a Dictionary in the SettingService
                            if (existing.SettingValue != setting.SettingValue || (existing.IsPrivate != setting.IsPrivate && setting.SettingId != 0))
                            {
                                existing.SettingValue = setting.SettingValue;
                                existing.IsPrivate = setting.IsPrivate;
                                existing = _settings.UpdateSetting(existing);
                                AddSyncEvent(existing.EntityName, existing.EntityId, existing.SettingId, SyncEventActions.Update);
                                _logger.Log(LogLevel.Information, this, LogFunction.Update, "Setting Updated {Setting}", existing);
                            }
                        }
                    }
                }
            }
            else
            {
                _logger.Log(LogLevel.Error, this, LogFunction.Update, "User Not Authorized To Update Settings For {EntityName}:{EntityId}", entityName, entityId);
                HttpContext.Response.StatusCode = (int)HttpStatusCode.Forbidden;
            }
        }

        // DELETE api/<controller>/site/1/settingname/settingid
        [HttpDelete("{entityName}/{entityId}/{settingName}")]
        public void Delete(string entityName, int entityId, string settingName)
        {
            Setting setting = _settings.GetSetting(entityName, entityId, settingName);
            if (setting != null && IsAuthorized(setting.EntityName, setting.EntityId, PermissionNames.Edit, setting.SettingName))
            {
                _settings.DeleteSetting(setting.EntityName, setting.SettingId);
                AddSyncEvent(setting.EntityName, setting.EntityId, setting.SettingId, SyncEventActions.Delete);
                _logger.Log(LogLevel.Information, this, LogFunction.Delete, "Setting Deleted {Setting}", setting);
            }
            else
            {
                if (FormatName(entityName) != EntityNames.Visitor)
                {
                    _logger.Log(LogLevel.Error, this, LogFunction.Delete, "Setting Does Not Exist Or User Not Authorized To Delete Setting For EntityName {EntityName} EntityId {EntityId} SettingName {SettingName}", entityName, entityId, settingName);
                    HttpContext.Response.StatusCode = (int)HttpStatusCode.Forbidden;
                }
            }
        }

        // DELETE api/<controller>/1/site
        [HttpDelete("{id}/{entityName}")]
        public void Delete(int id, string entityName)
        {
            Setting setting = _settings.GetSetting(entityName, id);
            if (setting != null && IsAuthorized(setting.EntityName, setting.EntityId, PermissionNames.Edit, setting.SettingName))
            {
                _settings.DeleteSetting(setting.EntityName, setting.SettingId);
                AddSyncEvent(setting.EntityName, setting.EntityId, setting.SettingId, SyncEventActions.Delete);
                _logger.Log(LogLevel.Information, this, LogFunction.Delete, "Setting Deleted {Setting}", setting);
            }
            else
            {
                if (FormatName(entityName) != EntityNames.Visitor)
                {
                    _logger.Log(LogLevel.Error, this, LogFunction.Delete, "Setting Does Not Exist Or User Not Authorized To Delete Setting For SettingId {SettingId} For EntityName {EntityName} ", id, entityName);
                    HttpContext.Response.StatusCode = (int)HttpStatusCode.Forbidden;
                }
            }
        }

        // GET: api/<controller>/entitynames
        [HttpGet("entitynames")]
        [Authorize(Roles = RoleNames.Admin)]
        public IEnumerable<string> GetEntityNames()
        {
            return _settings.GetEntityNames();
        }

        // GET: api/<controller>/entityids?entityname=x
        [HttpGet("entityids")]
        [Authorize(Roles = RoleNames.Admin)]
        public IEnumerable<int> GetEntityIds(string entityName)
        {
            return _settings.GetEntityIds(entityName);
        }

        // POST api/<controller>/import?settings=x
        [HttpPost("import")]
        [Authorize(Roles = RoleNames.Host)]
        public Result Import([FromBody] Result settings)
        {
            if (ModelState.IsValid && !string.IsNullOrEmpty(settings.Message))
            {
                int rows = 0;

                using (StringReader reader = new StringReader(settings.Message))
                {
                    // regex to split by comma - ignoring commas within double quotes
                    string pattern = ",(?=(?:[^\"]*\"[^\"]*\")*[^\"]*$)";
                    string row;

                    while ((row = reader.ReadLine()) != null)
                    {
                        List<string> cols = new List<string>();
                        string col = "";
                        int startIndex = 0;

                        MatchCollection matches = Regex.Matches(row, pattern);
                        foreach (Match match in matches)
                        {
                            col = row.Substring(startIndex, match.Index - startIndex);
                            if (col.StartsWith("\"") && col.EndsWith("\""))
                            {
                               col = col.Substring(1, col.Length - 2).Replace("\"\"", "\"");
                            }
                            cols.Add(col.Trim());
                            startIndex = match.Index + match.Length;
                        }
                        col = row.Substring(startIndex);
                        if (col.StartsWith("\"") && col.EndsWith("\""))
                        {
                            col = col.Substring(1, col.Length - 2).Replace("\"\"", "\"");
                        }
                        cols.Add(col.Trim());

                        if (cols.Count == 5 && cols[0].ToLower() != "entity" && int.TryParse(cols[1], out int entityId) && bool.TryParse(cols[4], out bool isPrivate))
                        {
                            var setting = _settings.GetSetting(cols[0], entityId, cols[2]);
                            if (setting == null)
                            {
                                setting = new Setting { EntityName = cols[0], EntityId = entityId, SettingName = cols[2], SettingValue = cols[3], IsPrivate = isPrivate };
                                _settings.AddSetting(setting);
                                AddSyncEvent(setting.EntityName, setting.EntityId, setting.SettingId, SyncEventActions.Create);
                            }
                            else
                            {
                                setting.SettingValue = cols[3];
                                setting.IsPrivate = isPrivate;
                                _settings.UpdateSetting(setting);
                                AddSyncEvent(setting.EntityName, setting.EntityId, setting.SettingId, SyncEventActions.Update);
                            }
                            rows++;
                        }
                    }
                }

                _logger.Log(LogLevel.Information, this, LogFunction.Create, "Settings Imported {Settings}", settings.Message);
                settings.Message = $"{rows} Settings Imported";
                settings.Success = true;
                return settings;
            }
            else
            {
                _logger.Log(LogLevel.Error, this, LogFunction.Security, "Unauthorized Settings Import Attempt {Settings}", settings.Message);
                HttpContext.Response.StatusCode = (int)HttpStatusCode.Forbidden;
                settings.Message = "";
                settings.Success = false;
                return settings;
            }
        }

        // DELETE api/<controller>/clear
        [HttpDelete("clear")]
        [Authorize(Roles = RoleNames.Admin)]
        public void Clear()
        {
            (_cookieOptions as SiteOptionsManager<CookieAuthenticationOptions>).Reset();
            (_cookieOptionsSnapshot as SiteOptionsManager<CookieAuthenticationOptions>).Reset();
            _cookieOptionsMonitorCache.Clear();

            (_oidcOptions as SiteOptionsManager<OpenIdConnectOptions>).Reset();
            (_oidcOptionsSnapshot as SiteOptionsManager<OpenIdConnectOptions>).Reset();
            _oidcOptionsMonitorCache.Clear();

            (_oauthOptions as SiteOptionsManager<OAuthOptions>).Reset();
            (_oauthOptionsSnapshot as SiteOptionsManager<OAuthOptions>).Reset();
            _oauthOptionsMonitorCache.Clear();

            (_identityOptions as SiteOptionsManager<IdentityOptions>).Reset();
            (_identityOptionsSnapshot as SiteOptionsManager<IdentityOptions>).Reset();
            _identityOptionsMonitorCache.Clear();

            _logger.Log(LogLevel.Information, this, LogFunction.Other, "Site Options Cache Cleared");
        }

        private bool IsAuthorized(string entityName, int entityId, string permissionName, string settingName)
        {
            bool authorized = false;

            entityName = FormatName(entityName);
            permissionName = FormatName(permissionName);
            settingName = settingName.Trim();

            if (entityName == EntityNames.PageModule)
            {
                entityName = EntityNames.Module;
                entityId = _pageModules.GetPageModule(entityId).ModuleId;
            }

            switch (FormatName(entityName))
            {
                case EntityNames.Tenant:
                case EntityNames.ModuleDefinition:
                case EntityNames.Host:
                case EntityNames.Job:
                case EntityNames.Theme:
                    if (FormatName(permissionName) == PermissionNames.Edit)
                    {
                        authorized = User.IsInRole(RoleNames.Host);
                    }
                    else
                    {
                        authorized = true;
                    }
                    break;
                case EntityNames.Site:
                    if (entityId == _alias.SiteId)
                    {
                        if (FormatName(permissionName) == PermissionNames.Edit)
                        {
                            authorized = User.IsInRole(RoleNames.Admin);
                        }
                        else
                        {
                            authorized = true;
                        }
                        if (authorized && _hostSiteSettingNames.ToLower().Split(',').Contains(settingName.ToLower().Trim()))
                        {
                            authorized = User.IsInRole(RoleNames.Host);
                        }
                    }
                    break;
                case EntityNames.Role:
                    var role = _roles.GetRole(entityId);
                    if (role != null && role.SiteId == _alias.SiteId)
                    {
                        if (FormatName(permissionName) == PermissionNames.Edit)
                        {
                            authorized = User.IsInRole(RoleNames.Admin);
                        }
                        else
                        {
                            authorized = true;
                        }
                    }
                    break;
                case EntityNames.Page:
                case EntityNames.Module:
                case EntityNames.Folder:
                    authorized = _userPermissions.IsAuthorized(User, _alias.SiteId, entityName, entityId, permissionName);
                    break;
                case EntityNames.User:
                    authorized = _userPermissions.IsAuthorized(User, _alias.SiteId, entityName, -1, PermissionNames.Write, RoleNames.Admin) || (_userPermissions.GetUser(User).UserId == entityId);
                    break;
                case EntityNames.Visitor:
                    authorized = User.IsInRole(RoleNames.Admin);
                    if (!authorized)
                    {
                        authorized = (entityId == _visitorCookieService.GetVisitor(_alias.SiteId).VisitorId);
                    }
                    break;
                default: // custom entity
                    authorized = true;
                    if (FormatName(permissionName) == PermissionNames.Edit)
                    {
                        if (entityId == -1)
                        {
                            authorized = User.IsInRole(entityName.ToLower().StartsWith("master:") ? RoleNames.Host : RoleNames.Admin);
                        }
                        else
                        {
                            authorized = _userPermissions.IsAuthorized(User, _alias.SiteId, entityName, entityId, permissionName);
                        }
                    }
                    break;
            }
            return authorized;
        }

        private bool FilterPrivate(string entityName, int entityId)
        {
            bool filter = false;
            switch (FormatName(entityName))
            {
                case EntityNames.Tenant:
                case EntityNames.ModuleDefinition:
                case EntityNames.Host:
                case EntityNames.Job:
                case EntityNames.Theme:
                    filter = !User.IsInRole(RoleNames.Host);
                    break;
                case EntityNames.Site:
                    filter = !(entityId == _alias.SiteId && User.IsInRole(RoleNames.Admin));
                    break;
                case EntityNames.Role:
                    var role = _roles.GetRole(entityId);
                    filter = !(role != null && role.SiteId == _alias.SiteId && User.IsInRole(RoleNames.Admin));
                    break;
                case EntityNames.Page:
                case EntityNames.Module:
                case EntityNames.Folder:
                    filter = !_userPermissions.IsAuthorized(User, _alias.SiteId, entityName, entityId, PermissionNames.Edit);
                    break;
                case EntityNames.User:
                    filter = !_userPermissions.IsAuthorized(User, _alias.SiteId, entityName, -1, PermissionNames.Write, RoleNames.Admin) && _userPermissions.GetUser(User).UserId != entityId;
                    break;
                case EntityNames.Visitor:
                    if (!User.IsInRole(RoleNames.Admin))
                    {
                        filter = (entityId != _visitorCookieService.GetVisitor(_alias.SiteId).VisitorId);
                    }
                    break;
                default: // custom entity
                    filter = !User.IsInRole(entityName.ToLower().StartsWith("master:") ? RoleNames.Host : RoleNames.Admin) && !_userPermissions.IsAuthorized(User, _alias.SiteId, entityName, entityId, PermissionNames.Edit);
                    break;
            }
            return filter;
        }

        private void AddSyncEvent(string EntityName, int EntityId, int SettingId, string Action)
        {
            _syncManager.AddSyncEvent(_alias, FormatName(EntityName) + "Setting", SettingId, Action);

            switch (FormatName(EntityName))
            {
                case EntityNames.Module:
                case EntityNames.Page:
                case EntityNames.Site:
                    _syncManager.AddSyncEvent(_alias, EntityNames.Site, _alias.SiteId, SyncEventActions.Refresh);
                    break;
                case EntityNames.User:
                    _syncManager.AddSyncEvent(_alias, EntityName, EntityId, SyncEventActions.Update);
                    break;
            }
        }

        private string FormatName(string name)
        {
            name = name.Trim();
            if (!string.IsNullOrEmpty(name))
            {
                // entity names and permission names are case sensitive
                name = name.Substring(0, 1).ToUpper() + name.Substring(1).ToLower();
            }
            return name;
        }
    }
}
