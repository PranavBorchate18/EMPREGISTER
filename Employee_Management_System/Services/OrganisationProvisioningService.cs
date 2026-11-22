using System.Collections.Specialized;
using System.Text.RegularExpressions;
using Employee_Management_System.Data;
using Employee_Management_System.Models;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.SqlServer.Management.Common;
using Microsoft.SqlServer.Management.Smo;

namespace Employee_Management_System.Services
{
    public sealed class OrganisationProvisioningOptions
    {
        public string MasterOrganisationCode { get; set; } = "ABC001";
        public string[] AllowedAuthorities { get; set; } = new[] { "ADMIN" };
        public string[] MasterTables { get; set; } = Array.Empty<string>();
        public int CommandTimeoutSeconds { get; set; } = 600;
    }

    public sealed class ProvisioningResult
    {
        public bool Success { get; set; }
        public string Message { get; set; } = "";
        public List<string> Log { get; } = new();
    }

    public sealed class OrganisationProvisioningService
    {
        private static readonly SemaphoreSlim Gate = new(1, 1);

        private static readonly Regex SafeObjectName =
            new("^[A-Za-z0-9_]+$", RegexOptions.Compiled);

        private static readonly Regex SafeCollation =
            new("^[A-Za-z0-9_]+$", RegexOptions.Compiled);

        private readonly OrganisationDbContext _organisations;
        private readonly IConfiguration _configuration;
        private readonly ILogger<OrganisationProvisioningService> _logger;

        public OrganisationProvisioningOptions Options { get; }

        public OrganisationProvisioningService(
            OrganisationDbContext organisations,
            IConfiguration configuration,
            ILogger<OrganisationProvisioningService> logger)
        {
            _organisations = organisations;
            _configuration = configuration;
            _logger = logger;

            Options = configuration
                .GetSection("OrganisationProvisioning")
                .Get<OrganisationProvisioningOptions>()
                ?? new OrganisationProvisioningOptions();
        }

        public async Task<ProvisioningResult> CreateOrganisationAsync(
            string? code,
            string? name,
            string? address = null,
            string? contactPerson = null,
            string? contactNo = null,
            CancellationToken ct = default,
            string? appLoginPrefix = null,
            string? emailId = null,
            string? image = null,
            bool skipRegistration = false,
            Action<string>? progress = null)
        {
            var result = new ProvisioningResult();

            name = (name ?? "").Trim();
            address = (address ?? "").Trim();
            contactPerson = (contactPerson ?? "").Trim();
            contactNo = (contactNo ?? "").Trim();
            appLoginPrefix = (appLoginPrefix ?? "").Trim();
            emailId = (emailId ?? "").Trim();
            image = string.IsNullOrWhiteSpace(image) ? null : image.Trim();

            code = OrganisationDatabaseHelper.NormalizeCode(code);

            if (!OrganisationDatabaseHelper.IsValidCode(code))
                return Fail(result,
                    "Organisation Code must be 1-20 letters/digits (no spaces or symbols).");

            if (name.Length == 0 || name.Length > 200)
                return Fail(result,
                    "Organisation Name is required (maximum 200 characters).");

            if (appLoginPrefix.Length > 50 ||
                (appLoginPrefix.Length > 0 &&
                 !Regex.IsMatch(appLoginPrefix, @"^[A-Za-z0-9_-]+$")))
            {
                return Fail(result,
                    "App Login Prefix must contain only letters, numbers, underscore or hyphen (maximum 50 characters).");
            }

            if (emailId.Length > 150)
                return Fail(result, "Email ID cannot exceed 150 characters.");

            if (!string.IsNullOrWhiteSpace(emailId) &&
                !Regex.IsMatch(emailId, @"^[^\s@]+@[^\s@]+\.[^\s@]+$"))
            {
                return Fail(result, "Please enter a valid Email ID.");
            }

            if (!await Gate.WaitAsync(0, ct))
            {
                return Fail(result,
                    "Another organisation is currently being created. Please try again shortly.");
            }

            string step = "starting";
            string? createdDatabase = null;

            try
            {
                string baseCs =
                    _configuration.GetConnectionString("DefaultConnection") ?? "";

                if (string.IsNullOrWhiteSpace(baseCs))
                    throw new InvalidOperationException(
                        "DefaultConnection is missing in appsettings.json.");

                string sourceDb = OrganisationDatabaseHelper.MasterDatabaseName;
                string targetDb = OrganisationDatabaseHelper.GenerateDatabaseName(code);

                string masterCs =
                    OrganisationDatabaseHelper.BuildConnectionString(baseCs, "master");

                string sourceCs =
                    OrganisationDatabaseHelper.BuildConnectionString(baseCs, sourceDb);

                string targetCs =
                    OrganisationDatabaseHelper.BuildConnectionString(baseCs, targetDb);

                // 1. Validate organisation code
                step = "validating the organisation code";
                progress?.Invoke(step);

                // When skipRegistration is true the OrganisationMaster row
                // was already inserted by the caller, so it must exist.
                bool codeExists = await _organisations.OrganisationMasters
                    .AsNoTracking()
                    .AnyAsync(x => x.Code == code, ct);

                if (!skipRegistration && codeExists)
                {
                    return Fail(result,
                        $"Organisation Code {code} already exists.");
                }

                // 2. Create database
                step = "creating the database";
                progress?.Invoke(step);

                await using (var conn = new SqlConnection(masterCs))
                {
                    await conn.OpenAsync(ct);

                    if (!await DatabaseExistsAsync(conn, sourceDb, ct))
                    {
                        return Fail(result,
                            $"The template database {sourceDb} was not found on the server.");
                    }

                    if (await DatabaseExistsAsync(conn, targetDb, ct))
                    {
                        return Fail(result,
                            $"Database {targetDb} already exists. It was left untouched and no organisation was created.");
                    }

                    string collation =
                        await GetCollationAsync(conn, sourceDb, ct);

                    string sql =
                        "CREATE DATABASE " +
                        OrganisationDatabaseHelper.QuoteName(targetDb) +
                        (collation.Length > 0
                            ? " COLLATE " + collation
                            : "");

                    await ExecuteAsync(conn, sql, ct);

                    createdDatabase = targetDb;
                    result.Log.Add($"Database {targetDb} created.");
                    _logger.LogInformation(
                        "Organisation database {Database} created.", targetDb);
                }

                // 3. Copy database structure
                step = "copying the table structure";
                progress?.Invoke(step);

                _logger.LogInformation(
                    "Starting structure copy from {Source} to {Target}.",
                    sourceDb, targetDb);

                var deferred = await Task.Run(
                    () => CopyStructure(
                        sourceCs, targetCs, sourceDb, result.Log), ct);

                // 4. Copy master data
                step = "copying master data";
                progress?.Invoke(step);

                await CopyMasterDataAsync(
                    targetCs, sourceDb, result.Log, ct);

                // 5. Create foreign keys, views, procedures and triggers
                step = "creating foreign keys, stored procedures and triggers";
                progress?.Invoke(step);

                await Task.Run(
                    () => ApplyDeferredObjects(
                        targetCs, deferred, result.Log), ct);

                // 6. Verify database structure
                step = "verifying the new database";
                progress?.Invoke(step);

                await VerifyAsync(
                    targetCs, sourceDb, targetDb, result.Log, ct);

                // 7. Register organisation only after successful verification
                step = "registering the organisation";
                progress?.Invoke(step);

                if (!skipRegistration)
                {
                    _organisations.OrganisationMasters.Add(
                        new OrganisationMaster
                        {
                            Code = code,
                            OrganisationName = name,
                            DatabaseName = targetDb,
                            Address = address,
                            ContactPerson = contactPerson,
                            ContactNo = contactNo,
                            AppLoginPrefix =
                                string.IsNullOrWhiteSpace(appLoginPrefix)
                                    ? null
                                    : appLoginPrefix,
                            EmailId =
                                string.IsNullOrWhiteSpace(emailId)
                                    ? null
                                    : emailId,
                            Image = image
                        });

                    await _organisations.SaveChangesAsync(ct);
                }

                result.Log.Add(
                    $"Organisation {code} - {name} registered.");

                result.Success = true;
                result.Message =
                    $"Organisation \"{name}\" (Code {code}) was created with database {targetDb}.";

                _logger.LogInformation(
                    "Organisation {Code} successfully created with database {Database}.",
                    code, targetDb);

                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Organisation creation failed for Code {Code} while {Step}.",
                    code, step);

                result.Success = false;
                result.Message =
                    $"The organisation could not be created while {step}. Error: {ex.GetBaseException().Message}";

                result.Log.Add(
                    $"ERROR during {step}: {ex.GetBaseException().Message}");

                // Preserve the partially created database for diagnosis.
                // Do not automatically delete it.
                if (createdDatabase != null)
                {
                    result.Log.Add(
                        $"Database {createdDatabase} was preserved for investigation. It has not been registered as an organisation.");
                }

                foreach (var entry in _organisations.ChangeTracker
                    .Entries().ToList())
                {
                    entry.State = EntityState.Detached;
                }

                return result;
            }
            finally
            {
                Gate.Release();
            }
        }

        // ============================================================
        // STRUCTURE COPY
        // ============================================================

        private sealed class DeferredScripts
        {
            public List<(string Name, StringCollection Sql)> ForeignKeys
            { get; } = new();

            public List<(string Name, StringCollection Sql)> Programmability
            { get; } = new();

            public List<(string Name, StringCollection Sql)> Triggers
            { get; } = new();
        }

        private DeferredScripts CopyStructure(
            string sourceCs,
            string targetCs,
            string sourceDb,
            List<string> log)
        {
            var deferred = new DeferredScripts();

            _logger.LogInformation(
                "Connecting to source database {SourceDatabase} using SMO.",
                sourceDb);

            using var sourceConnection = new SqlConnection(sourceCs);

            // FIX:
            // ConnectTimeout cannot be changed after the SqlConnection
            // connection string has been assigned.
            //
            // Therefore, do not set ConnectTimeout here.
            var serverConnection =
                new ServerConnection(sourceConnection);

            serverConnection.StatementTimeout =
                Options.CommandTimeoutSeconds;

            var server = new Server(serverConnection);

            Database db = server.Databases[sourceDb]
                ?? throw new InvalidOperationException(
                    $"Template database {sourceDb} not found.");

            using var target = new SqlConnection(targetCs);
            target.Open();

            ScriptingOptions Base() => new ScriptingOptions
            {
                SchemaQualify = true,
                IncludeIfNotExists = false,
                ScriptDrops = false,
                ScriptBatchTerminator = false,
                NoFileGroup = true,
                WithDependencies = false,
                Permissions = false
            };

            // 1. Schemas
            foreach (Schema schema in db.Schemas)
            {
                if (schema.IsSystemObject || schema.Name == "dbo")
                    continue;

                RunAll(
                    target,
                    schema.Script(Base()),
                    log,
                    "schema " + schema.Name);
            }

            // 2. User-defined data types
            foreach (UserDefinedDataType t in db.UserDefinedDataTypes)
            {
                RunAll(
                    target,
                    t.Script(Base()),
                    log,
                    "type " + t.Name);
            }

            // 3. User-defined table types
            foreach (UserDefinedTableType t in db.UserDefinedTableTypes)
            {
                RunAll(
                    target,
                    t.Script(Base()),
                    log,
                    "table type " + t.Name);
            }

            // 4. Tables
            ScriptingOptions tableOptions = Base();

            tableOptions.DriPrimaryKey = true;
            tableOptions.DriUniqueKeys = true;
            tableOptions.DriDefaults = true;
            tableOptions.DriChecks = true;
            tableOptions.DriClustered = true;
            tableOptions.DriNonClustered = true;
            tableOptions.Indexes = true;
            tableOptions.ClusteredIndexes = true;
            tableOptions.NonClusteredIndexes = true;
            tableOptions.XmlIndexes = true;
            tableOptions.ExtendedProperties = true;
            tableOptions.DriForeignKeys = false;
            tableOptions.Triggers = false;

            int tableCount = 0;

            foreach (Table table in db.Tables)
            {
                if (table.IsSystemObject ||
                    table.Name.Equals(
                        "sysdiagrams",
                        StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string tableName = table.Name;

                _logger.LogInformation(
                    "Creating table {TableName}.", tableName);

                log.Add($"Creating table: {tableName}");

                RunAll(
                    target,
                    table.Script(tableOptions),
                    log,
                    "table " + tableName);

                tableCount++;

                // Foreign keys are created after data copying.
                ScriptingOptions fkOptions = Base();
                fkOptions.DriForeignKeys = true;

                foreach (ForeignKey fk in table.ForeignKeys)
                {
                    deferred.ForeignKeys.Add(
                        ($"{table.Name}.{fk.Name}",
                         fk.Script(fkOptions)));
                }

                // Triggers are created after data copying.
                ScriptingOptions trOptions = Base();

                foreach (Trigger tr in table.Triggers)
                {
                    if (tr.IsSystemObject)
                        continue;

                    try
                    {
                        deferred.Triggers.Add(
                            ($"{table.Name}.{tr.Name}",
                             tr.Script(trOptions)));
                    }
                    catch (Exception ex)
                    {
                        log.Add(
                            $"WARNING: trigger {tr.Name} could not be scripted: {ex.GetBaseException().Message}");
                    }
                }
            }

            log.Add($"{tableCount} table(s) created.");

            // 5. Views, functions and stored procedures
            ScriptingOptions codeOptions = Base();
            codeOptions.ExtendedProperties = false;

            foreach (View v in db.Views)
            {
                if (v.IsSystemObject)
                    continue;

                TryScript(
                    deferred,
                    v.Name,
                    () => v.Script(codeOptions),
                    log);
            }

            foreach (UserDefinedFunction f in db.UserDefinedFunctions)
            {
                if (f.IsSystemObject)
                    continue;

                TryScript(
                    deferred,
                    f.Name,
                    () => f.Script(codeOptions),
                    log);
            }

            foreach (StoredProcedure p in db.StoredProcedures)
            {
                if (p.IsSystemObject)
                    continue;

                TryScript(
                    deferred,
                    p.Name,
                    () => p.Script(codeOptions),
                    log);
            }

            log.Add(
                $"Structure scripting completed. {tableCount} tables found.");

            return deferred;
        }

        private static void TryScript(
            DeferredScripts deferred,
            string name,
            Func<StringCollection> script,
            List<string> log)
        {
            try
            {
                deferred.Programmability.Add((name, script()));
            }
            catch (Exception ex)
            {
                log.Add(
                    $"WARNING: {name} could not be scripted: {ex.GetBaseException().Message}");
            }
        }

        private void ApplyDeferredObjects(
            string targetCs,
            DeferredScripts deferred,
            List<string> log)
        {
            using var target = new SqlConnection(targetCs);
            target.Open();

            // Foreign keys
            foreach (var fk in deferred.ForeignKeys)
            {
                RunAll(
                    target,
                    fk.Sql,
                    log,
                    "foreign key " + fk.Name);
            }

            log.Add(
                $"{deferred.ForeignKeys.Count} foreign key(s) created.");

            // Views, functions and procedures
            var pending =
                new List<(string Name, StringCollection Sql)>(
                    deferred.Programmability);

            Exception? lastError = null;

            for (int pass = 0; pass < 10 && pending.Count > 0; pass++)
            {
                var failed =
                    new List<(string Name, StringCollection Sql)>();

                foreach (var item in pending)
                {
                    try
                    {
                        RunAll(
                            target,
                            item.Sql,
                            log,
                            item.Name);
                    }
                    catch (Exception ex)
                    {
                        lastError = ex;
                        failed.Add(item);
                    }
                }

                if (failed.Count == pending.Count)
                    break;

                pending = failed;
            }

            if (pending.Count > 0)
            {
                _logger.LogError(
                    lastError,
                    "Objects that could not be created: {Names}",
                    string.Join(
                        ", ",
                        pending.Select(p => p.Name)));

                throw new InvalidOperationException(
                    "Could not create: " +
                    string.Join(
                        ", ",
                        pending.Select(p => p.Name)),
                    lastError);
            }

            log.Add(
                $"{deferred.Programmability.Count} view/function/procedure object(s) created.");

            // Triggers last
            foreach (var tr in deferred.Triggers)
            {
                RunAll(
                    target,
                    tr.Sql,
                    log,
                    "trigger " + tr.Name);
            }

            log.Add(
                $"{deferred.Triggers.Count} trigger(s) created.");
        }

        private void RunAll(
            SqlConnection connection,
            StringCollection batches,
            List<string>? log,
            string what)
        {
            int batchNumber = 0;

            foreach (string? batch in batches)
            {
                if (string.IsNullOrWhiteSpace(batch))
                    continue;

                batchNumber++;

                try
                {
                    using var cmd = connection.CreateCommand();

                    cmd.CommandText = batch;
                    cmd.CommandTimeout =
                        Options.CommandTimeoutSeconds;

                    cmd.ExecuteNonQuery();
                }
                catch (Exception ex)
                {
                    _logger.LogError(
                        ex,
                        "Failed creating {ObjectName}, batch {BatchNumber}.",
                        what,
                        batchNumber);

                    log?.Add(
                        $"ERROR creating {what}, batch {batchNumber}: {ex.GetBaseException().Message}");

                    throw new InvalidOperationException(
                        $"Failed creating {what}, batch {batchNumber}: {ex.GetBaseException().Message}",
                        ex);
                }
            }
        }

        // ============================================================
        // MASTER DATA COPY
        // ============================================================

        private async Task CopyMasterDataAsync(
            string targetCs,
            string sourceDb,
            List<string> log,
            CancellationToken ct)
        {
            await using var conn = new SqlConnection(targetCs);
            await conn.OpenAsync(ct);

            string src =
                OrganisationDatabaseHelper.QuoteName(sourceDb);

            foreach (string raw in Options.MasterTables)
            {
                string table = (raw ?? "").Trim();

                if (!SafeObjectName.IsMatch(table))
                {
                    log.Add(
                        $"WARNING: master table name '{table}' is not valid and was skipped.");
                    continue;
                }

                string quoted =
                    OrganisationDatabaseHelper.QuoteName(table);

                string targetObject = "[dbo]." + quoted;
                string sourceObject =
                    src + ".[dbo]." + quoted;

                var columns =
                    new List<(string Name, bool Identity)>();

                await using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandTimeout =
                        Options.CommandTimeoutSeconds;

                    cmd.CommandText = $@"
SELECT c.name, c.is_identity
FROM sys.columns c
WHERE c.object_id = OBJECT_ID(@Target)
  AND c.is_computed = 0
  AND c.system_type_id <> 189
  AND EXISTS
  (
      SELECT 1
      FROM {src}.sys.columns s
      WHERE s.object_id = OBJECT_ID(@Source)
        AND s.name = c.name
  )
ORDER BY c.column_id;";

                    cmd.Parameters.AddWithValue(
                        "@Target", targetObject);

                    cmd.Parameters.AddWithValue(
                        "@Source", sourceObject);

                    await using var reader =
                        await cmd.ExecuteReaderAsync(ct);

                    while (await reader.ReadAsync(ct))
                    {
                        columns.Add(
                            (reader.GetString(0),
                             reader.GetBoolean(1)));
                    }
                }

                if (columns.Count == 0)
                {
                    log.Add(
                        $"Master table {table}: not found in both databases, skipped.");
                    continue;
                }

                string columnList = string.Join(
                    ", ",
                    columns.Select(c =>
                        OrganisationDatabaseHelper.QuoteName(c.Name)));

                bool hasIdentity =
                    columns.Any(c => c.Identity);

                string sql =
                    (hasIdentity
                        ? $"SET IDENTITY_INSERT {targetObject} ON;\n"
                        : "") +
                    $"INSERT INTO {targetObject} ({columnList})\n" +
                    $"SELECT {columnList} FROM {sourceObject};\n" +
                    "SELECT @@ROWCOUNT;\n" +
                    (hasIdentity
                        ? $"SET IDENTITY_INSERT {targetObject} OFF;"
                        : "");

                await using var insert = conn.CreateCommand();

                insert.CommandTimeout =
                    Options.CommandTimeoutSeconds;

                insert.CommandText = sql;

                object? rows =
                    await insert.ExecuteScalarAsync(ct);

                log.Add(
                    $"Master table {table}: {rows} row(s) copied.");
            }
        }

        // ============================================================
        // VERIFY
        // ============================================================

        private async Task VerifyAsync(
            string targetCs,
            string sourceDb,
            string targetDb,
            List<string> log,
            CancellationToken ct)
        {
            await using var conn = new SqlConnection(targetCs);
            await conn.OpenAsync(ct);

            string src =
                OrganisationDatabaseHelper.QuoteName(sourceDb);

            async Task<(int Source, int Target)> Compare(
                string catalogView,
                string extraFilter)
            {
                await using var cmd = conn.CreateCommand();

                cmd.CommandText = $@"
SELECT
(
    SELECT COUNT(*)
    FROM {src}.sys.{catalogView}
    WHERE is_ms_shipped = 0 {extraFilter}
),
(
    SELECT COUNT(*)
    FROM sys.{catalogView}
    WHERE is_ms_shipped = 0 {extraFilter}
);";

                await using var r =
                    await cmd.ExecuteReaderAsync(ct);

                await r.ReadAsync(ct);

                return (
                    r.GetInt32(0),
                    r.GetInt32(1));
            }

            var tables =
                await Compare("tables", "AND name <> 'sysdiagrams'");

            var views =
                await Compare("views", "");

            var procs =
                await Compare("procedures", "");

            if (tables.Target != tables.Source ||
                views.Target != views.Source ||
                procs.Target != procs.Source)
            {
                throw new InvalidOperationException(
                    $"Structure mismatch. " +
                    $"Tables {tables.Source}/{tables.Target}, " +
                    $"views {views.Source}/{views.Target}, " +
                    $"procedures {procs.Source}/{procs.Target}.");
            }

            log.Add(
                $"Verified {targetDb}: {tables.Target} tables, " +
                $"{views.Target} views, " +
                $"{procs.Target} stored procedures (match {sourceDb}).");
        }

        // ============================================================
        // HELPERS
        // ============================================================

        private static async Task<bool> DatabaseExistsAsync(
            SqlConnection master,
            string name,
            CancellationToken ct)
        {
            await using var cmd = master.CreateCommand();

            cmd.CommandText = "SELECT DB_ID(@Name);";

            cmd.Parameters.AddWithValue("@Name", name);

            object? value =
                await cmd.ExecuteScalarAsync(ct);

            return value != null && value != DBNull.Value;
        }

        private static async Task<string> GetCollationAsync(
            SqlConnection master,
            string database,
            CancellationToken ct)
        {
            await using var cmd = master.CreateCommand();

            cmd.CommandText =
                "SELECT CAST(DATABASEPROPERTYEX(@Name, 'Collation') AS nvarchar(128));";

            cmd.Parameters.AddWithValue("@Name", database);

            string value =
                Convert.ToString(
                    await cmd.ExecuteScalarAsync(ct)) ?? "";

            return SafeCollation.IsMatch(value)
                ? value
                : "";
        }

        private static async Task ExecuteAsync(
            SqlConnection conn,
            string sql,
            CancellationToken ct)
        {
            await using var cmd = conn.CreateCommand();

            cmd.CommandText = sql;
            cmd.CommandTimeout = 120;

            await cmd.ExecuteNonQueryAsync(ct);
        }

        private static ProvisioningResult Fail(
            ProvisioningResult result,
            string message)
        {
            result.Success = false;
            result.Message = message;

            return result;
        }
    }
}