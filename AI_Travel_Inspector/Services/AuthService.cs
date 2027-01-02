using System.Globalization;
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
    private const int MaxEmailLength = 254;
    private const string InvalidEmailError = "Enter a valid email address.";
    private const string EmailTakenError = "That email address already has an account.";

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

    public async Task<(User? User, string? Error)> RegisterAsync(
        string email, string username, string password, string code)
    {
        email = NormalizeEmail(email);
        username = username.Trim();

        var registration = _settings.Current.Registration;
        if (registration == RegistrationMode.Closed)
            return (null, "New accounts are closed right now.");

        var needsInvite = registration == RegistrationMode.Code && !IsSharedCode(code);
        if (needsInvite && !await _invites.IsUsableAsync(code))
            return (null, "Wrong invite code.");
        if (!IsValidEmail(email))
            return (null, InvalidEmailError);
        if (!Regex.IsMatch(username, @"^[\p{L}\p{N}._-]{3,30}\z"))
            return (null, "Username must be 3-30 letters, digits, dots, dashes or underscores.");
        if (password.Length is < 8 or > 128)
            return (null, "Password must be 8-128 characters.");

        var user = new User { Username = username, Email = email };
        user.PasswordHash = _hasher.HashPassword(user, password);

        var result = UserSaveResult.Saved;
        async Task<bool> AddAsync() => (result = await _repository.TryAddAsync(user)) == UserSaveResult.Saved;

        var isAdded = needsInvite ? await _invites.UseAsync(code, AddAsync) : await AddAsync();
        if (isAdded is null)
            return (null, "Wrong invite code.");

        return result switch
        {
            UserSaveResult.Saved => (user, null),
            UserSaveResult.EmailTaken => (null, EmailTakenError),
            _ => (null, "That username is taken."),
        };
    }

    public Task<User?> GetAsync(string id) => _repository.GetAsync(id);

    public async Task<string?> SetEmailAsync(string userId, string email, string password)
    {
        email = NormalizeEmail(email);
        if (!IsValidEmail(email))
            return InvalidEmailError;

        var user = await _repository.GetAsync(userId);
        if (user is null || password.Length > 128
            || _hasher.VerifyHashedPassword(user, user.PasswordHash, password) == PasswordVerificationResult.Failed)
            return "Wrong password.";

        return await _repository.TrySetEmailAsync(userId, email) switch
        {
            UserSaveResult.Saved => null,
            UserSaveResult.EmailTaken => EmailTakenError,
            _ => "This account has been removed.",
        };
    }

    public async Task<User?> LoginAsync(string emailOrUsername, string password)
    {
        if (password.Length > 128)
            return null;

        var user = await _repository.GetByLoginAsync(NormalizeEmail(emailOrUsername));

        // Unknown users take as long as known ones, so response time does not reveal which accounts exist.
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

    // Browsers turn a domain such as exämple.se into xn--exmple-cua.se in email fields, but not in text fields.
    private static string NormalizeEmail(string email)
    {
        email = email.Trim();
        var at = email.LastIndexOf('@');
        if (at < 0)
            return email;

        try { return email[..(at + 1)] + new IdnMapping().GetAscii(email[(at + 1)..]); }
        catch (ArgumentException) { return email; }
    }

    private static bool IsValidEmail(string email)
        => email.Length <= MaxEmailLength && Regex.IsMatch(email, @"^[^\s@\p{C}]+@[^\s@\p{C}]+\.[^\s@\p{C}]+\z");

    private bool IsSharedCode(string code)
        => !string.IsNullOrEmpty(_settings.SharedCode)
            && CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(code.Trim()),
                Encoding.UTF8.GetBytes(_settings.SharedCode));
}
