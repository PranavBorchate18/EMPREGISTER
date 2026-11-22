using Employee_Management_System.Data;
using Employee_Management_System.Models;
using Employee_Management_System.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using System.Data;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Employee_Management_System.Controllers
{
    public class AdminController : Controller
    {
        private readonly IConfiguration _configuration;
        private readonly OrganisationDbContext _organisations;
        private readonly OrganisationProvisioningService _provisioning;
        private readonly ILogger<AdminController> _logger;

        private const int MaxLogoSize = 5 * 1024 * 1024;

        private readonly IServiceScopeFactory _scopeFactory;

        // Status of background organisation creation jobs
        public sealed class ProvisionJob
        {
            public string Code { get; set; } = "";
            public string Name { get; set; } = "";
            public string State { get; set; } = "Running"; // Running / Success / Failed
            public string Message { get; set; } = "";
            public DateTime StartedAt { get; set; } = DateTime.Now;
            public DateTime? FinishedAt { get; set; }
        }

        private static readonly ConcurrentDictionary<string, ProvisionJob> Jobs = new();

        public AdminController(
            IConfiguration configuration,
            OrganisationDbContext organisations,
            OrganisationProvisioningService provisioning,
            ILogger<AdminController> logger,
            IServiceScopeFactory scopeFactory)
        {
            _scopeFactory = scopeFactory;
            _configuration = configuration;
            _organisations = organisations;
            _provisioning = provisioning;
            _logger = logger;
        }

        // ==========================================
        // ADMIN LOGIN - GET
        // ==========================================

        [HttpGet]
        public IActionResult Login()
        {
            if (IsAdmin())
                return RedirectToAction(nameof(Index));

            return View();
        }

        // ==========================================
        // ADMIN LOGIN - POST
        // ==========================================

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Login(
            string? name,
            string? password)
        {
            name = (name ?? "").Trim();
            password ??= "";

            if (string.IsNullOrWhiteSpace(name) ||
                string.IsNullOrWhiteSpace(password))
            {
                ViewBag.Error = "Please enter Name and Password.";
                return View();
            }

            try
            {
                string? cs = _configuration
                    .GetConnectionString("OrganisationConnection");

                if (string.IsNullOrWhiteSpace(cs))
                    throw new InvalidOperationException(
                        "OrganisationConnection is missing.");

                await using var connection = new SqlConnection(cs);
                await connection.OpenAsync(HttpContext.RequestAborted);

                await using var command = connection.CreateCommand();

                // If UserMast has an IsAdmin column, only admins may log in.
                // If the column does not exist, Name + Password are verified.
                bool hasIsAdmin;

                await using (var check = connection.CreateCommand())
                {
                    check.CommandText =
                        "SELECT CASE WHEN COL_LENGTH('dbo.UserMast','IsAdmin') IS NULL THEN 0 ELSE 1 END;";

                    hasIsAdmin = Convert.ToInt32(
                        await check.ExecuteScalarAsync(
                            HttpContext.RequestAborted)) == 1;
                }

                command.CommandText = @"
                    SELECT TOP (1) [Name]
                    FROM dbo.UserMast
                    WHERE LTRIM(RTRIM(CONVERT(NVARCHAR(100), [Name]))) = @Name
                      AND LTRIM(RTRIM(CONVERT(NVARCHAR(255), [Password]))) = @Password"
                    + (hasIsAdmin ? " AND [IsAdmin] = 1;" : ";");

                command.Parameters.Add(
                    "@Name", SqlDbType.NVarChar, 100).Value = name;

                command.Parameters.Add(
                    "@Password", SqlDbType.NVarChar, 255).Value = password;

                object? result = await command.ExecuteScalarAsync(
                    HttpContext.RequestAborted);

                bool isAdmin = result != null && result != DBNull.Value;

                if (!isAdmin)
                {
                    ViewBag.Error =
                        "Invalid Name or Password, or Admin permission not available.";

                    return View();
                }

                HttpContext.Session.Clear();

                HttpContext.Session.SetString(
                    "AdminAuthenticated", "true");

                HttpContext.Session.SetString(
                    "AdminDisplayName", name);

                HttpContext.Session.SetString(
                    "AdminLoginName", name);

                await HttpContext.Session.CommitAsync();

                _logger.LogInformation(
                    "Admin login successful for {AdminName}.", name);

                return RedirectToAction(nameof(Index));
            }
            catch (SqlException ex)
            {
                _logger.LogError(ex, "Admin login SQL error.");

                ViewBag.Error =
                    "Database error. Please check OrganisationDB and UserMast.";

                return View();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Admin login failed.");

                ViewBag.Error = "Unable to complete Admin Login.";

                return View();
            }
        }

        // ==========================================
        // ADMIN DASHBOARD
        // ==========================================

        [HttpGet]
        public async Task<IActionResult> Index()
        {
            if (!IsAdmin())
                return RedirectToAction(nameof(Login));

            ViewBag.AdminName =
                HttpContext.Session.GetString("AdminDisplayName");

            ViewBag.Jobs = Jobs.Values
                .OrderByDescending(j => j.StartedAt)
                .Take(10)
                .ToList();

            ViewBag.ExistingDbs = await GetExistingDatabasesAsync();

            ViewBag.Organisations =
                await _organisations.OrganisationMasters
                    .AsNoTracking()
                    .Where(x =>
                        x.Code != null &&
                        x.DatabaseName != null &&
                        x.Code != "" &&
                        x.DatabaseName != "")
                    .OrderBy(x => x.Code)
                    .ToListAsync(HttpContext.RequestAborted);

            return View();
        }

        // ==========================================
        // LIST OF DATABASES THAT EXIST ON THE SERVER
        // ==========================================

        private async Task<HashSet<string>?> GetExistingDatabasesAsync()
        {
            try
            {
                string? cs = _configuration
                    .GetConnectionString("OrganisationConnection");

                if (string.IsNullOrWhiteSpace(cs))
                    return null;

                await using var connection = new SqlConnection(cs);
                await connection.OpenAsync(HttpContext.RequestAborted);

                await using var command = connection.CreateCommand();
                command.CommandText = "SELECT name FROM sys.databases;";

                var names = new HashSet<string>(
                    StringComparer.OrdinalIgnoreCase);

                await using var reader = await command.ExecuteReaderAsync(
                    HttpContext.RequestAborted);

                while (await reader.ReadAsync(HttpContext.RequestAborted))
                    names.Add(reader.GetString(0));

                return names;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Unable to read database list.");
                return null;
            }
        }

        // ==========================================
        // ADD ORGANISATION
        // ==========================================

        [HttpPost]
        [ValidateAntiForgeryToken]
        [RequestSizeLimit(6 * 1024 * 1024)]
        public async Task<IActionResult> AddOrganisation(
            string? name,
            string? appLoginPrefix,
            string? address,
            string? contactPerson,
            string? contactNo,
            string? emailId,
            IFormFile? bankLogo)
        {
            if (!IsAdmin())
                return RedirectToAction(nameof(Login));

            name = (name ?? "").Trim();
            appLoginPrefix = (appLoginPrefix ?? "").Trim();
            address = (address ?? "").Trim();
            contactPerson = (contactPerson ?? "").Trim();
            contactNo = (contactNo ?? "").Trim();
            emailId = (emailId ?? "").Trim();

            // Required validation
            if (string.IsNullOrWhiteSpace(name) ||
                string.IsNullOrWhiteSpace(appLoginPrefix) ||
                string.IsNullOrWhiteSpace(address) ||
                string.IsNullOrWhiteSpace(contactPerson) ||
                string.IsNullOrWhiteSpace(contactNo))
            {
                TempData["AdminError"] =
                    "Please fill all required organisation details.";

                return RedirectToAction(nameof(Index));
            }

            // Length validation
            if (name.Length > 200 ||
                appLoginPrefix.Length > 50 ||
                address.Length > 500 ||
                contactPerson.Length > 200 ||
                contactNo.Length > 20 ||
                emailId.Length > 150)
            {
                TempData["AdminError"] =
                    "One or more fields exceed the allowed length.";

                return RedirectToAction(nameof(Index));
            }

            // Prefix validation
            if (!Regex.IsMatch(
                appLoginPrefix, @"^[A-Za-z0-9_-]+$"))
            {
                TempData["AdminError"] =
                    "App Login Prefix can contain only letters, numbers, underscore and hyphen.";

                return RedirectToAction(nameof(Index));
            }

            // Email validation
            if (!string.IsNullOrWhiteSpace(emailId) &&
                !new System.ComponentModel.DataAnnotations
                    .EmailAddressAttribute().IsValid(emailId))
            {
                TempData["AdminError"] =
                    "Please enter a valid Email ID.";

                return RedirectToAction(nameof(Index));
            }

            // Store prefix in capital letters (example: GHTJ)
            appLoginPrefix = appLoginPrefix.ToUpperInvariant();

            // Duplicate prefix validation
            bool prefixExists = await _organisations.OrganisationMasters
                .AsNoTracking()
                .AnyAsync(x =>
                    x.AppLoginPrefix != null &&
                    x.AppLoginPrefix.Trim().ToUpper() == appLoginPrefix);

            if (prefixExists)
            {
                TempData["AdminError"] =
                    $"App Login Prefix '{appLoginPrefix}' already exists. Please use a different prefix.";

                return RedirectToAction(nameof(Index));
            }

            // Bank Logo validation
            string? bankLogoBase64 = null;

            if (bankLogo != null && bankLogo.Length > 0)
            {
                if (bankLogo.Length > MaxLogoSize)
                {
                    TempData["AdminError"] =
                        "Bank Logo size must not exceed 5 MB.";

                    return RedirectToAction(nameof(Index));
                }

                string extension =
                    Path.GetExtension(bankLogo.FileName).ToLowerInvariant();

                var allowedExtensions = new[] { ".png", ".jpg", ".jpeg" };

                if (!allowedExtensions.Contains(extension))
                {
                    TempData["AdminError"] =
                        "Only PNG, JPG and JPEG Bank Logo files are allowed.";

                    return RedirectToAction(nameof(Index));
                }

                string contentType = extension switch
                {
                    ".png" => "image/png",
                    ".jpg" => "image/jpeg",
                    ".jpeg" => "image/jpeg",
                    _ => ""
                };

                using var memoryStream = new MemoryStream();

                await bankLogo.CopyToAsync(
                    memoryStream,
                    HttpContext.RequestAborted);

                byte[] imageBytes = memoryStream.ToArray();

                // Verify actual image signature
                bool validImage = extension switch
                {
                    ".png" => imageBytes.Length >= 8 &&
                        imageBytes[0] == 0x89 &&
                        imageBytes[1] == 0x50 &&
                        imageBytes[2] == 0x4E &&
                        imageBytes[3] == 0x47,

                    ".jpg" or ".jpeg" => imageBytes.Length >= 3 &&
                        imageBytes[0] == 0xFF &&
                        imageBytes[1] == 0xD8 &&
                        imageBytes[2] == 0xFF,

                    _ => false
                };

                if (!validImage)
                {
                    TempData["AdminError"] =
                        "The selected file is not a valid image.";

                    return RedirectToAction(nameof(Index));
                }

                bankLogoBase64 =
                    $"data:{contentType};base64,{Convert.ToBase64String(imageBytes)}";
            }

            try
            {
                // Generate unique organisation code
                string code;

                do
                {
                    code = "ORG" +
                        RandomNumberGenerator.GetInt32(
                            100000, 1000000).ToString();

                }
                while (await _organisations.OrganisationMasters
                    .AsNoTracking()
                    .AnyAsync(x => x.Code == code));

                // STEP 1: save the organisation in OrganisationDB.dbo.OrganisationMaster
                // immediately, so the record is never lost.
                string targetDb =
                    OrganisationDatabaseHelper.GenerateDatabaseName(code);

                _organisations.OrganisationMasters.Add(
                    new OrganisationMaster
                    {
                        Code = code,
                        OrganisationName = name,
                        DatabaseName = targetDb,
                        AppLoginPrefix = appLoginPrefix,
                        Address = address,
                        ContactPerson = contactPerson,
                        ContactNo = contactNo,
                        EmailId = string.IsNullOrWhiteSpace(emailId)
                            ? null
                            : emailId,
                        Image = bankLogoBase64
                    });

                await _organisations.SaveChangesAsync();

                _logger.LogInformation(
                    "OrganisationMaster row saved for {Code}. Starting database provisioning.",
                    code);

                // Database creation (structure + master data copy) can take
                // several minutes, so it runs in the background and the
                // page returns immediately. The OrganisationMaster row is
                // saved as soon as the database is ready.

                var job = new ProvisionJob { Code = code, Name = name };
                Jobs[code] = job;

                string capCode = code;
                string capName = name;
                string capAddress = address;
                string capPerson = contactPerson;
                string capNo = contactNo;
                string capPrefix = appLoginPrefix;
                string capEmail = emailId;
                string? capLogo = bankLogoBase64;

                _ = Task.Run(async () =>
                {
                    try
                    {
                        using var scope = _scopeFactory.CreateScope();

                        var svc = scope.ServiceProvider
                            .GetRequiredService<OrganisationProvisioningService>();

                        var result = await svc.CreateOrganisationAsync(
                            code: capCode,
                            name: capName,
                            address: capAddress,
                            contactPerson: capPerson,
                            contactNo: capNo,
                            ct: CancellationToken.None,
                            appLoginPrefix: capPrefix,
                            emailId: capEmail,
                            image: capLogo,
                            skipRegistration: true,
                            progress: step =>
                                job.Message = "Currently: " + step + "...");

                        job.State = result.Success ? "Success" : "Failed";
                        job.Message = result.Message;

                        if (!result.Success)
                            _logger.LogError(
                                "Organisation provisioning failed for {Code}: {Message}",
                                capCode, result.Message);
                    }
                    catch (Exception ex)
                    {
                        job.State = "Failed";
                        job.Message = ex.GetBaseException().Message;

                        _logger.LogError(ex,
                            "Organisation provisioning crashed for {Code}.",
                            capCode);
                    }
                    finally
                    {
                        job.FinishedAt = DateTime.Now;
                    }
                });

                TempData["AdminSuccess"] =
                    $"Organisation saved (Code: {code}). " +
                    "Its database is being prepared in the background - see the status table below.";
            }
            catch (OperationCanceledException ex)
            {
                _logger.LogWarning(
                    ex,
                    "Organisation registration was cancelled.");

                TempData["AdminError"] =
                    "Organisation registration was cancelled. Please check the organisation list before retrying.";
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Organisation registration failed.");

                TempData["AdminError"] =
                    "Organisation registration failed: " +
                    ex.GetBaseException().Message;
            }

            return RedirectToAction(nameof(Index));
        }

        // ==========================================
        // ADMIN LOGOUT
        // ==========================================

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Logout()
        {
            HttpContext.Session.Clear();

            return RedirectToAction("Index", "Organisation");
        }

        // ==========================================
        // CHECK ADMIN SESSION
        // ==========================================

        private bool IsAdmin()
        {
            return string.Equals(
                HttpContext.Session.GetString("AdminAuthenticated"),
                "true",
                StringComparison.Ordinal);
        }
    }
}