
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace Employee_Management_System.Services
{
    /// <summary>
    /// Centralised organisation code and database name rules.
    /// </summary>
    public static class OrganisationDatabaseHelper
    {
        // Master database name from appsettings.json
        public const string MasterDatabaseName = "PayData_Stm";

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
        // GENERATE ORGANISATION DATABASE NAME
        // Example: PayData_ORG123456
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

            string databaseName = $"PayData_{code}";

            if (!IsValidDatabaseName(databaseName))
            {
                throw new ArgumentException(
                    "Generated database name is invalid.",
                    nameof(organisationCode));
            }

            return databaseName;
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
