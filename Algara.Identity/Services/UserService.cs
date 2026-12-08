using Algara.Identity.Data;
using Algara.Identity.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Cryptography.KeyDerivation;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication;
using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Identity;
using System.Net.Http;
using static Dapper.SqlMapper;
using Microsoft.Extensions.Logging;
using Microsoft.Data.SqlClient;
using System;

namespace Algara.Identity.Services
{
    public class UserService : IUserService
    {
        private readonly IdentityDbContext _context;
        private readonly ILogger<UserService> _logger;

        public UserService(IdentityDbContext context, ILogger<UserService> logger)
        {
            _context = context;
            _logger = logger;
        }

        public async Task<ApplicationUser?> GetUserByUsernameAsync(string username)
        {
            return await _context.Users.FirstOrDefaultAsync(u => u.UserName == username);
        }

        public async Task<bool> RegisterUserAsync(string username, string email, string password)
        {
            if (await _context.Users.AnyAsync(u => u.UserName == username || u.Email == email))
                return false; // Вече съществува такъв потребител

            string salt = GenerateSalt();
            string passwordHash = HashPassword(password, salt);

            var user = new ApplicationUser
            {
                UserName = username,
                DisplayName = username,
                Email = email,
                PasswordHash = passwordHash,
                Salt = salt,
                FullName = username
            };

            _context.Users.Add(user);
            if (!await TrySaveRegisteredUserAsync(user))
                return false;
            return true;
        }

        public async Task<ApplicationUser?> RegisterUserAsync(RegistrationData data)
        {
            if (await _context.Users.AnyAsync(u => u.UserName == data.Email || u.Email == data.Email))
                return null;

            string salt = GenerateSalt();
            string passwordHash = HashPassword(data.Password, salt);

            var fullName = $"{data.FirstName} {data.LastName}".Trim();
            var user = new ApplicationUser
            {
                UserName = data.Email,
                DisplayName = fullName,
                Email = data.Email,
                PasswordHash = passwordHash,
                Salt = salt,
                FullName = fullName,
                FirstName = data.FirstName,
                LastName = data.LastName,
                PhoneNumber = string.IsNullOrWhiteSpace(data.PhoneNumber) ? null : data.PhoneNumber.Trim(),
                MarketingConsent = data.MarketingConsent
            };

            _context.Users.Add(user);
            if (!await TrySaveRegisteredUserAsync(user))
                return null;

            var consents = new List<UserConsent>
            {
                BuildConsent(user.N, ConsentTypes.Terms,    granted: true,                     data),
                BuildConsent(user.N, ConsentTypes.Privacy,  granted: true,                     data),
                BuildConsent(user.N, ConsentTypes.Age18,    granted: true,                     data),
                BuildConsent(user.N, ConsentTypes.Marketing, granted: data.MarketingConsent,    data)
            };
            _context.UserConsents.AddRange(consents);
            await _context.SaveChangesAsync();

            _logger.LogInformation("Регистриран нов потребител {Email} с consent audit trail ({Count} записа)", data.Email, consents.Count);
            return user;
        }

        private async Task<bool> TrySaveRegisteredUserAsync(ApplicationUser user)
        {
            try
            {
                await _context.SaveChangesAsync();
                return true;
            }
            catch (DbUpdateException exception) when (
                exception.InnerException is SqlException sqlException &&
                sqlException.Errors.Cast<SqlError>().Any(error =>
                    error.Number is 2601 or 2627 &&
                    error.Message.Contains("'IX_Users_Email'", StringComparison.Ordinal)))
            {
                // Another request may register the email after the initial lookup.
                // Remove the failed insert from this context before returning validation.
                _context.Entry(user).State = EntityState.Detached;
                return false;
            }
        }

        private static UserConsent BuildConsent(int userN, string type, bool granted, RegistrationData data) => new()
        {
            UserN = userN,
            ConsentType = type,
            Granted = granted,
            PolicyVersion = data.PolicyVersion,
            IpAddress = data.IpAddress,
            UserAgent = data.UserAgent,
            ConsentedAt = DateTime.UtcNow
        };

        public async Task<bool> ValidateUserAsync(string username, string password)
        {
            await using var transaction = await _context.Database.BeginTransactionAsync();
            await AcquireAccessLockAsync();
            var user = await _context.Users.FirstOrDefaultAsync(u => u.UserName == username);
            if (user == null)
            {
                _logger.LogWarning($"Неуспешен опит за вход с несъществуващо потребителско име: {username}");
                return false;
            }
            // A controller lookup may already track the user. Re-read inside the shared lock
            // before checking credentials or changing counters, including after a staff unlock.
            await _context.Entry(user).ReloadAsync();
            if (_context.Entry(user).State == EntityState.Detached || !ExternalLoginSession.HasLocalPassword(user)) return false;
            if (!user.IsActive)
            {
                _logger.LogWarning($"Опит за вход в деактивиран акаунт: {username}");
                return false;
            }

            // Проверяваме дали акаунтът е заключен
            if (user.LockoutUntil.HasValue && user.LockoutUntil.Value > DateTime.Now)
            {
                _logger.LogWarning($"Заключен акаунт опит за вход: {username}");
                return false;
            }

            string hashedPassword = HashPassword(password, user.Salt);
            if (hashedPassword != user.PasswordHash)
            {
                user.FailedLoginAttempts++;

                if (user.FailedLoginAttempts >= 5) // Например, заключваме след 5 грешни опита
                {
                    user.LockoutUntil = DateTime.Now.AddMinutes(15); // Заключване за 15 минути
                    _logger.LogWarning($"Потребителят {username} беше заключен за 15 минути след {user.FailedLoginAttempts} неуспешни опита.");
                }
                else
                {
                    _logger.LogWarning($"Неуспешен опит за вход за {username}. Брой грешни опити: {user.FailedLoginAttempts}");
                }

                await _context.SaveChangesAsync();
                await transaction.CommitAsync();
                return false;
            }

            if (user.RequireEmailConfirmation && !user.EmailConfirmed)
                return false;

            // Успешен вход – нулираме брояча и заключването
            user.FailedLoginAttempts = 0;
            user.LockoutUntil = null;
            await _context.SaveChangesAsync();
            await transaction.CommitAsync();

            _logger.LogInformation($"Успешен вход за {username}");
            return true;
        }

        private string GenerateSalt()
        {
            byte[] salt = new byte[16];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(salt);
            }
            return Convert.ToBase64String(salt);
        }

        private string HashPassword(string password, string salt)
        {
            return Convert.ToBase64String(KeyDerivation.Pbkdf2(
                password: password,
                salt: Convert.FromBase64String(salt),
                prf: KeyDerivationPrf.HMACSHA256,
                iterationCount: 10000,
                numBytesRequested: 32
            ));
        }

        public async Task<bool> ChangePasswordAsync(string username, string newPassword, ClaimsPrincipal actor)
        {
            if (ExternalLoginSession.IsExternal(actor)) return false;
            if (newPassword?.Length is not (>= 6 and <= 1024)) return false;
            var user = await _context.Users.FirstOrDefaultAsync(u => u.UserName == username);
            if (user == null || !user.IsActive || (user.RequireEmailConfirmation && !user.EmailConfirmed) || user.SecurityStamp == null)
                return false;
            // The caller verified the current password against this tracked version. A reset or
            // access change between that verification and this write must force a fresh login.
            var expectedStamp = user.SecurityStamp;
            var sessionKey = actor.FindFirstValue("SessionId");
            if (actor.Identity?.IsAuthenticated != true || actor.FindFirstValue(ClaimTypes.NameIdentifier) != user.Id ||
                actor.FindFirstValue("SecurityStamp") != expectedStamp || string.IsNullOrEmpty(sessionKey)) return false;
            try
            {
                await using var transaction = await _context.Database.BeginTransactionAsync();
                await _context.Database.ExecuteSqlRawAsync("""
                    DECLARE @result int;
                    EXEC @result = sys.sp_getapplock @Resource=N'Algara.AccessManagement', @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=15000;
                    IF @result < 0 THROW 51004, 'Access management is busy.', 1;
                    """);
                await _context.Entry(user).ReloadAsync();
                if (_context.Entry(user).State == EntityState.Detached || user.SecurityStamp != expectedStamp ||
                    !user.IsActive || (user.RequireEmailConfirmation && !user.EmailConfirmed)) return false;
                if (!await _context.UserSessions.AsNoTracking().AnyAsync(s =>
                    s.UserN == user.N && s.SessionId == sessionKey && s.IsActive)) return false;

                var credential = AccountPasswordCodec.Create(newPassword);
                user.PasswordHash = credential.Hash;
                user.Salt = credential.Salt;
                user.SecurityStamp = Guid.NewGuid().ToString();
                user.FailedLoginAttempts = 0;
                user.LockoutUntil = null;
                foreach (var session in await _context.UserSessions.Where(s => s.UserN == user.N && s.IsActive).ToListAsync())
                    session.IsActive = false;
                // Modify only the credential/session fields; do not overwrite unrelated profile data.
                await _context.SaveChangesAsync();
                await transaction.CommitAsync();
                return true;
            }
            catch (DbUpdateException)
            {
                _context.ChangeTracker.Clear();
                return false;
            }
            catch (SqlException ex) when (ex.Number is 1205 or 1222 or 51004)
            {
                _context.ChangeTracker.Clear();
                return false;
            }
        }

        public async Task<bool> VerifyPasswordAsync(string username, string password)
        {
            var user = await _context.Users.FirstOrDefaultAsync(u => u.UserName == username);
            if (user == null || !user.IsActive || !ExternalLoginSession.HasLocalPassword(user))
                return false;

            string hashedPassword = HashPassword(password, user.Salt);
            return hashedPassword == user.PasswordHash;
        }

        public async Task ValidateSecurityStampAsync(CookieValidatePrincipalContext context)
        {
            var userId = context.Principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            var securityStamp = context.Principal?.FindFirst("SecurityStamp")?.Value;
            var sessionId = context.Principal?.FindFirst("SessionId")?.Value;

            if (string.IsNullOrEmpty(userId) || securityStamp == null || string.IsNullOrEmpty(sessionId))
            {
                await context.HttpContext.SignOutAsync();
                context.RejectPrincipal();
                return;
            }

            var userStore = context.HttpContext.RequestServices.GetRequiredService<IUserStore<ApplicationUser>>();
            var user = await userStore.FindByIdAsync(userId, CancellationToken.None);
            if (user == null || !user.IsActive || (user.RequireEmailConfirmation && !user.EmailConfirmed))
            {
                await context.HttpContext.SignOutAsync();
                context.RejectPrincipal();
                return;
            }

            var session = await _context.UserSessions.FirstOrDefaultAsync(us => us.UserN == user.N && us.SessionId == sessionId && us.IsActive);

            if (user.SecurityStamp != securityStamp || session == null)
            {
                await context.HttpContext.SignOutAsync();
                context.RejectPrincipal();
            }
        }

        public Task SignInAsync(HttpContext httpContext, ApplicationUser user, bool rememberMe, int? timeZoneOffset = null)
            => SignInCoreAsync(httpContext, user, rememberMe, timeZoneOffset, null, null, null);

        public async Task SignInExternalAsync(HttpContext httpContext, string provider, string subject, Guid grantId)
        {
            if (!ExternalLoginSession.IsValidIdentity(provider, subject))
                throw new InvalidOperationException("The external identity is invalid.");
            var user = await _context.UserExternalLogins.Where(l => l.Provider == provider && l.Subject == subject)
                .Select(l => l.User).SingleOrDefaultAsync(httpContext.RequestAborted);
            if (user == null) throw new InvalidOperationException("The external identity is not linked.");
            await SignInCoreAsync(httpContext, user, false, null, provider, subject, grantId);
        }

        private async Task SignInCoreAsync(HttpContext httpContext, ApplicationUser user, bool rememberMe, int? timeZoneOffset,
            string? provider, string? subject, Guid? grantId)
        {
            // Preserve the version whose credentials the caller checked. Reload must not upgrade
            // an old-password login to a new stamp after a concurrent password reset.
            if (user.SecurityStamp == null || !user.IsActive || (user.RequireEmailConfirmation && !user.EmailConfirmed))
                throw new InvalidOperationException("The account is not eligible to sign in.");
            var expectedStamp = user.SecurityStamp;
            var expectedUserName = user.UserName;
            await using var transaction = await _context.Database.BeginTransactionAsync();
            await _context.Database.ExecuteSqlRawAsync("""
                DECLARE @result int;
                EXEC @result = sys.sp_getapplock @Resource=N'Algara.AccessManagement', @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=15000;
                IF @result < 0 THROW 51004, 'Access management is busy.', 1;
                """);
            await _context.Entry(user).ReloadAsync();
            if (_context.Entry(user).State == EntityState.Detached || user.SecurityStamp != expectedStamp ||
                !string.Equals(user.UserName, expectedUserName, StringComparison.Ordinal) ||
                !user.IsActive || (user.RequireEmailConfirmation && !user.EmailConfirmed))
                throw new InvalidOperationException("The account is not eligible to sign in.");

            if (provider != null)
            {
                var staff = Algara.Identity.Authorization.StaffRoles.All.ToArray();
                if (!await _context.UserExternalLogins.AnyAsync(l => l.UserN == user.N && l.Provider == provider && l.Subject == subject) ||
                    await _context.UserRoles.AnyAsync(r => r.UserN == user.N && staff.Contains(r.Role.Name)) ||
                    grantId is not Guid id || !await ExternalLoginGrants.ConsumeAsync(_context, id, httpContext.RequestAborted))
                    throw new InvalidOperationException("The account is not eligible for external sign-in.");
            }

            var activeSessions = await _context.UserSessions
                .Where(us => us.UserN == user.N && us.IsActive)
                .OrderBy(us => us.CreatedAt)
                .ToListAsync();

            // Ако има повече от 10 активни сесии, изтриваме най-старата
            if (activeSessions.Count >= 10)
            {
                var oldestSession = activeSessions.First();
                oldestSession.IsActive = false;
                _context.UserSessions.Update(oldestSession);
            }

            var session = new UserSession
            {
                UserN = user.N,
                SessionId = Guid.NewGuid().ToString(),
                CreatedAt = DateTime.Now,
                DeviceInfo = "",
                IsActive = true,
                TimeZoneOffset = timeZoneOffset
            };
            _context.UserSessions.Add(session);

            user.LastLoginSessionId = session.SessionId;
            user.LastLoginDate = DateTime.Now;
            await _context.SaveChangesAsync();

            var claims = new List<Claim>
            {
                new Claim(ClaimTypes.NameIdentifier, user.Id), // UserId
                new Claim(ClaimTypes.Name, user.UserName), // Username
                new Claim(ClaimTypes.Email, user.Email), // Email
                new Claim("DisplayName", GetDisplayName(user)),
                new Claim("SecurityStamp", user.SecurityStamp), // SecurityStamp за валидация
                new Claim("SessionId", session.SessionId) // Добавяме SessionId
            };

            var roles = await GetRolesAsync(user);
            claims.AddRange(roles.Select(role => new Claim(ClaimTypes.Role, role)));
            if (provider != null) claims.Add(new Claim(ExternalLoginSession.ProviderClaim, provider));

            var claimsIdentity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
            
            var authProperties = new AuthenticationProperties
            {
                IsPersistent = rememberMe, // Ако е true, запазваме сесията
                ExpiresUtc = rememberMe ? DateTime.UtcNow.AddDays(14) : DateTime.UtcNow.AddMinutes(30)
            };

            await transaction.CommitAsync();
            await httpContext.SignInAsync(
                CookieAuthenticationDefaults.AuthenticationScheme,
                new ClaimsPrincipal(claimsIdentity),
                authProperties);
        }

        public async Task SignOutAsync(HttpContext httpContext)
        {
            var userId = httpContext.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            var sessionId = httpContext.User.FindFirst("SessionId")?.Value;

            if (!string.IsNullOrEmpty(userId) && !string.IsNullOrEmpty(sessionId))
            {
                var user = await _context.Users.FirstOrDefaultAsync(u => u.Id == userId);
                if (user != null)
                {
                    var session = await _context.UserSessions
                        .FirstOrDefaultAsync(us => us.UserN == user.N && us.SessionId == sessionId);

                    if (session != null)
                    {
                        session.IsActive = false;
                        await _context.SaveChangesAsync();
                    }
                }
            }

            await httpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        }

        public async Task<IList<string>> GetRolesAsync(ApplicationUser user)
        {
            return await _context.UserRoles
                .Where(ur => ur.UserN == user.N) // Сравняваме по N, а не Id
                .Select(ur => ur.Role.Name) // Извличаме името на ролята
                .ToListAsync();
        }

        public async Task<bool> IsInRoleAsync(ApplicationUser user, string roleName)
        {
            return await _context.UserRoles
                .AnyAsync(ur => ur.UserN == user.N && ur.Role.Name == roleName);
        }

        public async Task<bool> AddUserToRoleAsync(string username, string roleName)
        {
            // Registration may grant only the customer role; all staff changes require an audited actor.
            if (!string.Equals(roleName, "User", StringComparison.Ordinal)) return false;
            var user = await _context.Users.FirstOrDefaultAsync(u => u.UserName == username);
            if (user == null) return false;

            var role = await _context.Roles.FirstOrDefaultAsync(r => r.Name == roleName);
            if (role == null) return false;

            // Проверяваме дали вече има тази роля
            bool hasRole = await _context.UserRoles.AnyAsync(ur => ur.UserN == user.N && ur.RoleN == role.N);
            if (hasRole) return false;

            // Добавяме роля
            var userRole = new UserRole { UserN = user.N, RoleN = role.N };
            _context.UserRoles.Add(userRole);
            // Persist role and stamp together, so every older cookie loses its rights.
            user.SecurityStamp = Guid.NewGuid().ToString();
            await _context.SaveChangesAsync();

            return true;
        }

        public async Task<bool> RemoveUserFromRoleAsync(string username, string roleName)
        {
            if (!string.Equals(roleName, "User", StringComparison.Ordinal)) return false;
            var user = await _context.Users.FirstOrDefaultAsync(u => u.UserName == username);
            if (user == null) return false;

            var role = await _context.Roles.FirstOrDefaultAsync(r => r.Name == roleName);
            if (role == null) return false;

            var userRole = await _context.UserRoles.FirstOrDefaultAsync(ur => ur.UserN == user.N && ur.RoleN == role.N);
            if (userRole == null) return false;

            _context.UserRoles.Remove(userRole);
            user.SecurityStamp = Guid.NewGuid().ToString();
            await _context.SaveChangesAsync();

            return true;
        }

        public async Task<List<Claim>> GetUserClaimsAsync(ApplicationUser user)
        {
            var claims = new List<Claim>
            {
                new Claim(ClaimTypes.NameIdentifier, user.Id),
                new Claim(ClaimTypes.Name, user.UserName),
                new Claim(ClaimTypes.Email, user.Email ?? ""),
                new Claim("DisplayName", GetDisplayName(user)),
                new Claim("SecurityStamp", user.SecurityStamp ?? ""),
                new Claim("SessionId", user.LastLoginSessionId??"") // 
            };

            var roles = await GetRolesAsync(user);
            claims.AddRange(roles.Select(role => new Claim(ClaimTypes.Role, role)));

            return claims;
        }

        public async Task<UserSession?> GetActiveSessionAsync(int userN, string sessionId)
        {
            return await _context.UserSessions
                .FirstOrDefaultAsync(us => us.UserN == userN && us.SessionId == sessionId && us.IsActive);
        }

        private static string GetDisplayName(ApplicationUser user)
        {
            var fullNameFromParts = $"{user.FirstName} {user.LastName}".Trim();
            if (!string.IsNullOrWhiteSpace(fullNameFromParts))
                return fullNameFromParts;

            if (!string.IsNullOrWhiteSpace(user.FullName) &&
                !string.Equals(user.FullName, user.Email, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(user.FullName, user.UserName, StringComparison.OrdinalIgnoreCase))
            {
                return user.FullName;
            }

            return user.UserName;
        }

        public async Task ForceSignOutAllSessionsAsync(string userId)
        {
            await using var transaction = await _context.Database.BeginTransactionAsync();
            await AcquireAccessLockAsync();
            var user = await _context.Users.FirstOrDefaultAsync(u => u.Id == userId);
            if (user == null)
            {
                _logger.LogWarning($"Опит за принудително излизане на несъществуващ потребител с ID: {userId}");
                return;
            }
            await _context.Entry(user).ReloadAsync();
            if (_context.Entry(user).State == EntityState.Detached) return;

            // Деактивираме всички сесии
            var sessions = await _context.UserSessions.Where(us => us.UserN == user.N).ToListAsync();
            foreach (var session in sessions)
            {
                session.IsActive = false;
            }

            // Обновяваме SecurityStamp (принуждава всички да се излогнат)
            user.SecurityStamp = Guid.NewGuid().ToString();

            await _context.SaveChangesAsync();
            await transaction.CommitAsync();
        }

        private Task<int> AcquireAccessLockAsync() => _context.Database.ExecuteSqlRawAsync("""
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock @Resource=N'Algara.AccessManagement', @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=15000;
            IF @result < 0 THROW 51004, 'Access management is busy.', 1;
            """);
    }
}
