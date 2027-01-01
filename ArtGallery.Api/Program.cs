
using ArtGallery.Api.Data;
using ArtGallery.Api.Authentication;
using ArtGallery.Api.Entities;
using ArtGallery.Api.Provisioning;
using ArtGallery.Api.Repositories;
using ArtGallery.Api.Repositories.Interfaces;
using ArtGallery.Api.Services;
using ArtGallery.Api.Services.Interfaces;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args
});
var isInitialAccountsPreflightCommand = args.Length > 0 &&
    string.Equals(args[0], "preflight-initial-accounts", StringComparison.Ordinal);
var isInitialAccountsVerificationCommand = args.Length > 0 &&
    string.Equals(args[0], "verify-initial-accounts", StringComparison.Ordinal);
var isProvisioningCommand = args.Length > 0 &&
    (string.Equals(args[0], "provision-admin", StringComparison.Ordinal) ||
     string.Equals(args[0], "provision-initial-accounts", StringComparison.Ordinal));

// Disable default configuration sources to avoid file watching.
// Render's free Linux environment has a low inotify limit.
builder.Configuration.Sources.Clear();

// Load JSON configuration files without file watching.
builder.Configuration
    .SetBasePath(builder.Environment.ContentRootPath)
    .AddJsonFile(
        "appsettings.json",
        optional: false,
        reloadOnChange: false)
    .AddJsonFile(
        $"appsettings.{builder.Environment.EnvironmentName}.json",
        optional: true,
        reloadOnChange: false);

// Load User Secrets only in Development.
if (builder.Environment.IsDevelopment() && !isInitialAccountsPreflightCommand && !isInitialAccountsVerificationCommand)
{
    builder.Configuration.AddUserSecrets<Program>(
        optional: true
    );
}

// Environment variables have the highest priority.
builder.Configuration.AddEnvironmentVariables();

if (builder.Environment.IsProduction() && !isInitialAccountsPreflightCommand && !isInitialAccountsVerificationCommand)
{
    DatabaseConnectionConfiguration.CreateBuilder(builder.Configuration);
}

// Add services to the container.
builder.Services.AddControllers()
    .AddJsonOptions(opts =>
    {
        opts.JsonSerializerOptions.Converters.Add(
            new JsonStringEnumConverter());
    });

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(
        DatabaseConnectionConfiguration.CreateBuilder(builder.Configuration).ConnectionString));
builder.Services.AddScoped<IProvisioningDatabaseStartupOperations, EfProvisioningDatabaseStartupOperations>();
builder.Services.AddScoped<IProvisioningDatabaseSession, EfProvisioningDatabaseSession>();
builder.Services.AddScoped<IInitialAccountsPreflightOperations, EfInitialAccountsPreflightOperations>();
builder.Services.AddScoped<IInitialAccountsVerificationOperations, EfInitialAccountsVerificationOperations>();
builder.Services.AddSingleton<IApprovedSupabaseRootCertificateValidator, ApprovedSupabaseRootCertificateValidator>();

builder.Services.AddIdentityCore<ApplicationUser>(options =>
    {
        options.Password.RequiredLength = 12;
        options.Password.RequireDigit = true;
        options.Password.RequireLowercase = true;
        options.Password.RequireUppercase = true;
        options.Password.RequireNonAlphanumeric = true;
        options.Password.RequiredUniqueChars = 4;
        options.User.RequireUniqueEmail = true;
        options.Lockout.AllowedForNewUsers = true;
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
    })
    .AddRoles<IdentityRole<Guid>>()
    .AddSignInManager()
    .AddEntityFrameworkStores<AppDbContext>();

if (!isProvisioningCommand && !isInitialAccountsPreflightCommand && !isInitialAccountsVerificationCommand)
{
    var jwtSettings = JwtSettings.FromConfiguration(builder.Configuration);

    builder.Services.AddSingleton(jwtSettings);
    builder.Services.AddScoped<IAuthService, AuthService>();
    builder.Services
        .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
        .AddJwtBearer(options =>
        {
            options.MapInboundClaims = false;
            options.TokenValidationParameters = jwtSettings.CreateTokenValidationParameters();
        });
    builder.Services.AddScoped<IAuthorizationHandler, CurrentAdminAuthorizationHandler>();
    builder.Services.AddAuthorization(options =>
    {
        options.FallbackPolicy = new AuthorizationPolicyBuilder(JwtBearerDefaults.AuthenticationScheme)
            .RequireAuthenticatedUser()
            .Build();

        options.AddPolicy(CurrentAdminAuthorization.PolicyName, policy =>
        {
            policy.RequireAuthenticatedUser();
            policy.AddRequirements(new CurrentAdminRequirement());
        });
    });
    builder.Services.AddRateLimiter(options =>
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        options.OnRejected = (context, _) =>
        {
            var retryAfter = "60";
            if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfterValue))
            {
                retryAfter = Math.Max(1, (int)Math.Ceiling(retryAfterValue.TotalSeconds))
                    .ToString(CultureInfo.InvariantCulture);
            }

            context.HttpContext.Response.Headers["Retry-After"] = retryAfter;
            return ValueTask.CompletedTask;
        };
        options.AddPolicy("LoginPerClient", httpContext =>
        {
            // Use the socket peer only. Forwarded headers are not configured or trusted here.
            // Behind a reverse proxy, the peer may be a shared proxy address rather than the end user.
            var partitionKey = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            return RateLimitPartition.GetFixedWindowLimiter(
                partitionKey,
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 10,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                    AutoReplenishment = true
                });
        });
    });
}

builder.Services.AddScoped<CloudinaryService>();
builder.Services.AddScoped<IArtworkRepository, ArtworkRepository>();
builder.Services.AddScoped<ICategoryRepository, CategoryRepository>();
builder.Services.AddScoped<IArtworkService, ArtworkService>();
builder.Services.AddScoped<ICategoryService, CategoryService>();

builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowFE", policy =>
    {
        policy
            .AllowAnyHeader()
            .AllowAnyMethod()
            .WithOrigins("https://sai-gon-shop.vercel.app");
    });
});

await using var app = builder.Build();

if (isInitialAccountsPreflightCommand)
{
    if (args.Length != 1)
    {
        Console.WriteLine("CHECK|FAIL|Command arguments|No additional arguments are accepted.");
        Console.WriteLine("OVERALL|FAIL");
        return 1;
    }

    return await InitialAccountsPreflightCommand.RunAsync(
        app.Services,
        builder.Configuration,
        app.Environment,
        Console.Out);
}

if (isInitialAccountsVerificationCommand)
{
    if (args.Length != 1)
    {
        Console.WriteLine("CHECK|FAIL|Command arguments|No additional arguments are accepted.");
        Console.WriteLine("OVERALL|FAIL");
        return 1;
    }

    return await InitialAccountsVerificationCommand.RunAsync(
        app.Services,
        builder.Configuration,
        app.Environment,
        Console.Out);
}

if (isProvisioningCommand)
{
    if (args.Length != 1)
    {
        Console.Error.WriteLine("Provisioning commands do not accept command-line arguments.");
        return 2;
    }

    if (Console.IsInputRedirected)
    {
        Console.Error.WriteLine("Provisioning commands require an interactive terminal.");
        return 2;
    }

    if (string.Equals(args[0], "provision-initial-accounts", StringComparison.Ordinal))
    {
        return await SafeProvisioningCommand.RunInitialAccountsAsync(
            app.Services,
            builder.Configuration,
            Console.In,
            Console.Out,
            ReadPasswordWithoutEcho);
    }

    return await SafeProvisioningCommand.RunAdminAsync(
        app.Services,
        builder.Configuration,
        Console.In,
        Console.Out,
        ReadPasswordWithoutEcho);
}

app.UseRouting();
app.UseCors("AllowFE");
app.UseRateLimiter();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// app.UseHttpsRedirection();

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();

app.Run();
return 0;

static string ReadPasswordWithoutEcho()
{
    var password = new System.Text.StringBuilder();

    while (true)
    {
        var key = Console.ReadKey(intercept: true);

        if (key.Key == ConsoleKey.Enter)
        {
            Console.WriteLine();
            return password.ToString();
        }

        if (key.Key == ConsoleKey.Backspace)
        {
            if (password.Length > 0)
            {
                password.Length--;
            }

            continue;
        }

        if (!char.IsControl(key.KeyChar))
        {
            password.Append(key.KeyChar);
        }
    }
}

public partial class Program { }
