using Employee_Management_System.Data;
using Employee_Management_System.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;

namespace Employee_Management_System.Controllers
{
    public class OrganisationController : Controller
    {
        private readonly OrganisationDbContext _context;
        private readonly ILogger<OrganisationController> _logger;
        private readonly IConfiguration _configuration;
        private readonly ActiveSessionService _activeSessions;

        // Temporary diagnostic - Development only
        private static string _lastPost =
            "No POST received since the app started.";

        public OrganisationController(
            OrganisationDbContext context,
            ILogger<OrganisationController> logger,
            IConfiguration configuration,
            ActiveSessionService activeSessions)
        {
            _context = context;
            _logger = logger;
            _configuration = configuration;
            _activeSessions = activeSessions;
        }

        // ==========================================
        // ORGANISATION SELECTION - GET
        // ==========================================

        [HttpGet]
        public IActionResult Index()
        {
            _logger.LogInformation(
                "Organisation Selection GET called.");

            if (!string.IsNullOrWhiteSpace(
                HttpContext.Session.GetString("OrganisationCode")))
            {
                _logger.LogInformation(
                    "Organisation already selected. Redirecting to Login.");

                return RedirectToAction("Login", "Account");
            }

            // Organisation became inactive while it was in use
            string? inactiveName =
                HttpContext.Session.GetString("InactiveOrganisationName");

            if (!string.IsNullOrWhiteSpace(inactiveName))
            {
                ViewBag.InactiveOrganisation = inactiveName;
                HttpContext.Session.Remove("InactiveOrganisationName");
            }

            return View();
        }

        // ==========================================
        // ORGANISATION SELECTION - POST
        // ==========================================

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Index(string? code)
        {
            var ct = HttpContext.RequestAborted;

            _logger.LogInformation(
                "Organisation Selection POST called. Code: {Code}",
                code);

            // The value typed on the screen is verified against
            // OrganisationDB.dbo.OrganisationMaster.[APP LOGIN PREFIX]
            code = NormalizePrefix(code);

            _lastPost =
                $"{DateTime.Now:HH:mm:ss} POST received, code={code}";

            if (!IsValidPrefix(code))
            {
                ViewBag.Error =
                    "Please enter a valid Organisation Code (letters, digits, hyphen and underscore only).";

                return View();
            }

            try
            {
                // --------------------------------------
                // STEP 1: ORGANISATION MASTER VALIDATION
                // --------------------------------------

                _logger.LogInformation(
                    "Checking OrganisationDB for Code: {Code}",
                    code);

                var matches = await _context.OrganisationMasters
                    .AsNoTracking()
                    .Where(x =>
                        x.AppLoginPrefix != null &&
                        x.AppLoginPrefix.Trim().ToUpper() == code)
                    .Take(2)
                    .ToListAsync(ct);

                if (matches.Count > 1)
                {
                    _logger.LogError(
                        "Duplicate APP LOGIN PREFIX found in OrganisationMaster: {Code}",
                        code);

                    ViewBag.Error =
                        "This Organisation Code is assigned to more than one organisation. Contact administrator.";

                    return View();
                }

                var organisation = matches.FirstOrDefault();

                if (organisation == null)
                {
                    _logger.LogWarning(
                        "Invalid Organisation Code: {Code}",
                        code);

                    _lastPost +=
                        " -> Code NOT found in OrganisationMaster";

                    ViewBag.Error = "Invalid Organisation Code.";

                    return View();
                }

                // --------------------------------------
                // ACTIVE FLAG CHECK
                // OrganisationMaster.Active: 0 = Active, 1 = Inactive
                // --------------------------------------

                if (organisation.IsInactive)
                {
                    _logger.LogWarning(
                        "Inactive organisation blocked: {Code}",
                        organisation.Code);

                    _lastPost += " -> Organisation is INACTIVE";

                    ViewBag.InactiveOrganisation =
                        string.IsNullOrWhiteSpace(organisation.OrganisationName)
                            ? organisation.AppLoginPrefix
                            : organisation.OrganisationName;

                    return View();
                }

                // --------------------------------------
                // STEP 2: VALIDATE DATABASE NAME
                // --------------------------------------

                string databaseName =
                    organisation.DatabaseName?.Trim() ?? "";

                if (!OrganisationDatabaseHelper.IsValidDatabaseName(
                    databaseName))
                {
                    _logger.LogError(
                        "Organisation {Code} has invalid DatabaseName.",
                        code);

                    ViewBag.Error =
                        "Database is not configured for this organisation.";

                    return View();
                }

                if (string.IsNullOrWhiteSpace(
                    organisation.OrganisationName))
                {
                    _logger.LogWarning(
                        "Organisation Name is missing for Code {Code}.",
                        code);

                    ViewBag.Error =
                        "Organisation details are incomplete. Contact administrator.";

                    return View();
                }

                _logger.LogInformation(
                    "Selected Database: {DatabaseName}",
                    databaseName);

                // --------------------------------------
                // STEP 3: GET BASE CONNECTION STRING
                // --------------------------------------

                string? baseConnectionString =
                    _configuration.GetConnectionString("DefaultConnection");

                if (string.IsNullOrWhiteSpace(baseConnectionString))
                {
                    throw new InvalidOperationException(
                        "DefaultConnection is not configured in appsettings.json.");
                }

                string organisationConnectionString =
                    OrganisationDatabaseHelper.BuildConnectionString(
                        baseConnectionString,
                        databaseName);

                // --------------------------------------
                // STEP 4: VERIFY DATABASE CONNECTION
                // --------------------------------------

                _logger.LogInformation(
                    "Verifying database connection for {DatabaseName}.",
                    databaseName);

                await using (var connection =
                    new SqlConnection(organisationConnectionString))
                {
                    await connection.OpenAsync(ct);

                    await using var command =
                        connection.CreateCommand();

                    command.CommandText = "SELECT DB_NAME();";
                    command.CommandTimeout = 30;

                    string connectedDatabase =
                        Convert.ToString(
                            await command.ExecuteScalarAsync(ct)) ?? "";

                    if (!string.Equals(
                        connectedDatabase,
                        databaseName,
                        StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException(
                            "Connected database does not match the selected organisation.");
                    }

                    _logger.LogInformation(
                        "Database connection successful: {DatabaseName}",
                        connectedDatabase);
                }

                // --------------------------------------
                // STEP 5: REMOVE PREVIOUS ACTIVE SESSION
                // --------------------------------------

                string? oldLoginId =
                    HttpContext.Session.GetString("LoginId");

                string? oldToken =
                    HttpContext.Session.GetString("ActiveSessionToken");

                string? oldOrganisationCode =
                    HttpContext.Session.GetString("OrganisationCode");

                if (!string.IsNullOrWhiteSpace(oldLoginId) &&
                    !string.IsNullOrWhiteSpace(oldToken) &&
                    !string.IsNullOrWhiteSpace(oldOrganisationCode))
                {
                    string oldSessionKey =
                        $"{oldOrganisationCode}:{oldLoginId}";

                    _activeSessions.RemoveIfCurrent(
                        oldSessionKey,
                        oldToken);
                }

                // --------------------------------------
                // STEP 6: CLEAR OLD LOGIN INFORMATION
                // --------------------------------------

                HttpContext.Session.Remove("LoginId");
                HttpContext.Session.Remove("UserName");
                HttpContext.Session.Remove("MarathiName");
                HttpContext.Session.Remove("Authority");
                HttpContext.Session.Remove("Access");
                HttpContext.Session.Remove("WorkingDate");
                HttpContext.Session.Remove("ActiveSessionToken");

                // --------------------------------------
                // STEP 7: SAVE NEW ORGANISATION DETAILS
                // --------------------------------------

                HttpContext.Session.SetString(
                    "OrganisationCode",
                    organisation.Code);

                HttpContext.Session.SetString(
                    "OrganisationDatabase",
                    databaseName);

                HttpContext.Session.SetString(
                    "OrganisationName",
                    organisation.OrganisationName);

                // Commit session before redirect
                await HttpContext.Session.CommitAsync();

                _logger.LogInformation(
                    "Organisation selected successfully. Code: {Code}, Name: {Name}.",
                    organisation.Code,
                    organisation.OrganisationName);

                _lastPost +=
                    " -> SUCCESS, session saved, redirecting to /Account/Login";

                // --------------------------------------
                // STEP 8: REDIRECT TO LOGIN
                // --------------------------------------

                return RedirectToAction("Login", "Account");
            }
            catch (OperationCanceledException)
            {
                _logger.LogWarning(
                    "Organisation selection request was cancelled.");

                ViewBag.Error =
                    "Request was cancelled. Please try again.";

                return View();
            }
            catch (SqlException ex)
            {
                _logger.LogError(
                    ex,
                    "SQL error while selecting Organisation Code: {Code}",
                    code);

                _lastPost +=
                    $" -> SQL error {ex.Number}: {ex.Message}";

                ViewBag.Error = ex.Number == 4060
                    ? "The database for this organisation does not exist or is not accessible."
                    : "Database connection failed. Please contact the administrator.";

                return View();
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Error while selecting Organisation Code: {Code}",
                    code);

                _lastPost +=
                    $" -> {ex.GetType().Name}: {ex.Message}";

                ViewBag.Error =
                    "Unable to continue. Please contact the administrator.";

                return View();
            }
        }

        // ==========================================
        // APP LOGIN PREFIX HELPERS
        // ==========================================

        private static readonly System.Text.RegularExpressions.Regex
            PrefixPattern = new(
                @"^[A-Za-z0-9_-]{1,50}$",
                System.Text.RegularExpressions.RegexOptions.Compiled);

        private static string NormalizePrefix(string? value)
            => (value ?? string.Empty).Trim().ToUpperInvariant();

        private static bool IsValidPrefix(string? value)
            => !string.IsNullOrWhiteSpace(value) &&
               PrefixPattern.IsMatch(value);

        // ==========================================
        // TEMPORARY DIAGNOSTIC
        // DEVELOPMENT ONLY
        // ==========================================

        [HttpGet]
        public IActionResult Status()
        {
            var env = HttpContext.RequestServices
                .GetRequiredService<IWebHostEnvironment>();

            if (!env.IsDevelopment())
                return NotFound();

            var sb = new System.Text.StringBuilder();

            sb.AppendLine(
                "Last POST to Organisation/Index : " + _lastPost);

            sb.AppendLine(
                "Session available               : " +
                HttpContext.Session.IsAvailable);

            sb.AppendLine(
                "Session Id                      : " +
                HttpContext.Session.Id);

            sb.AppendLine(
                "Session cookie sent by browser  : " +
                Request.Cookies.ContainsKey(
                    ".EmployeeManagement.Session"));

            sb.AppendLine(
                "OrganisationCode in session     : " +
                (HttpContext.Session.GetString("OrganisationCode") ?? "(none)"));

            sb.AppendLine(
                "OrganisationName in session     : " +
                (HttpContext.Session.GetString("OrganisationName") ?? "(none)"));

            sb.AppendLine(
                "OrganisationDatabase in session : " +
                (HttpContext.Session.GetString("OrganisationDatabase") ?? "(none)"));

            return Content(sb.ToString(), "text/plain");
        }

        // ==========================================
        // CHANGE ORGANISATION
        // ==========================================

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ChangeOrganisation()
        {
            string? loginId =
                HttpContext.Session.GetString("LoginId");

            string? token =
                HttpContext.Session.GetString("ActiveSessionToken");

            string? organisationCode =
                HttpContext.Session.GetString("OrganisationCode");

            if (!string.IsNullOrWhiteSpace(loginId) &&
                !string.IsNullOrWhiteSpace(token) &&
                !string.IsNullOrWhiteSpace(organisationCode))
            {
                string sessionKey =
                    $"{organisationCode}:{loginId}";

                _activeSessions.RemoveIfCurrent(
                    sessionKey,
                    token);
            }

            HttpContext.Session.Clear();

            await HttpContext.Session.CommitAsync();

            return RedirectToAction("Index");
        }
    }
}