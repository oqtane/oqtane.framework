using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Localization;
using Oqtane.Enums;
using Oqtane.Infrastructure;
using Oqtane.Models;
using Oqtane.Providers;
using Oqtane.Repository;
using Oqtane.Security;
using Oqtane.Shared;

namespace Oqtane.Managers
{
    public interface IUserManager
    {
        User GetUser(int userid, int siteid);
        User GetUser(string username, int siteid);
        User GetUser(string username, string email, int siteid);
        Task<User> AddUser(User user);
        Task<User> UpdateUser(User user);
        Task DeleteUser(int userid, int siteid);
        Task<User> LoginUser(User user, bool setCookie, bool isPersistent);
        Task LogoutUserEverywhere(User user);
        Task<User> VerifyEmail(User user, string token);
        Task<bool> ForgotPassword(string username);
        Task<bool> ForgotUsername(string email);
        Task<User> ResetPassword(User user, string token);
        User VerifyTwoFactor(User user, string token);
        Task<bool> ValidateUsername(string username);
        Task<bool> ValidatePassword(string password);
        Task<Dictionary<string, string>> ImportUsers(int siteId, Models.File file, bool notify);
        Task<List<UserPasskey>> GetPasskeys(int userId, int siteId);
        Task UpdatePasskey(UserPasskey passkey);
        Task DeletePasskey(int userId, byte[] credentialId);
        Task<List<UserLogin>> GetLogins(int userId, int siteId);
        Task<User> AddLogin(User user, string token, string type, string key, string name);
        Task DeleteLogin(int userId, string provider, string key);
        Task<bool> SendLoginLink(string email, string returnurl);
    }

    public class UserManager : IUserManager
    {
        private readonly IUserRepository _users;
        private readonly IRoleRepository _roles;
        private readonly IUserRoleRepository _userRoles;
        private readonly UserManager<IdentityUser> _identityUserManager;
        private readonly SignInManager<IdentityUser> _identitySignInManager;
        private readonly ITenantManager _tenantManager;
        private readonly INotificationRepository _notifications;
        private readonly IFolderRepository _folders;
        private readonly IFileRepository _files;
        private readonly IProfileRepository _profiles;
        private readonly ISettingRepository _settings;
        private readonly ISiteRepository _sites;
        private readonly ISyncManager _syncManager;
        private readonly ILogManager _logger;
        private readonly ICacheManager _cache;
        private readonly IStorageProviderFactory _storageProviderFactory; 
        private readonly IStringLocalizer<UserManager> _localizer;

        public UserManager(IUserRepository users, IRoleRepository roles, IUserRoleRepository userRoles, UserManager<IdentityUser> identityUserManager, SignInManager<IdentityUser> identitySignInManager, ITenantManager tenantManager, INotificationRepository notifications, IFolderRepository folders, IFileRepository files, IProfileRepository profiles, ISettingRepository settings, ISiteRepository sites, ISyncManager syncManager, ILogManager logger, ICacheManager cache, IStringLocalizer<UserManager> localizer, IStorageProviderFactory storageProviderFactory)
        {
            _users = users;
            _roles = roles;
            _userRoles = userRoles;
            _identityUserManager = identityUserManager;
            _identitySignInManager = identitySignInManager;
            _tenantManager = tenantManager;
            _notifications = notifications;
            _folders = folders;
            _files = files;
            _profiles = profiles;
            _settings = settings;
            _sites = sites;
            _syncManager = syncManager;
            _logger = logger;
            _cache = cache;
            _storageProviderFactory = storageProviderFactory;
            _localizer = localizer;
        }

        public User GetUser(int userid, int siteid)
        {
            return _cache.GetCache(_tenantManager.GetAlias(), $"User:{userid}", entry =>
            {
                User user = _users.GetUser(userid);
                if (user != null)
                {
                    user.SiteId = siteid;
                    user.Roles = GetUserRoles(user.UserId, user.SiteId);
                    var identityuser = _identityUserManager.FindByNameAsync(user.Username).GetAwaiter().GetResult();
                    if (identityuser != null)
                    {
                        user.SecurityStamp = identityuser.SecurityStamp;
                        user.EmailConfirmed = identityuser.EmailConfirmed;
                    }
                    user.Settings = _settings.GetSettings(EntityNames.User, user.UserId)
                        .ToDictionary(setting => setting.SettingName, setting => setting.SettingValue);
                    var folder = _folders.GetFolder(siteid, user.FolderPath, user.UserId);
                    user.FolderId = (folder != null) ? folder.FolderId : -1;
                }
                return user;
            });
        }

        public User GetUser(string username, int siteid)
        {
            User user = _users.GetUser(username);
            if (user != null)
            {
                user = GetUser(user.UserId, siteid);
            }
            return user;
        }

        public User GetUser(string username, string email, int siteid)
        {
            User user = _users.GetUser(username, email);
            if (user != null)
            {
                user = GetUser(user.UserId, siteid);
            }
            return user;
        }

        private string GetUserRoles(int userId, int siteId)
        {
            string roles = "";
            List<UserRole> userroles = _userRoles.GetUserRoles(userId, siteId).ToList();
            foreach (UserRole userrole in userroles)
            {
                if (Utilities.IsEffectiveAndNotExpired(userrole.EffectiveDate, userrole.ExpiryDate))
                {
                    roles += userrole.Role.Name + ";";
                    if (userrole.Role.Name == RoleNames.Host && !userroles.Any(item => item.Role.Name == RoleNames.Admin))
                    {
                        roles += RoleNames.Admin + ";";
                    }
                    if (userrole.Role.Name == RoleNames.Host && !userroles.Any(item => item.Role.Name == RoleNames.Registered))
                    {
                        roles += RoleNames.Registered + ";";
                    }
                }
            }
            if (roles != "") roles = ";" + roles;
            return roles;
        }

        public async Task<User> AddUser(User user)
        {
            User User = null;
            var alias = _tenantManager.GetAlias();
            bool succeeded = false;
            string errors = "";

            IdentityUser identityuser = await _identityUserManager.FindByNameAsync(user.Username);
            if (identityuser == null)
            {
                if (string.IsNullOrEmpty(user.Password))
                {
                    // generate password based on random date and punctuation ie. Jan-23-1981+14:43:12!
                    Random rnd = new Random();
                    var date = DateTime.UtcNow.AddDays(-rnd.Next(50 * 365)).AddHours(rnd.Next(0, 24)).AddMinutes(rnd.Next(0, 60)).AddSeconds(rnd.Next(0, 60));
                    user.Password = date.ToString("MMM-dd-yyyy+HH:mm:ss", CultureInfo.InvariantCulture) + (char)rnd.Next(33, 47);
                }
                identityuser = new IdentityUser();
                identityuser.UserName = user.Username;
                identityuser.Email = user.Email;
                identityuser.EmailConfirmed = user.EmailConfirmed;
                var result = await _identityUserManager.CreateAsync(identityuser, user.Password);
                succeeded = result.Succeeded;
                if (!succeeded)
                {
                    errors = string.Join(", ", result.Errors.Select(e => e.Description));
                }
            }
            else
            {
                var existing = GetUser(user.Username, user.SiteId);
                succeeded = true;
                if (!user.IsAuthenticated)
                {
                    // validate if the user already exists for the site
                    succeeded = string.IsNullOrEmpty(existing.Roles);
                    if (succeeded)
                    {
                        // a user is registering for a new site - ensure their password is valid
                        var result = await _identitySignInManager.CheckPasswordSignInAsync(identityuser, user.Password, true);
                        succeeded = result.Succeeded;
                        if (!succeeded)
                        {
                            if (result.IsLockedOut)
                            {
                                user = GetUser(user.Username, user.SiteId);
                                string siteName = _sites.GetSite(user.SiteId).Name;
                                string subject = _localizer["UserLockoutEmailSubject"];
                                subject = subject.Replace("[SiteName]", siteName);
                                string body = _localizer["UserLockoutEmailBody"].Value;
                                body = body.Replace("[UserDisplayName]", user.DisplayName);
                                body = body.Replace("[SiteName]", siteName);
                                var notification = new Notification(user.SiteId, user, subject, body);
                                _notifications.AddNotification(notification);
                                errors = "User Lockout Notification Sent Due To Repeated User Registrations With Invalid Password";
                            }
                            else
                            {
                                errors = "User Already Exists In Installation But Cannot Be Added To A Site Because The Password Provided Is Not Valid";
                            }
                        }
                        user.EmailConfirmed = succeeded;
                    }
                    else
                    {
                        errors = "User Already Exists In Site";
                    }
                }
                else // host user can add existing user to site (if they are not a registered already)
                {
                    succeeded = string.IsNullOrEmpty(existing.Roles);
                    if (!succeeded)
                    {
                        errors = "User Already Exists In Site";
                    }
                }
            }

            if (succeeded)
            {
                user.DisplayName = (user.DisplayName == null) ? user.Username : user.DisplayName;
                user.LastLoginOn = null;
                user.LastIPAddress = "";
                User = _users.AddUser(user);
                _syncManager.AddSyncEvent(alias, EntityNames.User, User.UserId, SyncEventActions.Create);
            }
            else
            {
                _logger.Log(user.SiteId, LogLevel.Error, this, LogFunction.Create, "Unable To Add User {Username} - {Errors}", user.Username, errors);
            }

            if (User != null)
            {
                string siteName = _sites.GetSite(user.SiteId).Name;
                if (!user.EmailConfirmed && bool.Parse(_settings.GetSettingValue(EntityNames.Site, alias.SiteId, "LoginOptions:RequireConfirmedEmail", "false")))
                {
                    string token = await _identityUserManager.GenerateEmailConfirmationTokenAsync(identityuser);
                    string url = alias.Protocol + alias.Name + "/login?name=" + user.Username + "&token=" + WebUtility.UrlEncode(token);
                    string subject = _localizer["VerificationEmailSubject"];
                    subject = subject.Replace("[SiteName]", siteName);
                    string body = _localizer["VerificationEmailBody"].Value;
                    body = body.Replace("[UserDisplayName]", user.DisplayName);
                    body = body.Replace("[URL]", url);
                    body = body.Replace("[SiteName]", siteName);
                    var notification = new Notification(alias.SiteId, User, subject, body);
                    _notifications.AddNotification(notification);
                }
                else
                {
                    if (!user.SuppressNotification)
                    {
                        string url = alias.Protocol + alias.Name + "/login";
                        string subject = _localizer["NoVerificationEmailSubject"];
                        subject = subject.Replace("[SiteName]", siteName);
                        string body = _localizer["NoVerificationEmailBody"].Value;
                        body = body.Replace("[UserDisplayName]", user.DisplayName);
                        body = body.Replace("[URL]", url);
                        body = body.Replace("[SiteName]", siteName);
                        body = body.Replace("[Username]", user.Username);
                        var notification = new Notification(alias.SiteId, User, subject, body);
                        _notifications.AddNotification(notification);
                    }
                }

                User.Password = ""; // remove sensitive information
                _logger.Log(user.SiteId, LogLevel.Information, this, LogFunction.Create, "User Added {User}", User);
            }
            else
            {
                user.Password = ""; // remove sensitive information
                _logger.Log(user.SiteId, LogLevel.Error, this, LogFunction.Create, "Unable To Add User {User}", user);
            }

            return User;
        }

        public async Task<User> UpdateUser(User user)
        {
            IdentityUser identityuser = await _identityUserManager.FindByNameAsync(user.Username);
            if (identityuser != null)
            {
                var alias = _tenantManager.GetAlias();

                if (!string.IsNullOrEmpty(user.Password))
                {
                    var validator = new PasswordValidator<IdentityUser>();
                    var result = await validator.ValidateAsync(_identityUserManager, null, user.Password);
                    if (result.Succeeded)
                    {
                        identityuser.PasswordHash = _identityUserManager.PasswordHasher.HashPassword(identityuser, user.Password);
                        await _identityUserManager.UpdateAsync(identityuser);
                        await _identityUserManager.UpdateSecurityStampAsync(identityuser); // will force user to sign in again
                    }
                    else
                    {
                        _logger.Log(user.SiteId, LogLevel.Error, this, LogFunction.Update, "Unable To Update User {Username}. Password Does Not Meet Complexity Requirements.", user.Username);
                        return null;
                    }
                }

                if (user.Email != identityuser.Email)
                {
                    identityuser.Email = user.Email;
                    await _identityUserManager.UpdateAsync(identityuser); // security stamp not updated
                }

                if (bool.Parse(_settings.GetSettingValue(EntityNames.Site, alias.SiteId, "LoginOptions:RequireConfirmedEmail", "false")) && !user.IsDeleted)
                {
                    if (user.EmailConfirmed)
                    {
                        if (!identityuser.EmailConfirmed)
                        {
                            var emailConfirmationToken = await _identityUserManager.GenerateEmailConfirmationTokenAsync(identityuser);
                            await _identityUserManager.ConfirmEmailAsync(identityuser, emailConfirmationToken);

                            string url = alias.Protocol + alias.Name + "/login?name=" + user.Username;
                            string body = "Dear " + user.DisplayName + ",\n\nThe Email Address For Your User Account Has Been Verified. You Can Now Login With Your Username And Password Using The Link Displayed Below:\n\n" + url + "\n\nThank You!";
                            var notification = new Notification(user.SiteId, user, "User Account Verification", body);
                            _notifications.AddNotification(notification);
                        }
                    }
                    else
                    {
                        identityuser.EmailConfirmed = false;
                        await _identityUserManager.UpdateAsync(identityuser); // security stamp not updated

                        string token = await _identityUserManager.GenerateEmailConfirmationTokenAsync(identityuser);
                        string url = alias.Protocol + alias.Name + "/login?name=" + user.Username + "&token=" + WebUtility.UrlEncode(token);
                        string body = "Dear " + user.DisplayName + ",\n\nIn Order To Verify The Email Address Associated To Your User Account Please Click The Link Displayed Below:\n\n" + url + "\n\nThank You!";
                        var notification = new Notification(user.SiteId, user, "User Account Verification", body);
                        _notifications.AddNotification(notification);
                    }
                }

                if (user.PhotoFileId != null)
                {
                    // PhotoFileId is stored in Settings as it is specific to a site/folder
                    var setting = _settings.GetSetting(EntityNames.User, user.UserId, $"PhotoFileId:{user.SiteId}");
                    if (setting == null)
                    {
                        // validate file belongs to a folder in this site
                        var file = _files.GetFile(user.PhotoFileId.Value);
                        if (file != null && file.Folder.SiteId == user.SiteId)
                        {
                            _settings.AddSetting(new Setting { EntityName = EntityNames.User, EntityId = user.UserId, SettingName = $"PhotoFileId:{user.SiteId}", SettingValue = user.PhotoFileId.ToString(), IsPrivate = false });
                        }
                    }
                }

                user = _users.UpdateUser(user);
                _syncManager.AddSyncEvent(_tenantManager.GetAlias(), EntityNames.User, user.UserId, SyncEventActions.Update);
                _syncManager.AddSyncEvent(_tenantManager.GetAlias(), EntityNames.User, user.UserId, SyncEventActions.Reload);
                user.Password = ""; // remove sensitive information
                _logger.Log(LogLevel.Information, this, LogFunction.Update, "User Updated {User}", user);
            }
            else
            {
                _logger.Log(user.SiteId, LogLevel.Error, this, LogFunction.Update, "Unable To Update User {Username}. User Does Not Exist.", user.Username);
                user = null;
            }

            return user;
        }

        public async Task DeleteUser(int userid, int siteid)
        {
            // remove user roles for site
            foreach (UserRole userrole in _userRoles.GetUserRoles(userid, siteid).ToList())
            {
                _userRoles.DeleteUserRole(userrole.UserRoleId);
                _logger.Log(LogLevel.Information, this, LogFunction.Delete, "User Role Deleted {UserRole}", userrole);
            }

            // remove user folder for site
            var folder = _folders.GetFolder(siteid, $"{Constants.UserFolderPath}{userid}/");
            if (folder != null)
            {
                var folderProvider = _storageProviderFactory.GetProvider(folder);
                await folderProvider.DeleteFolderAsync(folder);

                _folders.DeleteFolder(folder.FolderId);
                _logger.Log(LogLevel.Information, this, LogFunction.Delete, "User Folder Deleted {Folder}", folder);
            }

            // delete user if they are not a member of any other sites
            if (!_userRoles.GetUserRoles(userid, -1).Any())
            {
                // get identity user
                var user = _users.GetUser(userid, false);
                IdentityUser identityuser = await _identityUserManager.FindByNameAsync(user.Username);
                if (identityuser != null)
                {
                    // delete identity user
                    var result = await _identityUserManager.DeleteAsync(identityuser);
                    if (result != null)
                    {
                        // delete user
                        _users.DeleteUser(userid);
                        _syncManager.AddSyncEvent(_tenantManager.GetAlias(), EntityNames.User, userid, SyncEventActions.Delete);
                        _syncManager.AddSyncEvent(_tenantManager.GetAlias(), EntityNames.User, userid, SyncEventActions.Reload);
                        _logger.Log(LogLevel.Information, this, LogFunction.Delete, "User Deleted {UserId}", userid, result.ToString());
                    }
                    else
                    {
                        _logger.Log(LogLevel.Error, this, LogFunction.Delete, "Error Deleting User {UserId}", userid);
                    }
                }
            }
        }

        public async Task<User> LoginUser(User user, bool setCookie, bool isPersistent)
        {
            user.IsAuthenticated = false;

            IdentityUser identityuser = await _identityUserManager.FindByNameAsync(user.Username);
            if (identityuser != null)
            {
                var result = await _identitySignInManager.CheckPasswordSignInAsync(identityuser, user.Password, true);
                if (result.Succeeded)
                {
                    var lastIPAddress = user.LastIPAddress ?? ""; // preserve IP Address

                    user = GetUser(user.Username, user.SiteId);
                    if (!user.IsDeleted)
                    {
                        // get site settings
                        var settings = _settings.GetSettings(EntityNames.Site, user.SiteId);

                        // check email confirmation
                        if (!bool.Parse(_settings.GetSettingValue(settings, "LoginOptions:RequireConfirmedEmail", "false")) || await _identityUserManager.IsEmailConfirmedAsync(identityuser))
                        {
                            // ensure user is registered for site
                            if (UserSecurity.ContainsRole(user.Roles, RoleNames.Registered))
                            {
                                // check 2 factor authentication
                                if (_settings.GetSettingValue(settings, "LoginOptions:TwoFactor", "false") == "required" || user.TwoFactorRequired)
                                {
                                    string siteName = _sites.GetSite(user.SiteId).Name;
                                    var token = await _identityUserManager.GenerateTwoFactorTokenAsync(identityuser, "Email");
                                    user.TwoFactorCode = token;
                                    user.TwoFactorExpiry = DateTime.UtcNow.AddMinutes(10);
                                    _users.UpdateUser(user);
                                    string subject = _localizer["TwoFactorEmailSubject"];
                                    subject = subject.Replace("[SiteName]", siteName);
                                    string body = _localizer["TwoFactorEmailBody"].Value;
                                    body = body.Replace("[UserDisplayName]", user.DisplayName);
                                    body = body.Replace("[SiteName]", siteName);
                                    body = body.Replace("[Token]", token);
                                    var notification = new Notification(user.SiteId, user, subject, body);
                                    _notifications.AddNotification(notification);

                                    _logger.Log(LogLevel.Information, this, LogFunction.Security, "User Verification Notification Sent For {Username}", user.Username);
                                    user.TwoFactorRequired = true;
                                }
                                else
                                {
                                    user.IsAuthenticated = true;
                                    user.LastLoginOn = DateTime.UtcNow;
                                    user.LastIPAddress = lastIPAddress;
                                    _users.UpdateUser(user);
                                    _logger.Log(LogLevel.Information, this, LogFunction.Security, "User Login Successful For {Username} From IP Address {IPAddress}", user.Username, lastIPAddress);

                                    _syncManager.AddSyncEvent(_tenantManager.GetAlias(), EntityNames.User, user.UserId, "Login");

                                    if (setCookie)
                                    {
                                        await _identitySignInManager.SignInAsync(identityuser, isPersistent);
                                    }
                                }
                            }
                            else
                            {
                                _logger.Log(LogLevel.Information, this, LogFunction.Security, "User Login Denied - User {Username} Is Not An Active Member Of Site {SiteId}", user.Username, user.SiteId);
                            }
                        }
                        else
                        {
                            _logger.Log(LogLevel.Information, this, LogFunction.Security, "User Login Denied - User Email Address Not Verified For {Username}", user.Username);

                            // send verification email
                            var alias = _tenantManager.GetAlias();
                            string siteName = _sites.GetSite(user.SiteId).Name;
                            string token = await _identityUserManager.GenerateEmailConfirmationTokenAsync(identityuser);
                            string url = alias.Protocol + alias.Name + "/login?name=" + user.Username + "&token=" + WebUtility.UrlEncode(token);
                            string subject = _localizer["VerificationEmailSubject"];
                            subject = subject.Replace("[SiteName]", siteName);
                            string body = _localizer["VerificationEmailBody"].Value;
                            body = body.Replace("[UserDisplayName]", user.DisplayName);
                            body = body.Replace("[URL]", url);
                            body = body.Replace("[SiteName]", siteName);
                            var notification = new Notification(alias.SiteId, user, subject, body);
                            _notifications.AddNotification(notification);
                        }
                    }
                    else
                    {
                        _logger.Log(LogLevel.Information, this, LogFunction.Security, "User Login Failed - Account Deleted {Username}", user.Username);
                        user = new User { SiteId = user.SiteId, Username = user.Username, IsAuthenticated = false };
                    }
                }
                else
                {
                    if (result.IsLockedOut)
                    {
                        user = GetUser(user.Username, user.SiteId);
                        var alias = _tenantManager.GetAlias();
                        string siteName = _sites.GetSite(user.SiteId).Name;
                        string subject = _localizer["UserLockoutEmailSubject"];
                        subject = subject.Replace("[SiteName]", siteName);
                        string body = _localizer["UserLockoutEmailBody"].Value;
                        body = body.Replace("[UserDisplayName]", user.DisplayName);
                        body = body.Replace("[SiteName]", siteName);
                        var notification = new Notification(user.SiteId, user, subject, body);
                        _notifications.AddNotification(notification);
                        _logger.Log(LogLevel.Information, this, LogFunction.Security, "User Lockout Notification Sent For {Username}", user.Username);
                    }
                    else
                    {
                        _logger.Log(LogLevel.Information, this, LogFunction.Security, "User Login Failed {Username}", user.Username);
                    }
                    user = new User { SiteId = user.SiteId, Username = user.Username, IsAuthenticated = false, PasswordInvalid = true };
                }
            }

            return user;
        }
        public async Task LogoutUserEverywhere(User user)
        {
            var identityuser = await _identityUserManager.FindByNameAsync(user.Username);
            if (identityuser != null)
            {
                await _identityUserManager.UpdateSecurityStampAsync(identityuser);
                _syncManager.AddSyncEvent(_tenantManager.GetAlias(), EntityNames.User, user.UserId, SyncEventActions.Update);
                _syncManager.AddSyncEvent(_tenantManager.GetAlias(), EntityNames.User, user.UserId, SyncEventActions.Reload);
            }
        }

        public async Task<User> VerifyEmail(User user, string token)
        {
            user = GetUser(user.Username, user.SiteId);
            if (user != null && !string.IsNullOrEmpty(token))
            {
                IdentityUser identityuser = await _identityUserManager.FindByNameAsync(user.Username);
                var result = await _identityUserManager.ConfirmEmailAsync(identityuser, token);
                if (result.Succeeded)
                {
                    _syncManager.AddSyncEvent(_tenantManager.GetAlias(), EntityNames.User, user.UserId, SyncEventActions.Update);
                    _syncManager.AddSyncEvent(_tenantManager.GetAlias(), EntityNames.User, user.UserId, SyncEventActions.Reload);
                    _logger.Log(LogLevel.Information, this, LogFunction.Security, "Email Verified For {Username}", user.Username);
                }
                else
                {
                    _logger.Log(LogLevel.Error, this, LogFunction.Security, "Email Verification Failed For {Username} - Error {Error}", user.Username, string.Join(" ", result.Errors.ToList().Select(e => e.Description)));
                    user = null;
                }
            }
            else
            {
                _logger.Log(LogLevel.Error, this, LogFunction.Security, "Email Verification Failed For {Username}And Token {Token}", user.Username, token);
                user = null;
            }
            return user;
        }

        public async Task<bool> ForgotPassword(string username)
        {
            if (!string.IsNullOrEmpty(username))
            {
                IdentityUser identityuser = await _identityUserManager.FindByNameAsync(username);
                if (identityuser != null)
                {
                    string token = await _identityUserManager.GeneratePasswordResetTokenAsync(identityuser);

                    var alias = _tenantManager.GetAlias();
                    var user = GetUser(username, alias.SiteId);
                    string url = alias.Protocol + alias.Name + "/reset?name=" + user.Username + "&token=" + WebUtility.UrlEncode(token);
                    string siteName = _sites.GetSite(alias.SiteId).Name;
                    string subject = _localizer["ForgotPasswordEmailSubject"];
                    subject = subject.Replace("[SiteName]", siteName);
                    string body = _localizer["ForgotPasswordEmailBody"].Value;
                    body = body.Replace("[UserDisplayName]", user.DisplayName);
                    body = body.Replace("[URL]", url);
                    body = body.Replace("[SiteName]", siteName);
                    var notification = new Notification(_tenantManager.GetAlias().SiteId, user, subject, body);
                    _notifications.AddNotification(notification);

                    _logger.Log(LogLevel.Information, this, LogFunction.Security, "Password Reset Notification Sent For {Username}", user.Username);
                    return true;
                }
            }

            _logger.Log(LogLevel.Error, this, LogFunction.Security, "Password Reset Notification Failed For {Username}", username);
            return false;
        }

        public async Task<bool> ForgotUsername(string email)
        {
            try
            {
                if (!string.IsNullOrEmpty(email))
                {
                    IdentityUser identityuser = await _identityUserManager.FindByEmailAsync(email);
                    if (identityuser != null)
                    {
                        var alias = _tenantManager.GetAlias();
                        var user = GetUser(identityuser.UserName, alias.SiteId);
                        string url = alias.Protocol + alias.Name + "/login?name=" + user.Username;
                        string siteName = _sites.GetSite(alias.SiteId).Name;
                        string subject = _localizer["ForgotUsernameEmailSubject"];
                        subject = subject.Replace("[SiteName]", siteName);
                        string body = _localizer["ForgotUsernameEmailBody"].Value;
                        body = body.Replace("[UserDisplayName]", user.DisplayName);
                        body = body.Replace("[URL]", url);
                        body = body.Replace("[SiteName]", siteName);
                        var notification = new Notification(_tenantManager.GetAlias().SiteId, user, subject, body);
                        _notifications.AddNotification(notification);

                        _logger.Log(LogLevel.Information, this, LogFunction.Security, "Forgot Username Notification Sent For {Email}", user.Email);
                        return true;
                    }
                }

                _logger.Log(LogLevel.Error, this, LogFunction.Security, "Forgot Username Notification Failed For {Email}", email);
                return false;
            }
            catch (Exception ex)
            {
                // email may not be unique
                _logger.Log(LogLevel.Error, this, LogFunction.Security, ex, "Forgot Username Notification Failed For {Email}", email);
                return false;
            }
        }

        public async Task<User> ResetPassword(User user, string token)
        {
            IdentityUser identityuser = await _identityUserManager.FindByNameAsync(user.Username);
            if (identityuser != null && !string.IsNullOrEmpty(token))
            {
                // note that ResetPasswordAsync checks password complexity rules
                var result = await _identityUserManager.ResetPasswordAsync(identityuser, token, user.Password);
                if (result.Succeeded)
                {
                    user = _users.GetUser(user.Username);
                    _syncManager.AddSyncEvent(_tenantManager.GetAlias(), EntityNames.User, user.UserId, SyncEventActions.Update);
                    _syncManager.AddSyncEvent(_tenantManager.GetAlias(), EntityNames.User, user.UserId, SyncEventActions.Reload);
                    _logger.Log(LogLevel.Information, this, LogFunction.Security, "Password Reset For {Username}", user.Username);
                    user.Password = "";
                }
                else
                {
                    _logger.Log(LogLevel.Information, this, LogFunction.Security, "Password Reset Failed For {Username} - Error {Error}", user.Username, string.Join(" ", result.Errors.ToList().Select(e => e.Description)));
                    user = null;
                }
            }
            else
            {
                _logger.Log(LogLevel.Error, this, LogFunction.Security, "Password Reset Failed For {Username} And Token {Token}", user.Username, token);
                user = null;
            }
            return user;
        }

        public User VerifyTwoFactor(User user, string token)
        {
            user = GetUser(user.Username, user.SiteId);
            if (user != null)
            {
                var twoFactorRequired = _settings.GetSettingValue(EntityNames.Site, user.SiteId, "LoginOptions:TwoFactor", "false") == "required" || user.TwoFactorRequired;
                if (twoFactorRequired && user.TwoFactorCode == token && DateTime.UtcNow < user.TwoFactorExpiry)
                {
                    user.IsAuthenticated = true;
                }
            }
            return user;
        }

        public async Task<bool> ValidateUsername(string username)
        {
            var allowedChars = _identityUserManager.Options.User.AllowedUserNameCharacters;
            if (string.IsNullOrWhiteSpace(username) || (!string.IsNullOrEmpty(allowedChars) && username.Any(c => !allowedChars.Contains(c))))
            {
                return false;
            }
            return true;
        }
        public async Task<bool> ValidatePassword(string password)
        {
            var validator = new PasswordValidator<IdentityUser>();
            var result = await validator.ValidateAsync(_identityUserManager, null, password);
            return result.Succeeded;
        }

        public async Task<Dictionary<string, string>> ImportUsers(int siteId, Models.File file, bool notify)
        {
            var success = true;
            int rows = 0;
            int users = 0;
            var folderProvider = _storageProviderFactory.GetProvider(file.Folder);
            if (await folderProvider.FileExistsAsync(file.Folder, file.Name))
            {
                var roles = _roles.GetRoles(siteId, true).ToList();
                var profiles = _profiles.GetProfiles(siteId).ToList();

                try
                {
                    string row = "";
                    using (var reader = new StreamReader(await folderProvider.GetFileStreamAsync(file)))
                    {
                        // header row
                        if (reader.Peek() > -1)
                        {
                            row = reader.ReadLine();
                        }

                        if (!string.IsNullOrEmpty(row.Trim()))
                        {
                            var header = row.Replace("\"", "").Split('\t');
                            if (header[0].Trim() == "Email")
                            {
                                for (int index = 4; index < header.Length - 1; index++)
                                {
                                    if (!string.IsNullOrEmpty(header[index].Trim()) && !profiles.Any(item => item.Name == header[index].Trim()))
                                    {
                                        _logger.Log(LogLevel.Error, this, LogFunction.Create, "User Import Contains Profile Name {Profile} Which Does Not Exist", header[index]);
                                        success = false;
                                    }
                                }
                            }
                            else
                            {
                                _logger.Log(LogLevel.Error, this, LogFunction.Create, "User Import File Is Not In Correct Format. Please Use Template Provided.");
                                success = false;
                            }

                            if (success)
                            {
                                // detail rows
                                while (reader.Peek() > -1)
                                {
                                    row = reader.ReadLine();
                                    rows++;

                                    if (!string.IsNullOrEmpty(row.Trim()))
                                    {
                                        var values = row.Replace("\"", "").Split('\t');

                                        // user
                                        var email = (values.Length > 0) ? values[0].Trim() : "";
                                        var username = (values.Length > 1) ? values[1].Trim() : "";
                                        var displayname = (values.Length > 2) ? values[2].Trim() : "";

                                        var user = _users.GetUser(username, email);
                                        if (user == null)
                                        {
                                            user = new User();
                                            user.SiteId = siteId;
                                            user.Email = values[0];
                                            user.Username = (!string.IsNullOrEmpty(username)) ? username : user.Email;
                                            user.DisplayName = (!string.IsNullOrEmpty(displayname)) ? displayname : user.Username;
                                            user.EmailConfirmed = true;
                                            user.SuppressNotification = !notify;
                                            user = await AddUser(user);
                                            if (user == null)
                                            {
                                                _logger.Log(LogLevel.Error, this, LogFunction.Create, "User Import Error Importing User {Email} {Username} {DisplayName}", email, username, displayname);
                                                success = false;
                                            }
                                        }
                                        else
                                        {
                                            if (!string.IsNullOrEmpty(displayname))
                                            {
                                                user = GetUser(user.UserId, siteId);
                                                user.DisplayName = displayname;
                                                user.Password = "";
                                                user = await UpdateUser(user);
                                            }
                                        }

                                        var rolenames = (values.Length > 3) ? values[3].Trim() : "";
                                        if (user != null && !string.IsNullOrEmpty(rolenames))
                                        {
                                            // roles (comma delimited)
                                            foreach (var rolename in rolenames.Split(','))
                                            {
                                                var role = roles.FirstOrDefault(item => item.Name == rolename.Trim());
                                                if (role == null)
                                                {
                                                    role = new Role();
                                                    role.SiteId = siteId;
                                                    role.Name = rolename.Trim();
                                                    role.Description = rolename.Trim();
                                                    role = _roles.AddRole(role);
                                                    roles.Add(role);
                                                }
                                                if (role != null && !role.Name.Equals(RoleNames.Host))
                                                {
                                                    var userrole = _userRoles.GetUserRole(user.UserId, role.RoleId, false);
                                                    if (userrole == null)
                                                    {
                                                        userrole = new UserRole();
                                                        userrole.UserId = user.UserId;
                                                        userrole.RoleId = role.RoleId;
                                                        _userRoles.AddUserRole(userrole);
                                                    }
                                                }
                                            }
                                        }

                                        if (user != null && values.Length > 4)
                                        {
                                            // profiles
                                            var settings = _settings.GetSettings(EntityNames.User, user.UserId);
                                            for (int index = 4; index < values.Length - 1; index++)
                                            {
                                                if (header.Length > index && !string.IsNullOrEmpty(values[index].Trim()))
                                                {
                                                    var profile = profiles.FirstOrDefault(item => item.Name == header[index].Trim());
                                                    if (profile != null)
                                                    {
                                                        var setting = settings.FirstOrDefault(item => item.SettingName == profile.Name);
                                                        if (setting == null)
                                                        {
                                                            setting = new Setting();
                                                            setting.EntityName = EntityNames.User;
                                                            setting.EntityId = user.UserId;
                                                            setting.SettingName = profile.Name;
                                                            setting.SettingValue = values[index].Trim();
                                                            _settings.AddSetting(setting);
                                                        }
                                                        else
                                                        {
                                                            if (setting.SettingValue != values[index].Trim())
                                                            {
                                                                setting.SettingValue = values[index].Trim();
                                                                _settings.UpdateSetting(setting);
                                                            }
                                                        }
                                                    }
                                                }
                                            }
                                        }

                                        users++;
                                    }
                                }
                            }
                        }
                        else
                        {
                            success = false;
                            _logger.Log(LogLevel.Error, this, LogFunction.Create, "User Import File Contains No Header Row");
                        }
                    }

                    _logger.Log(LogLevel.Information, this, LogFunction.Create, "User Import: {Rows} Rows Processed, {Users} Users Imported", rows, users);
                }
                catch (Exception ex)
                {
                    success = false;
                    _logger.Log(LogLevel.Error, this, LogFunction.Create, ex, "Error Importing User Import File {SiteId} {Folder}{FilePath} {Notify}", siteId, file.Folder.Path, file.Name, notify);
                }
            }
            else
            {
                success = false;
                _logger.Log(LogLevel.Error, this, LogFunction.Create, "User Import File Does Not Exist {Folder}{FilePath}", file.Folder.Path, file.Name);
            }

            // return results
            var result = new Dictionary<string, string>();
            result.Add("Success", success.ToString());
            result.Add("Users", users.ToString());

            return result;
        }

        public async Task<List<UserPasskey>> GetPasskeys(int userId, int siteId)
        {
            var passkeys = new List<UserPasskey>();
            var user = _users.GetUser(userId);
            if (user != null)
            {
                var identityuser = await _identityUserManager.FindByNameAsync(user.Username);
                if (identityuser != null)
                {
                    var userpasskeys = await _identityUserManager.GetPasskeysAsync(identityuser);
                    foreach (var userpasskey in userpasskeys)
                    {
                        // passkey name is prefixed with SiteId for multi-tenancy
                        if (userpasskey.Name.StartsWith($"{siteId}:"))
                        {
                            passkeys.Add(new UserPasskey { CredentialId = userpasskey.CredentialId, Name = userpasskey.Name.Split(':')[1], UserId = userId });
                        }
                    }
                }
            }
            return passkeys;
        }

        public async Task UpdatePasskey(UserPasskey passkey)
        {
            var user = _users.GetUser(passkey.UserId);
            if (user != null)
            {
                var identityuser = await _identityUserManager.FindByNameAsync(user.Username);
                if (identityuser != null)
                {
                    var userPasskeyInfo = await _identityUserManager.GetPasskeyAsync(identityuser, passkey.CredentialId);
                    if (userPasskeyInfo != null)
                    {
                        userPasskeyInfo.Name = passkey.Name;
                        await _identityUserManager.AddOrUpdatePasskeyAsync(identityuser, userPasskeyInfo);
                    }
                }
            }
        }

        public async Task DeletePasskey(int userId, byte[] credentialId)
        {
            var user = _users.GetUser(userId);
            if (user != null)
            {
                var identityuser = await _identityUserManager.FindByNameAsync(user.Username);
                if (identityuser != null)
                {
                    await _identityUserManager.RemovePasskeyAsync(identityuser, credentialId);
                }
            }
        }

        public async Task<List<UserLogin>> GetLogins(int userId, int siteId)
        {
            var logins = new List<UserLogin>();
            var user = _users.GetUser(userId);
            if (user != null)
            {
                var identityuser = await _identityUserManager.FindByNameAsync(user.Username);
                if (identityuser != null)
                {
                    var userlogins = await _identityUserManager.GetLoginsAsync(identityuser);
                    foreach (var userlogin in userlogins)
                    {
                        if (userlogin.LoginProvider.EndsWith(":" + siteId.ToString()))
                        {
                            logins.Add(new UserLogin { Provider = userlogin.LoginProvider, Key = userlogin.ProviderKey, Name = userlogin.ProviderDisplayName });
                        }
                    }
                }
            }
            return logins;
        }

        public async Task<User> AddLogin(User user, string token, string type, string key, string name)
        {
            IdentityUser identityuser = await _identityUserManager.FindByNameAsync(user.Username);
            if (identityuser != null && !string.IsNullOrEmpty(token))
            {
                var result = await _identityUserManager.ConfirmEmailAsync(identityuser, token);
                if (result.Succeeded)
                {
                    // make LoginProvider multi-tenant aware
                    type += ":" + user.SiteId.ToString();
                    await _identityUserManager.AddLoginAsync(identityuser, new UserLoginInfo(type, key, name));
                    _logger.Log(LogLevel.Information, this, LogFunction.Security, "External Login Linkage Successful For {Username} And Provider {Provider}", user.Username, type);
                }
                else
                {
                    _logger.Log(LogLevel.Error, this, LogFunction.Security, "External Login Linkage Failed For {Username} - Error {Error}", user.Username, string.Join(" ", result.Errors.ToList().Select(e => e.Description)));
                    user = null;
                }
            }
            return user;
        }


        public async Task DeleteLogin(int userId, string provider, string key)
        {
            var user = _users.GetUser(userId);
            if (user != null)
            {
                var identityuser = await _identityUserManager.FindByNameAsync(user.Username);
                if (identityuser != null)
                {
                    await _identityUserManager.RemoveLoginAsync(identityuser, provider, key);
                }
            }
        }

        public async Task<bool> SendLoginLink(string email, string returnurl)
        {
            try
            {
                if (!string.IsNullOrEmpty(email))
                {
                    IdentityUser identityuser = await _identityUserManager.FindByEmailAsync(email);
                    if (identityuser != null)
                    {
                        var token = await _identityUserManager.GenerateEmailConfirmationTokenAsync(identityuser);

                        var alias = _tenantManager.GetAlias();
                        var user = GetUser(identityuser.UserName, alias.SiteId);
                        string url = alias.Protocol + alias.Name + "/pages/loginlink?name=" + user.Username + "&token=" + WebUtility.UrlEncode(token) + "&returnurl=" + WebUtility.UrlEncode(returnurl);
                        string siteName = _sites.GetSite(alias.SiteId).Name;
                        string subject = _localizer["LoginLinkEmailSubject"];
                        subject = subject.Replace("[SiteName]", siteName);
                        string body = _localizer["LoginLinkEmailBody"].Value;
                        body = body.Replace("[UserDisplayName]", user.DisplayName);
                        body = body.Replace("[URL]", url);
                        body = body.Replace("[SiteName]", siteName);
                        var notification = new Notification(_tenantManager.GetAlias().SiteId, user, subject, body);
                        _notifications.AddNotification(notification);

                        _logger.Log(LogLevel.Information, this, LogFunction.Security, "Login Link Notification Sent To {Email}", user.Email);
                        return true;
                    }
                }

                _logger.Log(LogLevel.Error, this, LogFunction.Security, "Login Link Notification Failed For {Email}", email);
                return false;
            }
            catch (Exception ex)
            {
                // email may not be unique
                _logger.Log(LogLevel.Error, this, LogFunction.Security, ex, "Login Link Notification Failed For {Email}", email);
                return false;
            }
        }
    }
}
