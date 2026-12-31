using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Oqtane.Extensions;
using Oqtane.Models;
using Oqtane.Repository;
using Oqtane.Shared;
using Oqtane.UI;

namespace Oqtane.Security
{
    public interface IUserPermissions
    {
        bool IsAuthorized(ClaimsPrincipal user, int siteId, string entityName, int entityId, string permissionName, string roles);
        bool IsAuthorized(ClaimsPrincipal user, int siteId, string entityName, int entityId, string permissionName);
        bool IsAuthorized(ClaimsPrincipal user, string permissionName, List<Permission> permissions);
        bool IsAuthorized(ClaimsPrincipal user, string permissionName, string permissions);
        bool IsValid(ClaimsPrincipal user, int siteId, string entityName, int entityId, List<Permission> permissions);
        bool IsValid(ClaimsPrincipal user, int siteId, string entityName, int entityId, string permissionNames, List<Permission> permissions);
        User GetUser(ClaimsPrincipal user);
        User GetUser();

        [Obsolete("IsAuthorized(ClaimsPrincipal principal, string entityName, int entityId, string permissionName) is deprecated. Use IsAuthorized(ClaimsPrincipal principal, int siteId, string entityName, int entityId, string permissionName) instead.", false)]
        bool IsAuthorized(ClaimsPrincipal user, string entityName, int entityId, string permissionName);
    }

    public class UserPermissions : IUserPermissions
    {
        private readonly IPermissionRepository _permissions;
        private readonly IUserRoleRepository _userRoles;
        private readonly IHttpContextAccessor _accessor;

        public UserPermissions(IPermissionRepository permissions, IUserRoleRepository userRoles, IHttpContextAccessor accessor)
        {
            _permissions = permissions;
            _userRoles = userRoles;
            _accessor = accessor;
        }

        public bool IsAuthorized(ClaimsPrincipal principal, int siteId, string entityName, int entityId, string permissionName, string roles)
        {
            var permissions = _permissions.GetPermissions(siteId, entityName, entityId, permissionName).ToList();
            if (permissions != null && permissions.Count != 0)
            {
                return IsAuthorized(principal, permissionName, permissions.ToList());
            }
            else
            {
                return UserSecurity.IsAuthorized(GetUser(principal), roles);
            }
        }

        public bool IsAuthorized(ClaimsPrincipal principal, int siteId, string entityName, int entityId, string permissionName)
        {
            return IsAuthorized(principal, permissionName, _permissions.GetPermissions(siteId, entityName, entityId, permissionName).ToList());
        }

        public bool IsAuthorized(ClaimsPrincipal principal, string permissionName, List<Permission> permissionList)
        {
            return UserSecurity.IsAuthorized(GetUser(principal), permissionName, permissionList);
        }

        public bool IsValid(ClaimsPrincipal principal, int siteId, string entityName, int entityId, List<Permission> permissions)
        {
            return IsValid(principal, siteId, entityName, entityId, "", permissions);
        }

        public bool IsValid(ClaimsPrincipal principal, int siteId, string entityName, int entityId, string permissionNames, List<Permission> permissions)
        {
            var valid = false;
            if (permissions != null && permissions.Any())
            {
                if (string.IsNullOrEmpty(permissionNames))
                {
                    permissionNames = $"{PermissionNames.View},{PermissionNames.Edit}";
                }
                // validate permissions
                foreach (var permission in permissions)
                {
                    if (permission.EntityId == -1)
                    {
                        // API permissions 
                        valid = permission.SiteId == siteId 
                            && IsValidPermission(permission.EntityName, permission.PermissionName, permissionNames);
                    }
                    else
                    {
                        valid = permission.SiteId == siteId && permission.EntityName == entityName && permission.EntityId == entityId
                            && IsValidPermission(permission.EntityName, permission.PermissionName, permissionNames);
                    }
                    if (!valid) break;
                }
                if (valid)
                {
                    // validate existing permissions
                    var user = GetUser(principal);
                    var existing = _permissions.GetPermissions(siteId, entityName, entityId);
                    foreach (var permission in existing)
                    {
                        // administrator role permissions can only be changed by a host
                        if (permission.RoleName == RoleNames.Admin && !UserSecurity.IsAuthorized(user, RoleNames.Host))
                        {
                            valid = permissions.Any(item => item.EntityName == permission.EntityName && item.EntityId == permission.EntityId && item.RoleName == permission.RoleName && item.UserId == permission.UserId && item.IsAuthorized == permission.IsAuthorized);
                        }
                        // API permissions can only be changed by a host
                        if (valid && permission.EntityId == -1 && !UserSecurity.IsAuthorized(user, RoleNames.Host))
                        {
                            valid = permissions.Any(item => item.EntityName == permission.EntityName && item.EntityId == permission.EntityId && item.RoleName == permission.RoleName && item.UserId == permission.UserId && item.IsAuthorized == permission.IsAuthorized);
                        }
                        if (!valid) break;
                    }
                }
                if (valid)
                {
                    // ensure Admin or Host is able to access all permissions
                    foreach (var permissionname in permissionNames.Split(",", StringSplitOptions.RemoveEmptyEntries))
                    {
                        var permission = GetPermission(entityName, permissionname);
                        valid = permissions.Any(item => item.EntityName == permission.EntityName && item.PermissionName == permission.PermissionName && (item.RoleName == RoleNames.Admin || item.RoleName == RoleNames.Host) && item.IsAuthorized);
                        if (!valid) break;
                    }
                }
            }
            return valid;
        }

        private bool IsValidPermission(string entityName, string permissionName, string permissionNames)
        {
            var valid = false;
            foreach (var permissionname in permissionNames.Split(",", StringSplitOptions.RemoveEmptyEntries))
            {
                var permission = GetPermission(entityName, permissionname);
                valid = permission.PermissionName == permissionName && permission.EntityName == entityName;
                if (valid) break;
            }
            return valid;
        }

        private (string EntityName, string PermissionName) GetPermission(string entityName, string permissionName)
        {
            if (permissionName.Contains(":"))
            {
                var segments = permissionName.Split(':');
                if (segments.Length == 3)
                {
                    entityName = segments[0];
                    permissionName = segments[1];
                }
            }
            return (entityName, permissionName);
        }

        public User GetUser(ClaimsPrincipal principal)
        {
            User user = new User();
            user.IsAuthenticated = false;
            user.Username = "";
            user.UserId = -1;
            user.Roles = "";

            if (principal == null) return user;

            user.IsAuthenticated = principal.Identity.IsAuthenticated;
            if (user.IsAuthenticated)
            {
                user.Username = principal.Identity.Name;
                user.UserId = principal.UserId();

                // include roles
                var userRoles = _userRoles.GetUserRoles(user.UserId, principal.SiteId()).ToList();
                foreach (var roleName in principal.Roles())
                {
                    var role = userRoles.FirstOrDefault(item => item.Role.Name == roleName);
                    if (role != null)
                    {
                        if (Utilities.IsEffectiveAndNotExpired(role.EffectiveDate,role.ExpiryDate))
                        {
                            user.Roles += roleName + ";";
                        }
                    }
                    else
                    {
                        user.Roles += roleName + ";";
                    }
                }
                if (user.Roles != "") user.Roles = ";" + user.Roles;
            }
            return user;
        }

        public User GetUser()
        {
            if (_accessor.HttpContext != null)
            {
                return GetUser(_accessor.HttpContext.User);
            }
            else
            {
                return null;
            }
        }

        // deprecated
        public bool IsAuthorized(ClaimsPrincipal principal, string entityName, int entityId, string permissionName)
        {
            return IsAuthorized(principal, permissionName, _permissions.GetPermissions(_accessor.HttpContext.GetAlias().SiteId, entityName, entityId, permissionName).ToList());
        }

        [Obsolete("IsAuthorized(ClaimsPrincipal principal, string permissionName, string permissions) is deprecated. Use IsAuthorized(ClaimsPrincipal principal, string permissionName, List<Permission> permissionList) instead", false)]
        public bool IsAuthorized(ClaimsPrincipal principal, string permissionName, string permissions)
        {
            return UserSecurity.IsAuthorized(GetUser(principal), permissionName, JsonSerializer.Deserialize<List<Permission>>(permissions));
        }
    }
}
