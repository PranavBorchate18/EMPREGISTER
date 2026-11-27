using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace Employee_Management_System.Services
{
    /// <summary>
    /// Centralised organisation code and database name rules.
    /// </summary>
    public static class OrganisationDatabaseHelper
    {
        // The ONE and only application database.
        // Every organisation uses this database. No new database is
        // ever created when an organisation is added.
        //
        // The name is NOT hardcoded any more. It is read from the
        // "Database=" part of ConnectionStrings:DefaultConnection in
        // appsettings.json (see Initialize, called from Program.cs).
        private static string? _applicationDatabaseName;

        public static string MasterDatabaseName =>
            _applicationDatabaseName ??
            throw new InvalidOperationException(
                "OrganisationDatabaseHelper.Initialize must be called at startup.");

        // Same value, with a clearer name for use in controllers.
        public static string ApplicationDatabaseName => MasterDatabaseName;

        // ==========================================
        // INITIALIZE FROM appsettings.json
        // ==========================================

        public static void Initialize(string defaultConnectionString)
        {
            if (string.IsNullOrWhiteSpace(defaultConnectionString))
            {
                throw new InvalidOperationException(
                    "DefaultConnection is not configured in appsettings.json.");
            }

            string databaseName =
                new SqlConnectionStringBuilder(defaultConnectionString)
                    .InitialCatalog
                    .Trim();

            if (!IsValidDatabaseName(databaseName))
            {
                throw new InvalidOperationException(
                    "DefaultConnection must contain a valid Database= name " +
                    "(letters, digits and underscore only).");
            }

            _applicationDatabaseName = databaseName;
        }

        // ==========================================
        // RESOLVE DATABASE NAME
        // Whatever is stored in OrganisationMaster.DatabaseName
        // (old rows may still contain PayData_ORGxxxxxx), the
        // application always works on the database named in DefaultConnection.
        // ==========================================

        public static string ResolveDatabaseName(string? storedDatabaseName)
        {
            return ApplicationDatabaseName;
        }

        private static readonly Regex CodePattern =
            new(
                @"^[A-Za-z0-9]{1,20}$",
                RegexOptions.Compiled);

        private static readonly Regex DatabaseNamePattern =
            new(
                @"^[A-Za-z0-9_]{1,128}$",
                RegexOptions.Compiled);

        // ==========================================
        // NORMALIZE ORGANISATION CODE
        // ==========================================

        public static string NormalizeCode(string? code)
        {
            return (code ?? string.Empty)
                .Trim()
                .ToUpperInvariant();
        }

        // ==========================================
        // VALIDATE ORGANISATION CODE
        // ==========================================

        public static bool IsValidCode(string? code)
        {
            if (string.IsNullOrWhiteSpace(code))
                return false;

            return CodePattern.IsMatch(code.Trim());
        }

        // ==========================================
        // VALIDATE DATABASE NAME
        // ==========================================

        public static bool IsValidDatabaseName(string? databaseName)
        {
            if (string.IsNullOrWhiteSpace(databaseName))
                return false;

            return DatabaseNamePattern.IsMatch(
                databaseName.Trim());
        }

        // ==========================================
        // DATABASE NAME FOR AN ORGANISATION
        // Previously: PayData_<OrganisationCode> (new database).
        // Now: always PayData_Stm. The organisation code is only
        // validated, it is no longer part of the database name.
        // ==========================================

        public static string GenerateDatabaseName(
            string organisationCode)
        {
            string code = NormalizeCode(organisationCode);

            if (!IsValidCode(code))
            {
                throw new ArgumentException(
                    "Organisation Code must contain 1-20 letters or numbers.",
                    nameof(organisationCode));
            }

            return ApplicationDatabaseName;
        }

        // ==========================================
        // BUILD CONNECTION STRING
        // ==========================================

        public static string BuildConnectionString(
            string baseConnectionString,
            string databaseName)
        {
            if (string.IsNullOrWhiteSpace(baseConnectionString))
            {
                throw new InvalidOperationException(
                    "DefaultConnection is not configured in appsettings.json.");
            }

            if (!IsValidDatabaseName(databaseName))
            {
                throw new ArgumentException(
                    "Invalid organisation database name.",
                    nameof(databaseName));
            }

            string normalizedDatabaseName =
                databaseName.Trim();

            var builder =
                new SqlConnectionStringBuilder(baseConnectionString)
                {
                    InitialCatalog = normalizedDatabaseName
                };

            return builder.ConnectionString;
        }

        // ==========================================
        // SAFELY QUOTE SQL IDENTIFIERS
        // ==========================================

        public static string QuoteName(string identifier)
        {
            if (string.IsNullOrWhiteSpace(identifier))
            {
                throw new ArgumentException(
                    "SQL identifier cannot be empty.",
                    nameof(identifier));
            }

            return "[" +
                identifier.Replace("]", "]]") +
                "]";
        }
    }
}