using System.Text.RegularExpressions;
using Employee_Management_System.Data;
using Employee_Management_System.Models;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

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

    /// <summary>
    /// Registers a new organisation.
    ///
    /// IMPORTANT: this service NO LONGER creates a database.
    /// Every organisation uses the single existing database PayData_Stm,
    /// so only a row is added to OrganisationDB.dbo.OrganisationMaster.
    /// </summary>
    public sealed class OrganisationProvisioningService
    {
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
            appLoginPrefix = (appLoginPrefix ?? "").Trim().ToUpperInvariant();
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

            string step = "starting";

            try
            {
                // The one and only application database
                string databaseName =
                    OrganisationDatabaseHelper.ApplicationDatabaseName;

                // 1. Check that PayData_Stm is reachable
                step = "checking the application database";
                progress?.Invoke(step);

                string baseCs =
                    _configuration.GetConnectionString("DefaultConnection") ?? "";

                string appCs =
                    OrganisationDatabaseHelper.BuildConnectionString(
                        baseCs, databaseName);

                await using (var conn = new SqlConnection(appCs))
                {
                    await conn.OpenAsync(ct);
                }

                result.Log.Add($"Using existing database {databaseName}.");

                // 2. Validate organisation code / login prefix
                step = "validating the organisation code";
                progress?.Invoke(step);

                bool codeExists = await _organisations.OrganisationMasters
                    .AsNoTracking()
                    .AnyAsync(x => x.Code == code, ct);

                // When skipRegistration is true the OrganisationMaster row
                // was already inserted by the caller.
                if (!skipRegistration && codeExists)
                {
                    return Fail(result,
                        $"Organisation Code {code} already exists.");
                }

                if (!skipRegistration && appLoginPrefix.Length > 0)
                {
                    bool prefixExists = await _organisations.OrganisationMasters
                        .AsNoTracking()
                        .AnyAsync(x =>
                            x.AppLoginPrefix != null &&
                            x.AppLoginPrefix.Trim().ToUpper() == appLoginPrefix,
                            ct);

                    if (prefixExists)
                    {
                        return Fail(result,
                            $"App Login Prefix {appLoginPrefix} already exists.");
                    }
                }

                // 3. Register the organisation (no database is created)
                step = "registering the organisation";
                progress?.Invoke(step);

                if (!skipRegistration)
                {
                    _organisations.OrganisationMasters.Add(
                        new OrganisationMaster
                        {
                            Code = code,
                            OrganisationName = name,
                            DatabaseName = databaseName,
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

                result.Log.Add($"Organisation {code} - {name} registered.");
                result.Success = true;
                result.Message =
                    $"Organisation \"{name}\" (Code {code}) was registered. It uses the existing database {databaseName}.";

                _logger.LogInformation(
                    "Organisation {Code} registered with existing database {Database}.",
                    code, databaseName);

                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Organisation registration failed for Code {Code} while {Step}.",
                    code, step);

                result.Success = false;
                result.Message =
                    $"The organisation could not be registered while {step}. Error: {ex.GetBaseException().Message}";
                result.Log.Add(
                    $"ERROR during {step}: {ex.GetBaseException().Message}");

                foreach (var entry in _organisations.ChangeTracker
                    .Entries().ToList())
                {
                    entry.State = EntityState.Detached;
                }

                return result;
            }
        }

        private static ProvisioningResult Fail(
            ProvisioningResult result, string message)
        {
            result.Success = false;
            result.Message = message;
            result.Log.Add(message);
            return result;
        }
    }
}