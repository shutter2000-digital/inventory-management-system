using System.Globalization;
using System.Text;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace Inventory.Infrastructure.Persistence;

public sealed class DatabaseConfigurationException : InvalidOperationException
{
    public DatabaseConfigurationException(string message) : base(message)
    {
    }
}

public static class DatabaseConnections
{
    public const string RuntimeConnectionName = "InventoryRuntime";
    public const string MigrationConnectionName = "InventoryMigrations";
    private const string RuntimeUrlAlias = "DATABASE_URL";
    private const string MigrationUrlAlias = "DATABASE_MIGRATION_URL";
    private const int NeonRuntimePoolLimit = 5;
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static string? Runtime(IConfiguration configuration) =>
        Resolve(configuration, RuntimeConnectionName, RuntimeUrlAlias, forMigrations: false);

    public static string Migrations(IConfiguration configuration) =>
        Resolve(configuration, MigrationConnectionName, MigrationUrlAlias, forMigrations: true)
        ?? throw new DatabaseConfigurationException(
            $"Set ConnectionStrings__{MigrationConnectionName} or {MigrationUrlAlias} for the migration database.");

    private static string? Resolve(IConfiguration configuration, string name, string alias, bool forMigrations)
    {
        var value = configuration.GetConnectionString(name);
        var key = $"ConnectionStrings__{name}";
        if (string.IsNullOrWhiteSpace(value))
        {
            value = configuration[alias];
            key = alias;
        }

        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        try
        {
            value = value.Trim();
            var schemeSeparator = value.IndexOf("://", StringComparison.Ordinal);
            var keywordSeparator = value.IndexOf('=');
            var isUrl = schemeSeparator >= 0 && (keywordSeparator < 0 || schemeSeparator < keywordSeparator);
            var connection = isUrl
                ? ParseUrl(value, key, schemeSeparator)
                : new NpgsqlConnectionStringBuilder(value);

            if (string.IsNullOrWhiteSpace(connection.Host))
            {
                throw Invalid(key, "specify a PostgreSQL host.");
            }

            if (connection.PersistSecurityInfo || connection.LogParameters || connection.IncludeErrorDetail)
            {
                throw Invalid(key, "disable connection, SQL parameter and error detail disclosure options.");
            }

            ApplyNeonSettings(connection, key, forMigrations);
            return connection.ConnectionString;
        }
        catch (Exception error) when (error is ArgumentException or FormatException or OverflowException or NotSupportedException)
        {
            // URI and provider exceptions may embed parts of the supplied credential.
            throw Invalid(key, "use a valid PostgreSQL URL or Npgsql connection string.");
        }
    }

    private static NpgsqlConnectionStringBuilder ParseUrl(string value, string key, int schemeSeparator)
    {
        if (HasInvalidUrlCharacters(value)
            || !Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("postgresql" or "postgres")
            || uri.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6)
            || uri.Fragment.Length != 0
            || uri.Port is 0)
        {
            throw Invalid(key, "use a valid PostgreSQL URL with one TCP host and no fragment.");
        }

        var userInfo = uri.GetComponents(UriComponents.UserInfo, UriFormat.UriEscaped);
        var credentialSeparator = userInfo.IndexOf(':');
        if (credentialSeparator <= 0 || credentialSeparator == userInfo.Length - 1)
        {
            throw Invalid(key, "specify a username and password in the PostgreSQL URL.");
        }

        var address = value.Split('?', 2)[0];
        var databaseSeparator = address.IndexOf('/', schemeSeparator + 3);
        if (databaseSeparator < 0 || databaseSeparator == address.Length - 1
            || address.AsSpan(databaseSeparator + 1).Contains('/'))
        {
            throw Invalid(key, "specify a single database name in the PostgreSQL URL.");
        }

        var connection = new NpgsqlConnectionStringBuilder
        {
            Host = uri.IdnHost,
            Port = uri.Port < 0 ? 5432 : uri.Port,
            Username = Decode(userInfo[..credentialSeparator], key),
            Password = Decode(userInfo[(credentialSeparator + 1)..], key),
            Database = Decode(address[(databaseSeparator + 1)..], key)
        };

        if (uri.Query.Length > 1)
        {
            ApplyUrlOptions(connection, uri.Query[1..], key);
        }

        return connection;
    }

    private static bool HasInvalidUrlCharacters(string value)
    {
        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            if (char.IsWhiteSpace(character) || char.IsControl(character) || character == '\\'
                || (character == '%' && (index + 2 >= value.Length
                    || !Uri.IsHexDigit(value[index + 1]) || !Uri.IsHexDigit(value[index + 2]))))
            {
                return true;
            }
        }

        return false;
    }

    private static string Decode(string value, string key)
    {
        var decoded = value.Contains('%') ? DecodeEscapedUtf8(value) : value;
        if (decoded.Any(char.IsControl))
        {
            throw Invalid(key, "remove control characters from the PostgreSQL URL.");
        }

        return decoded;
    }

    private static string DecodeEscapedUtf8(string value)
    {
        var decoded = new StringBuilder(value.Length);
        var bytes = new byte[value.Length / 3];
        for (var index = 0; index < value.Length;)
        {
            if (value[index] != '%')
            {
                decoded.Append(value[index++]);
                continue;
            }

            var count = 0;
            do
            {
                // The URL check validates each percent triplet before component decoding.
                bytes[count++] = (byte)((Uri.FromHex(value[index + 1]) << 4) | Uri.FromHex(value[index + 2]));
                index += 3;
            } while (index < value.Length && value[index] == '%');

            decoded.Append(StrictUtf8.GetString(bytes.AsSpan(0, count)));
        }

        return decoded.ToString();
    }

    private static void ApplyUrlOptions(NpgsqlConnectionStringBuilder connection, string query, string key)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var option in query.Split('&'))
        {
            var separator = option.IndexOf('=');
            if (separator <= 0 || separator == option.Length - 1)
            {
                throw Invalid(key, "provide a value for each PostgreSQL URL option.");
            }

            var name = Decode(option[..separator], key).ToLowerInvariant();
            if (!seen.Add(name))
            {
                throw Invalid(key, "specify each PostgreSQL URL option only once.");
            }

            var value = Decode(option[(separator + 1)..], key);
            switch (name)
            {
                case "sslmode":
                    connection.SslMode = value.ToLowerInvariant() switch
                    {
                        "disable" => SslMode.Disable,
                        "allow" => SslMode.Allow,
                        "prefer" => SslMode.Prefer,
                        "require" => SslMode.Require,
                        "verify-ca" => SslMode.VerifyCA,
                        "verify-full" => SslMode.VerifyFull,
                        _ => throw Invalid(key, "use a recognized PostgreSQL sslmode value.")
                    };
                    break;
                case "channel_binding":
                    connection.ChannelBinding = value.ToLowerInvariant() switch
                    {
                        "disable" => ChannelBinding.Disable,
                        "prefer" => ChannelBinding.Prefer,
                        "require" => ChannelBinding.Require,
                        _ => throw Invalid(key, "use a recognized PostgreSQL channel_binding value.")
                    };
                    break;
                case "application_name":
                    connection.ApplicationName = value;
                    break;
                case "connect_timeout":
                    if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var timeout)
                        || timeout <= 0)
                    {
                        throw Invalid(key, "use a positive connect_timeout in seconds.");
                    }
                    connection.Timeout = timeout;
                    break;
                default:
                    throw Invalid(key, "use only sslmode, channel_binding, application_name or connect_timeout URL options.");
            }
        }
    }

    private static void ApplyNeonSettings(NpgsqlConnectionStringBuilder connection, string key, bool forMigrations)
    {
        var hosts = connection.Host!.Split(',', StringSplitOptions.TrimEntries);
        var neonHost = hosts.Select(host => host.Split(':', 2)[0].TrimEnd('.'))
            .FirstOrDefault(host => host.EndsWith(".neon.tech", StringComparison.OrdinalIgnoreCase));
        if (neonHost is null)
        {
            return;
        }

        if (hosts.Length != 1 || neonHost.Split('.', 2)[0].EndsWith("-pooler", StringComparison.OrdinalIgnoreCase))
        {
            throw Invalid(key, "use a single direct Neon endpoint.");
        }

        if ((connection.ShouldSerialize("SSL Mode") && connection.SslMode is not (SslMode.Require or SslMode.VerifyFull))
            || connection.ChannelBinding == ChannelBinding.Disable
            || connection["Trust Server Certificate"] is true)
        {
            throw Invalid(key, "use Neon TLS with certificate and hostname verification and keep channel binding available.");
        }

        if (connection.Multiplexing)
        {
            throw Invalid(key, "disable multiplexing for direct Neon connections.");
        }

        connection.SslMode = SslMode.VerifyFull;
        connection.GssEncryptionMode = GssEncryptionMode.Disable;
        if (forMigrations)
        {
            connection.Pooling = false;
        }
        else
        {
            connection.MinPoolSize = 0;
            connection.MaxPoolSize = Math.Min(connection.MaxPoolSize, NeonRuntimePoolLimit);
        }
    }

    private static DatabaseConfigurationException Invalid(string key, string message) =>
        new($"Invalid database configuration in {key}. {message}");
}
