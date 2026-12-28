using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AI_Travel_Inspector.Models;
using AI_Travel_Inspector.Repositories;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;

namespace AI_Travel_Inspector.Services;

public class AuthService
{
    private readonly IUserRepository _repository;
    private readonly PasswordHasher<User> _hasher = new();
    private readonly IInviteRepository _invites;
    private readonly SettingsStore _settings;
    private readonly string _unknownUserHash;

    public AuthService(IUserRepository repository, IInviteRepository invites, SettingsStore settings)
    {
        _repository = repository;
        _invites = invites;
        _settings = settings;
        _unknownUserHash = _hasher.HashPassword(new User(), Guid.NewGuid().ToString());
    }

    public bool RegistrationCodeRequired => _settings.Current.Registration == RegistrationMode.Code;
    public bool RegistrationClosed => _settings.Current.Registration == RegistrationMode.Closed;

    public async Task<(User? User, string? Error)> RegisterAsync(string username, string password, string code)
    {
        username = username.Trim();

        var registration = _settings.Current.Registration;
        if (registration == RegistrationMode.Closed)
            return (null, "New accounts are closed right now.");

        var needsInvite = registration == RegistrationMode.Code && !IsSharedCode(code);
        if (needsInvite && !await _invites.IsUsableAsync(code))
            return (null, "Wrong invite code.");
        if (!Regex.IsMatch(username, @"^[\p{L}\p{N}._-]{3,30}\z"))
            return (null, "Username must be 3-30 letters, digits, dots, dashes or underscores.");
        if (password.Length is < 8 or > 128)
            return (null, "Password must be 8-128 characters.");

        var user = new User { Username = username };
        user.PasswordHash = _hasher.HashPassword(user, password);

        var isAdded = needsInvite
            ? await _invites.UseAsync(code, () => _repository.TryAddAsync(user))
            : await _repository.TryAddAsync(user);
        return isAdded switch
        {
            true => (user, null),
            false => (null, "That username is taken."),
            null => (null, "Wrong invite code."),
        };
    }

    public async Task<User?> LoginAsync(string username, string password)
    {
        if (password.Length > 128)
            return null;

        var user = await _repository.GetByUsernameAsync(username.Trim());

        // Unknown users take as long as known ones, so response time does not reveal which usernames exist.
        var result = _hasher.VerifyHashedPassword(
            user ?? new User(),
            user?.PasswordHash ?? _unknownUserHash,
            password);

        return result == PasswordVerificationResult.Failed ? null : user;
    }

    public static ClaimsPrincipal CreatePrincipal(User user)
        => new(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, user.Id), new Claim(ClaimTypes.Name, user.Username)],
            CookieAuthenticationDefaults.AuthenticationScheme));

    private bool IsSharedCode(string code)
        => !string.IsNullOrEmpty(_settings.SharedCode)
            && CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(code.Trim()),
                Encoding.UTF8.GetBytes(_settings.SharedCode));
}
