using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Oqtane.Enums;
using Oqtane.Infrastructure;
using Oqtane.Models;
using Oqtane.Repository;
using Oqtane.Security;
using Oqtane.Shared;

namespace Oqtane.Controllers
{
    [Route(ControllerRoutes.ApiRoute)]
    public class UserRoleController : Controller
    {
        private readonly IUserRoleRepository _userRoles;
        private readonly IRoleRepository _roles;
        private readonly IUserPermissions _userPermissions;
        private readonly ISyncManager _syncManager;
        private readonly ILogManager _logger;
        private readonly Alias _alias;

        public UserRoleController(IUserRoleRepository userRoles, IRoleRepository roles, IUserPermissions userPermissions, ITenantManager tenantManager, ISyncManager syncManager, ILogManager logger)
        {
            _userRoles = userRoles;
            _roles = roles;
            _userPermissions = userPermissions;
            _syncManager = syncManager;
            _logger = logger;
            _alias = tenantManager.GetAlias();
        }

        // GET: api/<controller>?siteid=x&userid=y&rolename=z
        [HttpGet]
        [Authorize(Roles = RoleNames.Registered)]
        public IEnumerable<UserRole> Get(string siteid, string userid = null, string rolename = null)
        {
            int SiteId;
            int UserId = -1;
            if (int.TryParse(siteid, out SiteId) && SiteId == _alias.SiteId && (userid != null && int.TryParse(userid, out UserId) || rolename != null))
            {
                if (IsAuthorized(UserId, rolename, SiteId))
                {
                    var userroles = _userRoles.GetUserRoles(SiteId).ToList();
                    if (UserId != -1)
                    {
                        userroles = userroles.Where(item => item.UserId == UserId).ToList();
                    }
                    if (rolename != null)
                    {
                        userroles = userroles.Where(item => item.Role.Name == rolename).ToList();
                    }
                    var user = _userPermissions.GetUser();
                    for (int i = 0; i < userroles.Count(); i++)
                    {
                        userroles[i] = Filter(userroles[i], user.UserId);
                    }
                    return userroles.OrderBy(u => u.User.DisplayName);

                }
                else
                {
                    _logger.Log(LogLevel.Error, this, LogFunction.Security, "Unauthorized UserRole Get Attempt For Site {SiteId} User {UserId} Role {RoleName}", siteid, userid, rolename);
                    HttpContext.Response.StatusCode = (int)HttpStatusCode.Forbidden;
                    return null;
                }
            }
            else
            {
                _logger.Log(LogLevel.Error, this, LogFunction.Security, "Unauthorized UserRole Get Attempt For Site {SiteId} User {UserId} Role {RoleName}", siteid, userid, rolename);
                HttpContext.Response.StatusCode = (int)HttpStatusCode.Forbidden;
                return null;
            }
        }
        
        // GET api/<controller>/5
        [HttpGet("{id}")]
        [Authorize(Roles = RoleNames.Registered)]
        public UserRole Get(int id)
        {
            var userrole = _userRoles.GetUserRole(id);
            if (userrole != null && (userrole.Role.SiteId == _alias.SiteId || (userrole.Role.SiteId == null && User.IsInRole(RoleNames.Host))) && IsAuthorized(userrole.UserId, userrole.Role.Name, userrole.Role.SiteId ?? -1))
            {
                return Filter(userrole, _userPermissions.GetUser().UserId);
            }
            else
            {
                if (userrole != null)
                {
                    _logger.Log(LogLevel.Error, this, LogFunction.Security, "Unauthorized User Role Get Attempt {UserRoleId}", id);
                    HttpContext.Response.StatusCode = (int)HttpStatusCode.Forbidden;
                }
                else
                {
                    HttpContext.Response.StatusCode = (int)HttpStatusCode.NotFound;
                }
                return null;
            }
        }

        private bool IsAuthorized(int userId, string roleName, int siteId)
        {
            bool authorized = true;
            if (userId != -1)
            {
                authorized = (_userPermissions.GetUser(User).UserId == userId);
            }
            if (authorized && !string.IsNullOrEmpty(roleName))
            {
                authorized = User.IsInRole(roleName);
            }
            if (!authorized)
            {
                authorized = _userPermissions.IsAuthorized(User, siteId, EntityNames.UserRole, -1, PermissionNames.Write, RoleNames.Admin);
            }
            return authorized;
        }

        private UserRole Filter(UserRole userrole, int userid)
        {
            // clone object to avoid mutating cache 
            UserRole filtered = null;

            if (userrole != null)
            {
                filtered = new UserRole();

                // include public properties
                filtered.UserRoleId = userrole.UserRoleId;
                filtered.UserId = userrole.UserId;
                filtered.RoleId = userrole.RoleId;

                filtered.User = new User();
                filtered.User.SiteId = userrole.User.SiteId;
                filtered.User.UserId = userrole.User.UserId;
                filtered.User.Username = userrole.User.Username;
                filtered.User.DisplayName = userrole.User.DisplayName;

                // include private properties if authenticated user is accessing their own user account or is an administrator
                if (_userPermissions.IsAuthorized(User, userrole.User.SiteId, EntityNames.UserRole, -1, PermissionNames.Write, RoleNames.Admin))
                {
                    filtered.EffectiveDate = userrole.EffectiveDate;
                    filtered.ExpiryDate = userrole.ExpiryDate;
                    filtered.User.Email = userrole.User.Email;
                    filtered.User.LastLoginOn = userrole.User.LastLoginOn;
                    filtered.User.IsDeleted = userrole.User.IsDeleted;
                }

                filtered.Role = new Role();
                filtered.Role.SiteId = userrole.Role.SiteId;
                filtered.Role.RoleId = userrole.Role.RoleId;
                filtered.Role.Name = userrole.Role.Name;
            }

            return filtered;
        }

        // POST api/<controller>
        [HttpPost]
        [Authorize(Policy = $"{EntityNames.UserRole}:{PermissionNames.Write}:{RoleNames.Admin}")]
        public UserRole Post([FromBody] UserRole userRole)
        {
            if (ModelState.IsValid && UserRoleValid(userRole))
            {
                userRole = _userRoles.AddUserRole(userRole);
                _syncManager.AddSyncEvent(_alias, EntityNames.UserRole, userRole.UserRoleId, SyncEventActions.Create);
                _syncManager.AddSyncEvent(_alias, EntityNames.User, userRole.UserId, SyncEventActions.Reload);
                _logger.Log(LogLevel.Information, this, LogFunction.Create, "User Role Added {UserRole}", userRole);
            }
            else
            {
                _logger.Log(LogLevel.Error, this, LogFunction.Security, "Unauthorized UserRole Post Attempt {UserRole}", userRole);
                HttpContext.Response.StatusCode = (int)HttpStatusCode.Forbidden;
                userRole = null;
            }
            return userRole;
        }

        // PUT api/<controller>/5
        [HttpPut("{id}")]
        [Authorize(Policy = $"{EntityNames.UserRole}:{PermissionNames.Write}:{RoleNames.Admin}")]
        public UserRole Put(int id, [FromBody] UserRole userRole)
        {
            var existing = _userRoles.GetUserRole(userRole.UserRoleId, false);
            if (ModelState.IsValid && existing != null && existing.UserRoleId == id)
            {
                // userid, roleid cannot be modified
                existing.EffectiveDate = userRole.EffectiveDate;
                existing.ExpiryDate = userRole.ExpiryDate;
                userRole = _userRoles.UpdateUserRole(existing);
                _syncManager.AddSyncEvent(_alias, EntityNames.UserRole, userRole.UserRoleId, SyncEventActions.Update);
                _syncManager.AddSyncEvent(_alias, EntityNames.User, userRole.UserId, SyncEventActions.Reload);
                _logger.Log(LogLevel.Information, this, LogFunction.Update, "User Role Updated {UserRole}", userRole);
            }
            else
            {
                _logger.Log(LogLevel.Error, this, LogFunction.Security, "Unauthorized User Role Put Attempt {UserRole}", userRole);
                HttpContext.Response.StatusCode = (int)HttpStatusCode.Forbidden;
                userRole = null;
            }
            return userRole;
        }

        // DELETE api/<controller>/5
        [HttpDelete("{id}")]
        [Authorize(Policy = $"{EntityNames.UserRole}:{PermissionNames.Write}:{RoleNames.Admin}")]
        public void Delete(int id)
        {
            UserRole userRole = _userRoles.GetUserRole(id);
            if (userRole != null && userRole.UserRoleId == id)
            {
                if (userRole.Role.Name == RoleNames.Registered)
                {
                    userRole.ExpiryDate = DateTime.UtcNow;
                    _userRoles.UpdateUserRole(userRole);
                    _syncManager.AddSyncEvent(_alias, EntityNames.UserRole, userRole.UserRoleId, SyncEventActions.Update);
                    _syncManager.AddSyncEvent(_alias, EntityNames.User, userRole.UserId, SyncEventActions.Reload);
                    _logger.Log(LogLevel.Information, this, LogFunction.Update, "User Role Updated {UserRole}", userRole);
                }
                else
                {
                    _userRoles.DeleteUserRole(id);
                    _syncManager.AddSyncEvent(_alias, EntityNames.UserRole, userRole.UserRoleId, SyncEventActions.Delete);
                    _syncManager.AddSyncEvent(_alias, EntityNames.User, userRole.UserId, SyncEventActions.Reload);
                    _logger.Log(LogLevel.Information, this, LogFunction.Delete, "User Role Deleted {UserRole}", userRole);
                }

                if (userRole.Role.Name == RoleNames.Host)
                {
                    // add site specific user roles to preserve user access
                    var role = _roles.GetRoles(_alias.SiteId).FirstOrDefault(item => item.Name == RoleNames.Registered);
                    userRole = _userRoles.AddUserRole(new UserRole { UserId = userRole.UserId, RoleId = role.RoleId, EffectiveDate = null, ExpiryDate = null });
                    _logger.Log(LogLevel.Information, this, LogFunction.Create, "User Role Added {UserRole}", userRole);
                    role = _roles.GetRoles(_alias.SiteId).FirstOrDefault(item => item.Name == RoleNames.Admin);
                    userRole = _userRoles.AddUserRole(new UserRole { UserId = userRole.UserId, RoleId = role.RoleId, EffectiveDate = null, ExpiryDate = null });
                    _logger.Log(LogLevel.Information, this, LogFunction.Create, "User Role Added {UserRole}", userRole);
                }
            }
            else
            {
                _logger.Log(LogLevel.Error, this, LogFunction.Security, "Unauthorized User Role Delete Attempt {UserRoleId}", id);
                HttpContext.Response.StatusCode = (int)HttpStatusCode.Forbidden;
            }
        }

        private bool UserRoleValid(UserRole userRole)
        {
            var valid = false;
            userRole.Role = _roles.GetRole(userRole.RoleId);
            if (userRole.Role != null && (userRole.User == null || userRole.UserId == userRole.User.UserId))
            {
                if (User.IsInRole(RoleNames.Host))
                {
                    if (userRole.Role.SiteId == null || userRole.Role.SiteId == _alias.SiteId)
                    {
                        // ensure user is registered for the site
                        var userRoles = _userRoles.GetUserRoles(userRole.UserId, _alias.SiteId);
                        if (userRoles.Any(item => item.Role.Name == RoleNames.Registered))
                        {
                            valid = true;
                        }
                    }
                }
                else
                {
                    if (userRole.Role.SiteId == _alias.SiteId)
                    {
                        // only existing host users are allowed to add the host role
                        if (userRole.Role.Name != RoleNames.Host)
                        {
                            // ensure user is registered for the site
                            var userRoles = _userRoles.GetUserRoles(userRole.UserId, userRole.Role.SiteId.Value);
                            if (userRoles.Any(item => item.Role.Name == RoleNames.Registered))
                            {
                                valid = true;
                            }
                        }
                    }
                }
            }
            return valid;
        }
    }
}
