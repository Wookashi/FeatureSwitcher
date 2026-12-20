using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Wookashi.FeatureSwitcher.Manager.Abstraction.Database.Repositories;
using Wookashi.FeatureSwitcher.Manager.Api.Extensions;
using Wookashi.FeatureSwitcher.Manager.Api.Models;
using Wookashi.FeatureSwitcher.Manager.Api.Services;

namespace Wookashi.FeatureSwitcher.Manager.Api.Controllers;

[ApiController]
[Route("api/auth")]
internal class AuthController : ControllerBase
{
    private readonly IUserRepository _userRepository;
    private readonly AuthService _authService;
    private readonly IAuditLogRepository _auditLog;
    private readonly ILogger<AuthController> _logger;

    public AuthController(IUserRepository userRepository, AuthService authService, IAuditLogRepository auditLog,
        ILogger<AuthController> logger)
    {
        _userRepository = userRepository;
        _authService = authService;
        _auditLog = auditLog;
        _logger = logger;
    }

    [HttpGet("setup-required")]
    [AllowAnonymous]
    public IActionResult SetupRequired()
    {
        return Ok(new { required = !_userRepository.AnyUsersExist() });
    }

    [HttpPost("setup")]
    [AllowAnonymous]
    public IActionResult Setup([FromBody] SetupRequest request)
    {
        if (_userRepository.AnyUsersExist())
            return Conflict(new { error = "Setup already completed. Users already exist." });

        if (string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrWhiteSpace(request.Password))
            return BadRequest(new { error = "Username and password are required." });

        var hash = BCrypt.Net.BCrypt.HashPassword(request.Password);
        _userRepository.CreateUser(request.Username.Trim(), hash, true, []);

        _auditLog.AddEntry(request.Username.Trim(), "Setup", "Initial admin account created");

        return Ok(_authService.GenerateToken(request.Username.Trim()));
    }

    [HttpPost("login")]
    [AllowAnonymous]
    public IActionResult Login([FromBody] LoginRequest request)
    {
        if (!_authService.ValidateCredentials(request.Username, request.Password))
        {
            return Unauthorized();
        }

        return Ok(_authService.GenerateToken(request.Username));
    }

    /// <summary>
    /// Exchanges a valid token for a new one in the same session (ADR 0007). Manager Web calls it only while
    /// the user is active.
    /// </summary>
    [HttpPost("refresh")]
    [Authorize]
    public IActionResult Refresh()
    {
        if (_authService.TryRenewToken(User, out var response, out var refusal))
        {
            return Ok(response);
        }

        var username = EscapeControlCharacters(User.GetUserName());
        switch (refusal)
        {
            case SessionRenewalRefusal.UserNotFound:
                _logger.LogWarning("Session of user {Username} not renewed: the user no longer exists. The session ends when its token expires.", username);
                break;
            case SessionRenewalRefusal.PasswordChanged:
                _logger.LogWarning("Session of user {Username} not renewed: the password was changed after the session started. The user has to log in again when the token expires.", username);
                break;
            case SessionRenewalRefusal.SessionLimitReached:
                _logger.LogInformation("Session of user {Username} not renewed: it reached the limit of Jwt:MaxSessionMinutes since login. The user has to log in again.", username);
                break;
            case SessionRenewalRefusal.TokenNotRenewable:
                _logger.LogInformation("Session of user {Username} not renewed: the token was issued before session renewal existed. The user has to log in again when it expires.", username);
                break;
            case SessionRenewalRefusal.RenewalDisabled:
                _logger.LogInformation("Session of user {Username} not renewed: renewal is turned off (Jwt:MaxSessionMinutes = 0).", username);
                break;
        }

        return Unauthorized();
    }

    [HttpGet("me")]
    [Authorize]
    public IActionResult Me()
    {
        var userId = User.GetUserId();
        var dto = _userRepository.GetUserById(userId);
        if (dto is null) return NotFound();
        return Ok(dto);
    }

    [HttpPut("password")]
    [Authorize]
    public IActionResult ChangePassword([FromBody] ChangePasswordRequest request)
    {
        var userId = User.GetUserId();
        var username = User.GetUserName();

        var hash = _userRepository.GetPasswordHash(username);
        if (hash is null || !BCrypt.Net.BCrypt.Verify(request.CurrentPassword, hash))
            return BadRequest(new { error = "Current password is incorrect." });

        if (string.IsNullOrWhiteSpace(request.NewPassword))
            return BadRequest(new { error = "New password is required." });

        var newHash = BCrypt.Net.BCrypt.HashPassword(request.NewPassword);
        _userRepository.UpdatePassword(userId, newHash);
        _auditLog.AddEntry(username, "PasswordChange", "User changed their password");

        return Ok(new { message = "Password changed successfully." });
    }

    /// <summary>Usernames are not restricted, so control characters are escaped before they reach the log.</summary>
    private static string EscapeControlCharacters(string value)
        => string.Concat(value.Select(c => char.IsControl(c) ? $"\\u{(int)c:x4}" : c.ToString()));
}
