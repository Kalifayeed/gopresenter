using System.IO;
using System.Reflection;
using GoPresenter.Repositories;
using Npgsql;

namespace GoPresenter.Data
{
    /// <summary>
    /// Resolves the connection string to the shared remote PostgreSQL database used for both
    /// song sync (<see cref="SongSyncService"/>) and organization/branch management (<see cref="TenantService"/>).
    /// Both services talk to the same physical database, just different tables.
    /// </summary>
    public static class RemoteConnection
    {
        /// <summary>Setting that overrides the built-in connection (postgres:// URL or Npgsql string).</summary>
        public const string ConnectionSettingKey = "RemoteSongDb";

        /// <summary>
        /// The connection comes from the <see cref="ConnectionSettingKey"/> setting, else from the
        /// RemoteDb.txt embedded at build time (kept out of git so the password isn't published).
        /// </summary>
        public static string? Resolve()
        {
            var raw = SettingsRepository.GetValue(ConnectionSettingKey);
            if (string.IsNullOrWhiteSpace(raw))
            {
                using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("GoPresenter.RemoteDb.txt");
                if (stream == null) return null;
                raw = new StreamReader(stream).ReadToEnd();
            }
            raw = raw.Trim();
            return raw.Length == 0 ? null : ToNpgsql(raw);
        }

        /// <summary>Converts a postgres://user:pass@host:port/db?sslmode=require URL to an Npgsql connection string.</summary>
        internal static string ToNpgsql(string raw)
        {
            if (!raw.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) &&
                !raw.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
                return raw;

            var uri = new Uri(raw);
            var userInfo = uri.UserInfo.Split(':', 2);
            var b = new NpgsqlConnectionStringBuilder
            {
                Host     = uri.Host,
                Port     = uri.IsDefaultPort || uri.Port <= 0 ? 5432 : uri.Port,
                Database = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/')),
                Username = Uri.UnescapeDataString(userInfo[0]),
                Password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : null,
                Timeout  = 10,
                CommandTimeout = 30,
            };
            foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = pair.Split('=', 2);
                if (kv[0].Equals("sslmode", StringComparison.OrdinalIgnoreCase) && kv.Length == 2 &&
                    Enum.TryParse<SslMode>(kv[1].Replace("-", ""), true, out var mode))
                    b.SslMode = mode;
            }
            return b.ConnectionString;
        }

        /// <summary>True for the connectivity-ish exceptions sync/tenant calls should treat as "try later", not a bug.</summary>
        public static bool IsConnectivityException(Exception ex) =>
            ex is NpgsqlException or IOException or TimeoutException or System.Net.Sockets.SocketException;
    }
}
