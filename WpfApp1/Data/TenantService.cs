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

        /// <summary>Set once <see cref="AdoptDefaultOrganizationIfUpgrading"/> has made its one-time decision,
        /// so it never re-evaluates on a later startup — in particular not after a deliberate logout, which
        /// also leaves <see cref="IsConfigured"/> false and must not be mistaken for a pre-multitenancy install.</summary>
        private const string UpgradeResolvedKey = "TenantUpgradeResolved";

        /// <summary>
        /// Fixed id for the organization every pre-multitenancy install is folded into, so upgrading
        /// doesn't force existing branches to re-register before they see their songs again.
        /// </summary>
        public static readonly Guid DefaultOrganizationId = Guid.Parse("00000000-0000-0000-0000-000000000001");
        private const string DefaultOrganizationName = "RATC";
        private const string DefaultOrganizationJoinCode = "RATC";
        private const string DefaultBranchName = "TGC Rongai";
        private const string DefaultBranchAccessKey = "TGCR";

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
            // Decided at most once per install, ever. Recording that immediately — before deciding
            // anything — means an install that is already configured the first time this runs (i.e.
            // nearly everyone, from the next startup after this check shipped) is marked resolved
            // before it could ever log out and re-expose the gap below. Without this, every startup
            // with no organization configured (which a deliberate logout also produces) re-ran the
            // hadSyncedSongs heuristic and could silently re-adopt the hardcoded default organization/
            // branch even though the user had explicitly logged out.
            if (SettingsRepository.GetValue(UpgradeResolvedKey) == "1") return;
            SettingsRepository.SetValue(UpgradeResolvedKey, "1");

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

        /// <summary>
        /// Creates a brand-new organization and logs this install in as its main organization (no
        /// branch) — branches are created afterwards from that main-organization login.
        /// </summary>
        public static async Task<Result> CreateOrganizationAsync(string organizationName)
        {
            organizationName = organizationName.Trim();
            if (organizationName.Length == 0) return Result.Failure("Organization name is required.");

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

                AdoptOrganization(orgId, organizationName, code, null, null);

                return Result.Success(
                    $"Organization \"{organizationName}\" created. You're logged in as its main organization — " +
                    $"create branches for it from the Account settings, and share the join code {code} so they can log in.");
            }
            catch (Exception ex) when (RemoteConnection.IsConnectivityException(ex))
            {
                Log($"create organization failed: {ex.Message}");
                return Result.Failure("Couldn't reach the song library. Check your network connection and try again.");
            }
        }

        /// <summary>One organization, as shown in the "log in to" picker — orgs are just browsed by name,
        /// not looked up by code; the code is only checked when actually logging in.</summary>
        public readonly record struct OrganizationInfo(Guid Id, string Name);

        /// <summary>One branch of an organization, as shown in the "log in as" picker.</summary>
        public readonly record struct BranchInfo(Guid Id, string Name);

        /// <summary>Lists every organization, so the person logging in picks one by name instead of typing a code to find it.</summary>
        public static async Task<(Result Result, List<OrganizationInfo> Organizations)> ListOrganizationsAsync()
        {
            var connectionString = RemoteConnection.Resolve();
            if (connectionString == null) return (Result.Failure("No remote song library is configured for this build."), new());

            try
            {
                await using var remote = new NpgsqlConnection(connectionString);
                await remote.OpenAsync().ConfigureAwait(false);
                await EnsureSchemaAsync(remote).ConfigureAwait(false);

                var orgs = new List<OrganizationInfo>();
                await using var list = new NpgsqlCommand("SELECT id, name FROM organizations ORDER BY name", remote);
                await using var r = await list.ExecuteReaderAsync().ConfigureAwait(false);
                while (await r.ReadAsync().ConfigureAwait(false))
                    orgs.Add(new OrganizationInfo(r.GetGuid(0), r.GetString(1)));

                return (Result.Success(""), orgs);
            }
            catch (Exception ex) when (RemoteConnection.IsConnectivityException(ex))
            {
                Log($"list organizations failed: {ex.Message}");
                return (Result.Failure("Couldn't reach the song library. Check your network connection and try again."), new());
            }
        }

        /// <summary>Lists an organization's existing branches, so the person logging in picks one by name
        /// (or logs in as the main organization) before the code is checked.</summary>
        public static async Task<(Result Result, List<BranchInfo> Branches)> ListBranchesAsync(Guid organizationId)
        {
            var connectionString = RemoteConnection.Resolve();
            if (connectionString == null) return (Result.Failure("No remote song library is configured for this build."), new());

            try
            {
                await using var remote = new NpgsqlConnection(connectionString);
                await remote.OpenAsync().ConfigureAwait(false);

                var branches = new List<BranchInfo>();
                await using var list = new NpgsqlCommand(
                    "SELECT id, name FROM branches WHERE organization_id = @org ORDER BY name", remote);
                list.Parameters.AddWithValue("org", organizationId);
                await using var r = await list.ExecuteReaderAsync().ConfigureAwait(false);
                while (await r.ReadAsync().ConfigureAwait(false))
                    branches.Add(new BranchInfo(r.GetGuid(0), r.GetString(1)));

                return (Result.Success(""), branches);
            }
            catch (Exception ex) when (RemoteConnection.IsConnectivityException(ex))
            {
                Log($"list branches failed: {ex.Message}");
                return (Result.Failure("Couldn't reach the song library. Check your network connection and try again."), new());
            }
        }

        /// <summary>
        /// Logs in to an organization already picked from <see cref="ListOrganizationsAsync"/> — the
        /// organization's code is the only thing checked here, never used to find it. Either logs in as
        /// one of its existing branches (<paramref name="existingBranchId"/>, verified against
        /// <paramref name="branchKey"/> when that branch has one set), or, when <paramref name="existingBranchId"/>
        /// is null, logs in as the organization's main organization (no branch) — the only login that can
        /// later create new branches for it (see <see cref="CreateBranchAsync"/>).
        /// </summary>
        public static async Task<Result> JoinOrganizationAsync(Guid organizationId, string enteredCode, Guid? existingBranchId, string branchKey = "")
        {
            enteredCode = enteredCode.Trim().ToUpperInvariant();
            branchKey = branchKey.Trim();
            if (enteredCode.Length == 0) return Result.Failure("Organization code is required.");

            var connectionString = RemoteConnection.Resolve();
            if (connectionString == null) return Result.Failure("No remote song library is configured for this build.");

            try
            {
                await using var remote = new NpgsqlConnection(connectionString);
                await remote.OpenAsync().ConfigureAwait(false);
                await EnsureSchemaAsync(remote).ConfigureAwait(false);

                string orgName; string storedCode;
                await using (var find = new NpgsqlCommand("SELECT name, join_code FROM organizations WHERE id = @id", remote))
                {
                    find.Parameters.AddWithValue("id", organizationId);
                    await using var r = await find.ExecuteReaderAsync().ConfigureAwait(false);
                    if (!await r.ReadAsync().ConfigureAwait(false))
                        return Result.Failure("That organization no longer exists — please pick again.");
                    orgName = r.GetString(0);
                    storedCode = r.GetString(1);
                }
                if (!string.Equals(storedCode, enteredCode, StringComparison.Ordinal))
                    return Result.Failure("Incorrect organization code.");

                if (existingBranchId == null)
                {
                    AdoptOrganization(organizationId, orgName, storedCode, null, null);
                    return Result.Success($"Logged in to \"{orgName}\" as its main organization.");
                }

                await using var findBranch = new NpgsqlCommand(
                    "SELECT name, access_key FROM branches WHERE id = @id AND organization_id = @org", remote);
                findBranch.Parameters.AddWithValue("id", existingBranchId.Value);
                findBranch.Parameters.AddWithValue("org", organizationId);
                await using var r2 = await findBranch.ExecuteReaderAsync().ConfigureAwait(false);
                if (!await r2.ReadAsync().ConfigureAwait(false))
                    return Result.Failure("That branch no longer exists — please pick again.");
                var branchName = r2.GetString(0);
                var storedKey = r2.GetString(1);
                if (storedKey.Length > 0 && !string.Equals(storedKey, branchKey, StringComparison.Ordinal))
                    return Result.Failure("Incorrect branch key.");

                AdoptOrganization(organizationId, orgName, storedCode, existingBranchId.Value, branchName);
                return Result.Success($"Logged in to \"{orgName}\" as {branchName}.");
            }
            catch (Exception ex) when (RemoteConnection.IsConnectivityException(ex))
            {
                Log($"join organization failed: {ex.Message}");
                return Result.Failure("Couldn't reach the song library. Check your network connection and try again.");
            }
        }

        /// <summary>
        /// Creates a new branch under the organization this install is currently logged in to — only
        /// available from the main-organization login (no specific branch), matching the idea that
        /// branches are administered centrally rather than by each other.
        /// </summary>
        public static async Task<Result> CreateBranchAsync(string branchName, string branchKey)
        {
            var orgId = OrganizationId;
            if (orgId == null) return Result.Failure("Not logged in to an organization.");
            if (BranchId != null) return Result.Failure("Only the main organization login can create branches.");

            branchName = branchName.Trim();
            branchKey = branchKey.Trim();
            if (branchName.Length == 0) return Result.Failure("Branch name is required.");

            var connectionString = RemoteConnection.Resolve();
            if (connectionString == null) return Result.Failure("No remote song library is configured for this build.");

            try
            {
                await using var remote = new NpgsqlConnection(connectionString);
                await remote.OpenAsync().ConfigureAwait(false);

                await using (var findExisting = new NpgsqlCommand(
                    "SELECT id FROM branches WHERE organization_id = @org AND name = @name", remote))
                {
                    findExisting.Parameters.AddWithValue("org", orgId.Value);
                    findExisting.Parameters.AddWithValue("name", branchName);
                    if (await findExisting.ExecuteScalarAsync().ConfigureAwait(false) is Guid)
                        return Result.Failure($"A branch named \"{branchName}\" already exists in this organization.");
                }

                await FindOrCreateBranchAsync(remote, orgId.Value, branchName, branchKey).ConfigureAwait(false);
                return Result.Success($"Branch \"{branchName}\" created.");
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                return Result.Failure("That key is already used by another branch in this organization.");
            }
            catch (Exception ex) when (RemoteConnection.IsConnectivityException(ex))
            {
                Log($"create branch failed: {ex.Message}");
                return Result.Failure("Couldn't reach the song library. Check your network connection and try again.");
            }
        }

        /// <summary>
        /// Registers this install's branch row the first time a sync reaches the remote database — covers
        /// installs that adopted a default org/branch locally while offline (<see cref="AdoptDefaultOrganizationIfUpgrading"/>).
        /// A null <see cref="BranchId"/> with no <see cref="BranchName"/> set is a deliberate main-organization
        /// login (no branch), not a pending one, so this leaves it alone.
        /// </summary>
        public static async Task EnsureBranchRegisteredAsync(NpgsqlConnection remote)
        {
            if (BranchId != null) return;
            var orgId = OrganizationId;
            if (orgId == null) return;

            var branchName = BranchName;
            if (string.IsNullOrWhiteSpace(branchName)) return; // main-organization login — nothing to register

            var branchId = await FindOrCreateBranchAsync(remote, orgId.Value, branchName).ConfigureAwait(false);
            SettingsRepository.SetValue(BranchIdKey, branchId.ToString());
            SettingsRepository.SetValue(BranchNameKey, branchName);
        }

        // ── Editing ──────────────────────────────────────────────────────────

        /// <summary>The current branch's access key ("" means none set / open to join without one), or
        /// null when not logged in, offline, or the branch isn't registered remotely yet.</summary>
        public static async Task<string?> GetCurrentBranchKeyAsync()
        {
            var branchId = BranchId;
            if (branchId == null) return null;

            var connectionString = RemoteConnection.Resolve();
            if (connectionString == null) return null;

            try
            {
                await using var remote = new NpgsqlConnection(connectionString);
                await remote.OpenAsync().ConfigureAwait(false);
                await using var cmd = new NpgsqlCommand("SELECT access_key FROM branches WHERE id = @id", remote);
                cmd.Parameters.AddWithValue("id", branchId.Value);
                return (string?)await cmd.ExecuteScalarAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (RemoteConnection.IsConnectivityException(ex))
            {
                Log($"get branch key failed: {ex.Message}");
                return null;
            }
        }

        /// <summary>Renames the organization this install is currently logged in to.</summary>
        public static Task<Result> RenameOrganizationAsync(string newName) => UpdateOrganizationAsync(
            "UPDATE organizations SET name = @value WHERE id = @id", newName.Trim(),
            "Organization name is required.", OrgNameKey, "Organization renamed.");

        /// <summary>Changes the organization's join code (what other branches enter to find it).</summary>
        public static Task<Result> SetOrganizationJoinCodeAsync(string newCode) => UpdateOrganizationAsync(
            "UPDATE organizations SET join_code = @value WHERE id = @id", newCode.Trim().ToUpperInvariant(),
            "Join code is required.", OrgCodeKey, "Join code updated.",
            uniqueViolationMessage: "That join code is already taken by another organization.");

        /// <summary>Renames the current branch.</summary>
        public static Task<Result> RenameBranchAsync(string newName) => UpdateBranchAsync(
            "UPDATE branches SET name = @value WHERE id = @id", newName.Trim(),
            "Branch name is required.", BranchNameKey, "Branch renamed.", requireNonEmpty: true);

        /// <summary>Sets (or clears, with an empty key) the current branch's access key.</summary>
        public static Task<Result> SetBranchKeyAsync(string newKey) => UpdateBranchAsync(
            "UPDATE branches SET access_key = @value WHERE id = @id", newKey.Trim(),
            null, null, "Branch key updated.", requireNonEmpty: false,
            uniqueViolationMessage: "That key is already used by another branch in this organization.");

        private static async Task<Result> UpdateOrganizationAsync(
            string sql, string value, string? requiredMessage, string? localSettingKey, string successMessage,
            string? uniqueViolationMessage = null)
        {
            var orgId = OrganizationId;
            if (orgId == null) return Result.Failure("Not logged in to an organization.");
            if (requiredMessage != null && value.Length == 0) return Result.Failure(requiredMessage);

            var connectionString = RemoteConnection.Resolve();
            if (connectionString == null) return Result.Failure("No remote song library is configured for this build.");

            try
            {
                await using var remote = new NpgsqlConnection(connectionString);
                await remote.OpenAsync().ConfigureAwait(false);
                await using var cmd = new NpgsqlCommand(sql, remote);
                cmd.Parameters.AddWithValue("value", value);
                cmd.Parameters.AddWithValue("id", orgId.Value);
                await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);

                if (localSettingKey != null) SettingsRepository.SetValue(localSettingKey, value);
                return Result.Success(successMessage);
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                return Result.Failure(uniqueViolationMessage ?? "That value is already taken.");
            }
            catch (Exception ex) when (RemoteConnection.IsConnectivityException(ex))
            {
                Log($"update organization failed: {ex.Message}");
                return Result.Failure("Couldn't reach the song library. Check your network connection and try again.");
            }
        }

        private static async Task<Result> UpdateBranchAsync(
            string sql, string value, string? requiredMessage, string? localSettingKey, string successMessage,
            bool requireNonEmpty, string? uniqueViolationMessage = null)
        {
            var branchId = BranchId;
            if (branchId == null) return Result.Failure("Not logged in to a branch.");
            if (requireNonEmpty && requiredMessage != null && value.Length == 0) return Result.Failure(requiredMessage);

            var connectionString = RemoteConnection.Resolve();
            if (connectionString == null) return Result.Failure("No remote song library is configured for this build.");

            try
            {
                await using var remote = new NpgsqlConnection(connectionString);
                await remote.OpenAsync().ConfigureAwait(false);
                await using var cmd = new NpgsqlCommand(sql, remote);
                cmd.Parameters.AddWithValue("value", value);
                cmd.Parameters.AddWithValue("id", branchId.Value);
                await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);

                if (localSettingKey != null) SettingsRepository.SetValue(localSettingKey, value);
                return Result.Success(successMessage);
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                return Result.Failure(uniqueViolationMessage ?? "That value is already taken.");
            }
            catch (Exception ex) when (RemoteConnection.IsConnectivityException(ex))
            {
                Log($"update branch failed: {ex.Message}");
                return Result.Failure("Couldn't reach the song library. Check your network connection and try again.");
            }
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

                -- access_key: a second, branch-specific secret. Empty means "no key required" — only a
                -- non-empty key is enforced (and must then be unique within the organization) so existing
                -- branches set up before this existed don't suddenly lock anyone out.
                ALTER TABLE branches ADD COLUMN IF NOT EXISTS access_key text NOT NULL DEFAULT '';
                CREATE UNIQUE INDEX IF NOT EXISTS branches_org_key_idx
                    ON branches (organization_id, access_key) WHERE access_key <> '';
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

            // Migrate the default org's join code from the original seed value ("RATC-MAIN") to "RATC".
            try
            {
                await using var migrateCode = new NpgsqlCommand(
                    "UPDATE organizations SET join_code = @code WHERE id = @id AND join_code <> @code", remote);
                migrateCode.Parameters.AddWithValue("id", DefaultOrganizationId);
                migrateCode.Parameters.AddWithValue("code", DefaultOrganizationJoinCode);
                await migrateCode.ExecuteNonQueryAsync().ConfigureAwait(false);
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                Log($"could not migrate default org join code (already taken): {ex.Message}");
            }

            var defaultBranchId = await FindOrCreateBranchAsync(remote, DefaultOrganizationId, DefaultBranchName).ConfigureAwait(false);
            try
            {
                await using var seedKey = new NpgsqlCommand(
                    "UPDATE branches SET access_key = @key WHERE id = @id AND access_key = ''", remote);
                seedKey.Parameters.AddWithValue("id", defaultBranchId);
                seedKey.Parameters.AddWithValue("key", DefaultBranchAccessKey);
                await seedKey.ExecuteNonQueryAsync().ConfigureAwait(false);
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                Log($"could not seed default branch key (already taken): {ex.Message}");
            }
        }

        private static async Task<Guid> FindOrCreateBranchAsync(NpgsqlConnection remote, Guid organizationId, string branchName, string accessKey = "")
        {
            await using (var find = new NpgsqlCommand(
                "SELECT id FROM branches WHERE organization_id = @org AND name = @name LIMIT 1", remote))
            {
                find.Parameters.AddWithValue("org", organizationId);
                find.Parameters.AddWithValue("name", branchName);
                if (await find.ExecuteScalarAsync().ConfigureAwait(false) is Guid existing) return existing;
            }

            await using var ins = new NpgsqlCommand("""
                INSERT INTO branches (organization_id, name, access_key) VALUES (@org, @name, @key) RETURNING id
                """, remote);
            ins.Parameters.AddWithValue("org", organizationId);
            ins.Parameters.AddWithValue("name", branchName);
            ins.Parameters.AddWithValue("key", accessKey.Trim());
            return (Guid)(await ins.ExecuteScalarAsync().ConfigureAwait(false))!;
        }

        // ── Helpers ───────────────────────────────────────────────────────────

        /// <summary>Adopts an organization locally — <paramref name="branchId"/>/<paramref name="branchName"/>
        /// null means logging in as the main organization (no branch).</summary>
        private static void AdoptOrganization(Guid orgId, string orgName, string joinCode, Guid? branchId, string? branchName)
        {
            var previous = OrganizationId;

            SettingsRepository.SetValue(OrgIdKey, orgId.ToString());
            SettingsRepository.SetValue(OrgNameKey, orgName);
            SettingsRepository.SetValue(OrgCodeKey, joinCode);
            SettingsRepository.SetValue(BranchIdKey, branchId?.ToString() ?? "");
            SettingsRepository.SetValue(BranchNameKey, branchName ?? "");

            if (previous != orgId)
            {
                // Switching organizations — including logging into one after being logged out, where
                // leftover synced rows can survive a race with an in-flight sync — songs synced under
                // the old one must be re-pushed (as new rows) under the new one — never updated in
                // place, or they'd leak across tenants.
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
