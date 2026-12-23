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
    private readonly string? _registrationCode = Environment.GetEnvironmentVariable("REGISTRATION_CODE");
    private readonly string _unknownUserHash;

    public AuthService(IUserRepository repository)
    {
        _repository = repository;
        _unknownUserHash = _hasher.HashPassword(new User(), Guid.NewGuid().ToString());
    }

    public bool RegistrationCodeRequired => !string.IsNullOrWhiteSpace(_registrationCode);

    public async Task<(User? User, string? Error)> RegisterAsync(string username, string password, string code)
    {
        username = username.Trim();

        if (RegistrationCodeRequired && !IsRegistrationCode(code))
            return (null, "Wrong invite code.");
        if (!Regex.IsMatch(username, @"^[\p{L}\p{N}._-]{3,30}\z"))
            return (null, "Username must be 3-30 letters, digits, dots, dashes or underscores.");
        if (password.Length is < 8 or > 128)
            return (null, "Password must be 8-128 characters.");

        var user = new User { Username = username };
        user.PasswordHash = _hasher.HashPassword(user, password);

        return await _repository.TryAddAsync(user)
            ? (user, null)
            : (null, "That username is taken.");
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

    private bool IsRegistrationCode(string code)
        => CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(code.Trim()),
            Encoding.UTF8.GetBytes(_registrationCode!.Trim()));
}
