using System.IO.Compression;
using System.Reflection;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Console;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using Wookashi.FeatureSwitcher.Manager.Api.Configuration;
using Wookashi.FeatureSwitcher.Manager.Api.Extensions;
using Wookashi.FeatureSwitcher.Manager.Api.Services;
using Wookashi.FeatureSwitcher.Manager.Api.Services.NodeAuth;
using Wookashi.FeatureSwitcher.Manager.Database.Extensions;
using Wookashi.FeatureSwitcher.Shared.Abstraction.Json;
using Wookashi.FeatureSwitcher.Shared.Abstraction.Logger;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddControllers()
    .ConfigureApplicationPartManager(manager =>
    {
        manager.FeatureProviders.Add(new InternalControllerFeatureProvider());
    })
    // Timestamps go out as UTC ("…Z"), including ones relayed from nodes that send them without a zone.
    .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new UtcDateTimeJsonConverter()));
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new UtcDateTimeJsonConverter()));
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "Enter your JWT token"
    });
    options.AddSecurityRequirement(doc => new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecuritySchemeReference("Bearer", doc),
            new List<string>()
        }
    });
});

var dbConnectionString = builder.Configuration["Database:ConnectionString"] ?? string.Empty;
builder.Services.AddDatabase(dbConnectionString);

builder.Services.AddResponseCompression(opts =>
{
    opts.EnableForHttps = true;
    opts.Providers.Add<GzipCompressionProvider>();
    opts.Providers.Add<BrotliCompressionProvider>();
});
builder.Services.Configure<BrotliCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
builder.Services.Configure<GzipCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);

builder.Services.AddHttpClient();

// JWT configuration
builder.Services.Configure<JwtSettings>(builder.Configuration.GetSection("Jwt"));
builder.Services.AddScoped<AuthService>();
builder.Services.AddScoped<NodeAccessService>();
builder.Services.AddScoped<NodeService>();

// Signing of Manager -> Node requests (see NodeRequestSigner).
builder.Services.TryAddSingleton(TimeProvider.System);
builder.Services.AddSingleton<NodeSigningKeyService>();
builder.Services.AddSingleton<NodeRequestSigner>();
builder.Services.AddSingleton<NodeClockOffsets>();
builder.Services.AddHostedService<NodeSigningKeyHostedService>();

builder.Services.Configure<AuditLogSettings>(builder.Configuration.GetSection("AuditLog"));
builder.Services.Configure<FeatureUsageSettings>(builder.Configuration.GetSection("FeatureUsage"));
builder.Services.AddHostedService<AuditLogRetentionHostedService>();

//Console logs configuration
builder.Logging.ClearProviders();
builder.Logging.AddConsoleFormatter<MinimalConsoleFormatter, ConsoleFormatterOptions>();
builder.Logging.AddConsole(options => {
    options.FormatterName = "minimal";
});

var jwtSettings = builder.Configuration.GetSection("Jwt").Get<JwtSettings>() ?? new JwtSettings();

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = jwtSettings.Issuer,
            ValidAudience = jwtSettings.Audience,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSettings.SecretKey)),
            // The Manager both issues and validates its tokens, so there is no clock difference to tolerate.
            // The default 5 minutes would stretch the idle limit (ADR 0007) by that much.
            ClockSkew = TimeSpan.Zero
        };
    });

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("AdminOnly", p => p.RequireRole("Admin"));
});

var app = builder.Build();

var appVersion = typeof(Program).Assembly
    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
    .InformationalVersion?.Split('+')[0] ?? "unknown";

// Category must fall under "Wookashi.FeatureSwitcher" — otherwise the "Default: Warning" filter drops
// every Information entry logged here.
var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Wookashi.FeatureSwitcher.Manager.Api");
logger.LogInformation("=== Manager API Starting ===");
logger.LogInformation("Version: {Version}", appVersion);
logger.LogInformation("Environment: {Environment}", app.Environment.EnvironmentName);
logger.LogInformation("Database: {ConnectionString}", string.IsNullOrEmpty(dbConnectionString) ? "(in-memory)" : $"{dbConnectionString} (configured)");
logger.LogInformation("JWT Issuer: {Issuer}, Audience: {Audience}, Expiration: {Expiration} min",
    jwtSettings.Issuer, jwtSettings.Audience, jwtSettings.ExpirationMinutes);
logger.LogInformation("Session renewal: {SessionRenewal}",
    jwtSettings.MaxSessionMinutes > 0 ? $"while active, up to {jwtSettings.MaxSessionMinutes} min after login" : "disabled");
var featureUsageSettings = builder.Configuration.GetSection("FeatureUsage").Get<FeatureUsageSettings>() ?? new FeatureUsageSettings();
logger.LogInformation("Unread feature warning: {UnreadWarningAfter}",
    featureUsageSettings.UnreadWarningAfter > TimeSpan.Zero ? $"after {featureUsageSettings.UnreadWarningAfter}" : "disabled");
logger.LogInformation("================================");

var jwtSettingsErrors = jwtSettings.Validate();
if (jwtSettingsErrors.Count > 0)
{
    foreach (var error in jwtSettingsErrors)
    {
        logger.LogCritical("Manager will not start: {Error} Fix the setting and start the Manager again.", error);
    }

    throw new InvalidOperationException("Invalid JWT settings: " + string.Join(" ", jwtSettingsErrors));
}

if (dbConnectionString != string.Empty)
{
    app.MigrateDatabase();
}

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// app.UseHttpsRedirection();
app.UseResponseCompression();
app.UseDefaultFiles();
app.UseStaticFiles();

app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/health", () => Results.Ok(new { ok = true, version = appVersion, ts = DateTimeOffset.UtcNow })).ExcludeFromDescription();

app.MapControllers();
// Unknown API paths answer 404, not the web UI's index.html with 200: callers (nodes probing for an
// endpoint an older Manager lacks, scripts, the UI itself) must see that the endpoint does not exist.
// A literal "api" segment outranks the SPA fallback's catch-all; real endpoints outrank both.
app.MapFallback("/api/{**path}", () => Results.NotFound()).ExcludeFromDescription();
app.MapFallbackToFile("index.html");

app.Run();
