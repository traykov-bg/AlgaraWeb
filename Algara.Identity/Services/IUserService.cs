using Algara.Identity.Data;
using Algara.Identity.Models;
using Algara.Identity.Services;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using System.Security.Claims;

public interface IUserService
{
    // Автентикация
    Task<ApplicationUser?> GetUserByUsernameAsync(string username);
    Task<bool> RegisterUserAsync(string username, string email, string password);
    Task<ApplicationUser?> RegisterUserAsync(RegistrationData data);
    Task<bool> ValidateUserAsync(string username, string password);
    Task ValidateSecurityStampAsync(CookieValidatePrincipalContext context);
    Task SignInAsync(HttpContext httpContext, ApplicationUser user, bool rememberMe, int? timeZoneOffset = null);
    Task SignInExternalAsync(HttpContext httpContext, string provider, string subject, Guid grantId);
    Task SignOutAsync(HttpContext httpContext);
    Task<UserSession?> GetActiveSessionAsync(int userN, string sessionId);
    Task ForceSignOutAllSessionsAsync(string userId);

    // Пароли
    Task<bool> VerifyPasswordAsync(string username, string password);
    Task<bool> ChangePasswordAsync(string username, string newPassword, ClaimsPrincipal actor);

    // Роли
    Task<IList<string>> GetRolesAsync(ApplicationUser user);
    Task<bool> IsInRoleAsync(ApplicationUser user, string roleName);
    Task<bool> AddUserToRoleAsync(string username, string roleName);
    Task<bool> RemoveUserFromRoleAsync(string username, string roleName);

    // Claims
    Task<List<Claim>> GetUserClaimsAsync(ApplicationUser user);
}
