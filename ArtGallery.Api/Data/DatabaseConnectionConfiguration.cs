using Microsoft.Extensions.Configuration;
using Npgsql;

namespace ArtGallery.Api.Data;

internal static class DatabaseConnectionConfiguration
{
    public static NpgsqlConnectionStringBuilder CreateBuilder(IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("ConnectionStrings:DefaultConnection is not configured.");
        }

        NpgsqlConnectionStringBuilder builder;
        try
        {
            builder = new NpgsqlConnectionStringBuilder(connectionString);
        }
        catch (ArgumentException)
        {
            throw new InvalidOperationException("The configured PostgreSQL connection string is invalid.");
        }

        if (!string.IsNullOrWhiteSpace(builder.RootCertificate))
        {
            throw new InvalidOperationException("Root Certificate must be configured only through Database:RootCertificate.");
        }

        var rootCertificate = configuration["Database:RootCertificate"];
        if (string.IsNullOrWhiteSpace(rootCertificate))
        {
            throw new InvalidOperationException("Database:RootCertificate is not configured.");
        }

        if (!File.Exists(rootCertificate))
        {
            throw new InvalidOperationException("The configured PostgreSQL Root Certificate file is unavailable.");
        }

        builder.RootCertificate = rootCertificate;

        if (builder.SslMode != SslMode.VerifyFull)
        {
            throw new InvalidOperationException("PostgreSQL connections require SSL Mode VerifyFull.");
        }

        if (TrustServerCertificateEnabled(builder))
        {
            throw new InvalidOperationException("Trust Server Certificate must not be enabled.");
        }

        builder["Trust Server Certificate"] = false;
        return builder;
    }

    public static bool TrustServerCertificateEnabled(NpgsqlConnectionStringBuilder builder) =>
        builder.TryGetValue("Trust Server Certificate", out var value) &&
        bool.TryParse(value?.ToString(), out var enabled) &&
        enabled;
}