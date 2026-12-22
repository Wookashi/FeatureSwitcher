using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Wookashi.FeatureSwitcher.Manager.Abstraction.Database.Dtos;
using Wookashi.FeatureSwitcher.Manager.Abstraction.Database.Repositories;
using Wookashi.FeatureSwitcher.Manager.Api.Configuration;
using Wookashi.FeatureSwitcher.Manager.Api.Extensions;
using Wookashi.FeatureSwitcher.Manager.Api.Models;

namespace Wookashi.FeatureSwitcher.Manager.Api.Services;

/// <summary>Why a token was not renewed (ADR 0007).</summary>
internal enum SessionRenewalRefusal
{
    RenewalDisabled,
    TokenNotRenewable,
    UserNotFound,
    PasswordChanged,
    SessionLimitReached,
}

internal sealed class AuthService
{
    /// <summary>Login time (Unix seconds); copied unchanged on every renewal.</summary>
    public const string SessionStartClaim = "session_start";

    /// <summary>
    /// When the session ends for good (Unix seconds): the login time plus <see cref="JwtSettings.MaxSessionMinutes"/>,
    /// or the token's own expiry when renewal is off. Only for Manager Web, to warn before the session ends; the
    /// Manager itself decides from <see cref="SessionStartClaim"/>.
    /// </summary>
    public const string SessionEndClaim = "session_end";

    /// <summary>Keyed fingerprint of the password hash the session was started with.</summary>
    public const string PasswordFingerprintClaim = "pwd";

    private readonly JwtSettings _jwtSettings;
    private readonly IUserRepository _userRepository;
    private readonly TimeProvider _timeProvider;

    public AuthService(IOptions<JwtSettings> jwtSettings, IUserRepository userRepository, TimeProvider timeProvider)
    {
        _jwtSettings = jwtSettings.Value;
        _userRepository = userRepository;
        _timeProvider = timeProvider;
    }

    public bool ValidateCredentials(string username, string password)
    {
        var hash = _userRepository.GetPasswordHash(username);
        if (hash is null) return false;
        return BCrypt.Net.BCrypt.Verify(password, hash);
    }

    /// <summary>Starts a new session: called after the password was checked.</summary>
    public LoginResponse GenerateToken(string username)
    {
        var user = _userRepository.GetUserByUsername(username)
                   ?? throw new InvalidOperationException($"User '{username}' not found.");
        var passwordHash = _userRepository.GetPasswordHash(user.Username)
                           ?? throw new InvalidOperationException($"User '{username}' has no password.");

        var now = _timeProvider.GetUtcNow();
        return CreateToken(user, passwordHash, sessionStart: now, now);
    }

    /// <summary>
    /// Issues a new token for the session of <paramref name="principal"/>, built from the current user record.
    /// The session start is kept, so renewals never extend a session past <see cref="JwtSettings.MaxSessionMinutes"/>.
    /// </summary>
    public bool TryRenewToken(ClaimsPrincipal principal, out LoginResponse? response, out SessionRenewalRefusal refusal)
    {
        response = null;
        refusal = default;

        if (_jwtSettings.MaxSessionMinutes <= 0)
        {
            refusal = SessionRenewalRefusal.RenewalDisabled;
            return false;
        }

        var sessionStartValue = principal.FindFirst(SessionStartClaim)?.Value;
        var fingerprint = principal.FindFirst(PasswordFingerprintClaim)?.Value;
        if (fingerprint is null ||
            !long.TryParse(sessionStartValue, NumberStyles.None, CultureInfo.InvariantCulture, out var sessionStartSeconds))
        {
            refusal = SessionRenewalRefusal.TokenNotRenewable;
            return false;
        }

        var user = _userRepository.GetUserById(principal.GetUserId());
        var passwordHash = user is null ? null : _userRepository.GetPasswordHash(user.Username);
        if (user is null || passwordHash is null)
        {
            refusal = SessionRenewalRefusal.UserNotFound;
            return false;
        }

        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(fingerprint), Encoding.ASCII.GetBytes(PasswordFingerprint(passwordHash))))
        {
            refusal = SessionRenewalRefusal.PasswordChanged;
            return false;
        }

        var sessionStart = DateTimeOffset.FromUnixTimeSeconds(sessionStartSeconds);
        var now = _timeProvider.GetUtcNow();
        if (now >= sessionStart.AddMinutes(_jwtSettings.MaxSessionMinutes))
        {
            refusal = SessionRenewalRefusal.SessionLimitReached;
            return false;
        }

        response = CreateToken(user, passwordHash, sessionStart, now);
        return true;
    }

    private LoginResponse CreateToken(UserDto user, string passwordHash, DateTimeOffset sessionStart, DateTimeOffset now)
    {
        var expiresAt = now.AddMinutes(_jwtSettings.ExpirationMinutes);
        var sessionEnd = expiresAt;
        if (_jwtSettings.MaxSessionMinutes > 0)
        {
            sessionEnd = sessionStart.AddMinutes(_jwtSettings.MaxSessionMinutes);
            if (sessionEnd < expiresAt) expiresAt = sessionEnd;
        }

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.ToString(CultureInfo.InvariantCulture)),
            new(ClaimTypes.Name, user.Username),
            new(JwtRegisteredClaimNames.Iat, now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), ClaimValueTypes.Integer64),
            new(SessionStartClaim, sessionStart.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), ClaimValueTypes.Integer64),
            new(SessionEndClaim, sessionEnd.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), ClaimValueTypes.Integer64),
            new(PasswordFingerprintClaim, PasswordFingerprint(passwordHash)),
        };
        if (user.IsSystemAdmin)
        {
            claims.Add(new Claim(ClaimTypes.Role, "Admin"));
        }

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_jwtSettings.SecretKey));
        var token = new JwtSecurityToken(
            issuer: _jwtSettings.Issuer,
            audience: _jwtSettings.Audience,
            claims: claims,
            expires: expiresAt.UtcDateTime,
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));

        return new LoginResponse
        {
            Token = new JwtSecurityTokenHandler().WriteToken(token),
            ExpiresAt = expiresAt.UtcDateTime,
            IsSystemAdmin = user.IsSystemAdmin,
        };
    }

    /// <summary>
    /// Changes whenever the password changes. Keyed with the signing key, so the token reveals nothing about
    /// the stored hash.
    /// </summary>
    private string PasswordFingerprint(string passwordHash)
    {
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(_jwtSettings.SecretKey), Encoding.UTF8.GetBytes(passwordHash));
        return Convert.ToHexStringLower(mac, 0, 8);
    }
}
