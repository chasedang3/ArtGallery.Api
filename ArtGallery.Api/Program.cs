
using ArtGallery.Api.Data;
using ArtGallery.Api.Authentication;
using ArtGallery.Api.Entities;
using ArtGallery.Api.Provisioning;
using ArtGallery.Api.Repositories;
using ArtGallery.Api.Repositories.Interfaces;
using ArtGallery.Api.Services;
using ArtGallery.Api.Services.Interfaces;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using System.Text.Json.Serialization;

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args
});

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
if (builder.Environment.IsDevelopment())
{
    builder.Configuration.AddUserSecrets<Program>(
        optional: true
    );
}

// Environment variables have the highest priority.
builder.Configuration.AddEnvironmentVariables();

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
        builder.Configuration.GetConnectionString("DefaultConnection")));

builder.Services.AddIdentityCore<ApplicationUser>()
    .AddRoles<IdentityRole<Guid>>()
    .AddEntityFrameworkStores<AppDbContext>();

var isProvisionAdminCommand = args.Length > 0 &&
    string.Equals(args[0], "provision-admin", StringComparison.Ordinal);

if (!isProvisionAdminCommand)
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
    builder.Services.AddAuthorization();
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

if (args.Length > 0 && string.Equals(args[0], "provision-admin", StringComparison.Ordinal))
{
    if (args.Length != 1)
    {
        Console.Error.WriteLine("The provision-admin command does not accept command-line arguments.");
        return 2;
    }

    if (Console.IsInputRedirected)
    {
        Console.Error.WriteLine("The provision-admin command requires an interactive terminal.");
        return 2;
    }

    return await AdminProvisioningCommand.RunAsync(
        app.Services,
        Console.In,
        Console.Out,
        ReadPasswordWithoutEcho);
}

app.UseCors("AllowFE");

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
