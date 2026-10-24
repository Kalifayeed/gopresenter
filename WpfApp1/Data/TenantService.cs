using GoPresenter.Repositories;
using Npgsql;

namespace GoPresenter.Data
{
    /// <summary>
    /// Multitenancy: every installation belongs to one <c>organization</c> and one <c>branch</c>
    /// within it. Songs synced via <see cref="SongSyncService"/> are scoped to the organization
    /// (so unrelated organizations never see each other's songs) and each song is either shared with
    /// every branch of the organization or kept to the one branch that created it.
    ///
    /// Branches of the same organization share the full song library; joining an organization is
    /// done with a short join code generated when the organization is created.
    ///
    /// The current organization/branch is stored locally as settings (see <see cref="SettingsRepository"/>),
    /// resolved once at setup time and then just read from disk — no login happens on every launch.
    /// </summary>
    public static class TenantService
    {
        private const string OrgIdKey     = "OrganizationId";
        private const string OrgNameKey   = "OrganizationName";
        private const string OrgCodeKey   = "OrganizationJoinCode";
        private const string BranchIdKey  = "BranchId";
        private const string BranchNameKey = "BranchName";

        /// <summary>
        /// Fixed id for the organization every pre-multitenancy install is folded into, so upgrading
        /// doesn't force existing branches to re-register before they see their songs again.
        /// </summary>
        public static readonly Guid DefaultOrganizationId = Guid.Parse("00000000-0000-0000-0000-000000000001");
        private const string DefaultOrganizationName = "RATC";
        private const string DefaultOrganizationJoinCode = "RATC-MAIN";
        private const string DefaultBranchName = "TGC Rongai";

        public readonly record struct Result(bool Ok, string Message)
        {
            public static Result Success(string message) => new(true, message);
            public static Result Failure(string message) => new(false, message);
        }

        // ── Local state ──────────────────────────────────────────────────────

        public static bool IsConfigured => OrganizationId != null;

        public static Guid? OrganizationId =>
            Guid.TryParse(SettingsRepository.GetValue(OrgIdKey), out var g) ? g : null;

        public static string? OrganizationName => SettingsRepository.GetValue(OrgNameKey);

        public static string? JoinCode => SettingsRepository.GetValue(OrgCodeKey);

        public static Guid? BranchId =>
            Guid.TryParse(SettingsRepository.GetValue(BranchIdKey), out var g) ? g : null;

        public static string? BranchName => SettingsRepository.GetValue(BranchNameKey);

        /// <summary>
        /// For an install that was already syncing songs before multitenancy existed: silently folds it
        /// into the default organization/branch instead of making it go through setup again. Local-only,
        /// no network needed — the branch row itself is registered lazily by <see cref="EnsureBranchRegisteredAsync"/>
        /// the next time a sync actually reaches the remote database.
        /// </summary>
        public static void AdoptDefaultOrganizationIfUpgrading()
        {
            if (IsConfigured) return;

            using var local = DatabaseService.OpenConnection();
            using var cmd = local.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM Songs WHERE Status = 'synced'";
            bool hadSyncedSongs = Convert.ToInt64(cmd.ExecuteScalar()) > 0;
            if (!hadSyncedSongs) return;

            SettingsRepository.SetValue(OrgIdKey, DefaultOrganizationId.ToString());
            SettingsRepository.SetValue(OrgNameKey, DefaultOrganizationName);
            SettingsRepository.SetValue(OrgCodeKey, DefaultOrganizationJoinCode);
            SettingsRepository.SetValue(BranchNameKey, DefaultBranchName);
            // BranchIdKey stays unset; EnsureBranchRegisteredAsync resolves/creates it once online.
        }

        /// <summary>Clears the local organization/branch and forces every synced song to be re-pushed under
        /// whatever organization is set up next, so songs never silently leak between organizations.</summary>
        public static void LeaveOrganization()
        {
            SettingsRepository.SetValue(OrgIdKey, "");
            SettingsRepository.SetValue(OrgNameKey, "");
            SettingsRepository.SetValue(OrgCodeKey, "");
            SettingsRepository.SetValue(BranchIdKey, "");
            SettingsRepository.SetValue(BranchNameKey, "");

            using var local = DatabaseService.OpenConnection();
            using var cmd = local.CreateCommand();
            // NULL, not '': idx_songs_remote is a unique index that only exempts NULL, so setting every
            // matching row to the same empty string would collide the moment a second row matched.
            cmd.CommandText = "UPDATE Songs SET Status = 'new', RemoteId = NULL WHERE Status = 'synced'";
            cmd.ExecuteNonQuery();
        }

        // ── Remote operations ────────────────────────────────────────────────

        /// <summary>Creates a brand-new organization and its first branch, and adopts it locally.</summary>
        public static async Task<Result> CreateOrganizationAsync(string organizationName, string branchName)
        {
            organizationName = organizationName.Trim();
            branchName = branchName.Trim();
            if (organizationName.Length == 0) return Result.Failure("Organization name is required.");
            if (branchName.Length == 0) return Result.Failure("Branch name is required.");

            var connectionString = RemoteConnection.Resolve();
            if (connectionString == null) return Result.Failure("No remote song library is configured for this build.");

            try
            {
                await using var remote = new NpgsqlConnection(connectionString);
                await remote.OpenAsync().ConfigureAwait(false);
                await EnsureSchemaAsync(remote).ConfigureAwait(false);

                Guid orgId = Guid.Empty;
                string code = "";
                for (int attempt = 0; attempt < 10 && orgId == Guid.Empty; attempt++)
                {
                    code = GenerateJoinCode();
                    await using var ins = new NpgsqlCommand("""
                        INSERT INTO organizations (name, join_code) VALUES (@name, @code)
                        ON CONFLICT (join_code) DO NOTHING
                        RETURNING id
                        """, remote);
                    ins.Parameters.AddWithValue("name", organizationName);
                    ins.Parameters.AddWithValue("code", code);
                    if (await ins.ExecuteScalarAsync().ConfigureAwait(false) is Guid g) orgId = g;
                }
                if (orgId == Guid.Empty) return Result.Failure("Could not generate a unique join code — please try again.");

                var branchId = await FindOrCreateBranchAsync(remote, orgId, branchName).ConfigureAwait(false);
                AdoptOrganization(orgId, organizationName, code, branchId, branchName);

                return Result.Success($"Organization \"{organizationName}\" created. Share the join code {code} with other branches.");
            }
            catch (Exception ex) when (RemoteConnection.IsConnectivityException(ex))
            {
                Log($"create organization failed: {ex.Message}");
                return Result.Failure("Couldn't reach the song library. Check your network connection and try again.");
            }
        }

        /// <summary>One branch of an organization, as shown in the "log in as" picker.</summary>
        public readonly record struct BranchInfo(Guid Id, string Name);

        /// <summary>Looks up an organization by its join code and lists its existing branches, so the
        /// person joining can pick which one they're logging in as instead of blindly creating a new one.</summary>
        public static async Task<(Result Result, string? OrganizationName, List<BranchInfo> Branches)> FindOrganizationAsync(string joinCode)
        {
            joinCode = joinCode.Trim().ToUpperInvariant();
            if (joinCode.Length == 0) return (Result.Failure("Join code is required."), null, new());

            var connectionString = RemoteConnection.Resolve();
            if (connectionString == null) return (Result.Failure("No remote song library is configured for this build."), null, new());

            try
            {
                await using var remote = new NpgsqlConnection(connectionString);
                await remote.OpenAsync().ConfigureAwait(false);
                await EnsureSchemaAsync(remote).ConfigureAwait(false);

                Guid orgId; string orgName;
                await using (var find = new NpgsqlCommand("SELECT id, name FROM organizations WHERE join_code = @code", remote))
                {
                    find.Parameters.AddWithValue("code", joinCode);
                    await using var r = await find.ExecuteReaderAsync().ConfigureAwait(false);
                    if (!await r.ReadAsync().ConfigureAwait(false))
                        return (Result.Failure("No organization found with that join code."), null, new());
                    orgId = r.GetGuid(0);
                    orgName = r.GetString(1);
                }

                var branches = new List<BranchInfo>();
                await using (var list = new NpgsqlCommand(
                    "SELECT id, name FROM branches WHERE organization_id = @org ORDER BY name", remote))
                {
                    list.Parameters.AddWithValue("org", orgId);
                    await using var r = await list.ExecuteReaderAsync().ConfigureAwait(false);
                    while (await r.ReadAsync().ConfigureAwait(false))
                        branches.Add(new BranchInfo(r.GetGuid(0), r.GetString(1)));
                }

                return (Result.Success(orgName), orgName, branches);
            }
            catch (Exception ex) when (RemoteConnection.IsConnectivityException(ex))
            {
                Log($"find organization failed: {ex.Message}");
                return (Result.Failure("Couldn't reach the song library. Check your network connection and try again."), null, new());
            }
        }

        /// <summary>
        /// Joins an organization already looked up with <see cref="FindOrganizationAsync"/> — either logging
        /// in as one of its existing branches (<paramref name="existingBranchId"/>) or registering a new one
        /// (<paramref name="newBranchName"/>).
        /// </summary>
        public static async Task<Result> JoinOrganizationAsync(string joinCode, Guid? existingBranchId, string newBranchName)
        {
            joinCode = joinCode.Trim().ToUpperInvariant();
            if (joinCode.Length == 0) return Result.Failure("Join code is required.");
            if (existingBranchId == null && string.IsNullOrWhiteSpace(newBranchName))
                return Result.Failure("Please pick a branch, or name the new one.");

            var connectionString = RemoteConnection.Resolve();
            if (connectionString == null) return Result.Failure("No remote song library is configured for this build.");

            try
            {
                await using var remote = new NpgsqlConnection(connectionString);
                await remote.OpenAsync().ConfigureAwait(false);
                await EnsureSchemaAsync(remote).ConfigureAwait(false);

                Guid orgId; string orgName;
                await using (var find = new NpgsqlCommand("SELECT id, name FROM organizations WHERE join_code = @code", remote))
                {
                    find.Parameters.AddWithValue("code", joinCode);
                    await using var r = await find.ExecuteReaderAsync().ConfigureAwait(false);
                    if (!await r.ReadAsync().ConfigureAwait(false))
                        return Result.Failure("No organization found with that join code.");
                    orgId = r.GetGuid(0);
                    orgName = r.GetString(1);
                }

                Guid branchId;
                string branchName;
                if (existingBranchId != null)
                {
                    await using var findBranch = new NpgsqlCommand(
                        "SELECT name FROM branches WHERE id = @id AND organization_id = @org", remote);
                    findBranch.Parameters.AddWithValue("id", existingBranchId.Value);
                    findBranch.Parameters.AddWithValue("org", orgId);
                    if (await findBranch.ExecuteScalarAsync().ConfigureAwait(false) is not string existingName)
                        return Result.Failure("That branch no longer exists — please pick again.");
                    branchId = existingBranchId.Value;
                    branchName = existingName;
                }
                else
                {
                    branchName = newBranchName.Trim();
                    branchId = await FindOrCreateBranchAsync(remote, orgId, branchName).ConfigureAwait(false);
                }

                AdoptOrganization(orgId, orgName, joinCode, branchId, branchName);
                return Result.Success($"Logged in to \"{orgName}\" as {branchName}.");
            }
            catch (Exception ex) when (RemoteConnection.IsConnectivityException(ex))
            {
                Log($"join organization failed: {ex.Message}");
                return Result.Failure("Couldn't reach the song library. Check your network connection and try again.");
            }
        }

        /// <summary>
        /// Registers this install's branch row the first time a sync reaches the remote database (the setup
        /// wizard already does this itself; this covers installs that adopted a default org locally while offline).
        /// </summary>
        public static async Task EnsureBranchRegisteredAsync(NpgsqlConnection remote)
        {
            if (BranchId != null) return;
            var orgId = OrganizationId;
            if (orgId == null) return;

            var branchName = BranchName;
            if (string.IsNullOrWhiteSpace(branchName)) branchName = Environment.MachineName;

            var branchId = await FindOrCreateBranchAsync(remote, orgId.Value, branchName).ConfigureAwait(false);
            SettingsRepository.SetValue(BranchIdKey, branchId.ToString());
            SettingsRepository.SetValue(BranchNameKey, branchName);
        }

        // ── Schema ───────────────────────────────────────────────────────────

        /// <summary>
        /// Creates the organizations/branches tables and seeds the default organization (<see cref="DefaultOrganizationId"/>)
        /// with its first branch, so a fresh database already has somewhere for pre-multitenancy installs to land.
        /// Idempotent — safe to call on every sync.
        /// </summary>
        public static async Task EnsureSchemaAsync(NpgsqlConnection remote)
        {
            const string sql = """
                CREATE TABLE IF NOT EXISTS organizations (
                    id         uuid        PRIMARY KEY DEFAULT gen_random_uuid(),
                    name       text        NOT NULL,
                    join_code  text        NOT NULL UNIQUE,
                    created_at timestamptz NOT NULL DEFAULT now()
                );
                CREATE TABLE IF NOT EXISTS branches (
                    id              uuid        PRIMARY KEY DEFAULT gen_random_uuid(),
                    organization_id uuid        NOT NULL REFERENCES organizations(id) ON DELETE CASCADE,
                    name            text        NOT NULL,
                    created_at      timestamptz NOT NULL DEFAULT now()
                );
                CREATE INDEX IF NOT EXISTS branches_org_idx ON branches (organization_id);
                """;
            await using (var cmd = new NpgsqlCommand(sql, remote))
                await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);

            await using (var seedOrg = new NpgsqlCommand("""
                INSERT INTO organizations (id, name, join_code) VALUES (@id, @name, @code)
                ON CONFLICT (id) DO NOTHING
                """, remote))
            {
                seedOrg.Parameters.AddWithValue("id", DefaultOrganizationId);
                seedOrg.Parameters.AddWithValue("name", DefaultOrganizationName);
                seedOrg.Parameters.AddWithValue("code", DefaultOrganizationJoinCode);
                await seedOrg.ExecuteNonQueryAsync().ConfigureAwait(false);
            }

            await FindOrCreateBranchAsync(remote, DefaultOrganizationId, DefaultBranchName).ConfigureAwait(false);
        }

        private static async Task<Guid> FindOrCreateBranchAsync(NpgsqlConnection remote, Guid organizationId, string branchName)
        {
            await using (var find = new NpgsqlCommand(
                "SELECT id FROM branches WHERE organization_id = @org AND name = @name LIMIT 1", remote))
            {
                find.Parameters.AddWithValue("org", organizationId);
                find.Parameters.AddWithValue("name", branchName);
                if (await find.ExecuteScalarAsync().ConfigureAwait(false) is Guid existing) return existing;
            }

            await using var ins = new NpgsqlCommand("""
                INSERT INTO branches (organization_id, name) VALUES (@org, @name) RETURNING id
                """, remote);
            ins.Parameters.AddWithValue("org", organizationId);
            ins.Parameters.AddWithValue("name", branchName);
            return (Guid)(await ins.ExecuteScalarAsync().ConfigureAwait(false))!;
        }

        // ── Helpers ───────────────────────────────────────────────────────────

        private static void AdoptOrganization(Guid orgId, string orgName, string joinCode, Guid branchId, string branchName)
        {
            var previous = OrganizationId;

            SettingsRepository.SetValue(OrgIdKey, orgId.ToString());
            SettingsRepository.SetValue(OrgNameKey, orgName);
            SettingsRepository.SetValue(OrgCodeKey, joinCode);
            SettingsRepository.SetValue(BranchIdKey, branchId.ToString());
            SettingsRepository.SetValue(BranchNameKey, branchName);

            if (previous != null && previous != orgId)
            {
                // Switching organizations: songs synced under the old one must be re-pushed (as new
                // rows) under the new one — never updated in place, or they'd leak across tenants.
                using var local = DatabaseService.OpenConnection();
                using var cmd = local.CreateCommand();
                // NULL, not '': see the identical note in LeaveOrganization().
                cmd.CommandText = "UPDATE Songs SET Status = 'new', RemoteId = NULL WHERE Status = 'synced'";
                cmd.ExecuteNonQuery();
            }

            SongSyncService.RequestSync();
        }

        private const string JoinCodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // no 0/O or 1/I
        private static string GenerateJoinCode()
        {
            var chars = new char[8];
            for (int i = 0; i < chars.Length; i++)
                chars[i] = JoinCodeAlphabet[Random.Shared.Next(JoinCodeAlphabet.Length)];
            return new string(chars);
        }

        private static void Log(string message) => System.Diagnostics.Debug.WriteLine($"[Tenant] {message}");
    }
}
