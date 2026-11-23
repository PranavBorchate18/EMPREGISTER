using System.Collections.Concurrent;
using System.Data;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Employee_Management_System.Data;
using Employee_Management_System.Models;
using Employee_Management_System.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Employee_Management_System.Controllers
{
    public class AdminController : Controller
    {
        private readonly IConfiguration _configuration;
        private readonly OrganisationDbContext _organisations;
        private readonly ILogger<AdminController> _logger;
        private readonly IServiceScopeFactory _scopeFactory;

        private const int MaxLogoSize = 5 * 1024 * 1024;

        private static readonly Regex PrefixRegex =
            new(@"^[A-Za-z0-9_-]+$", RegexOptions.Compiled);

        private static readonly Regex PhoneRegex =
            new(@"^[0-9+\-\s()]{3,20}$", RegexOptions.Compiled);

        // Status of background organisation (database) creation jobs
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
            ILogger<AdminController> logger,
            IServiceScopeFactory scopeFactory)
        {
            _configuration = configuration;
            _organisations = organisations;
            _logger = logger;
            _scopeFactory = scopeFactory;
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
        // Name + Password are verified against
        // OrganisationDB.dbo.UserMast
        // ==========================================

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Login(string? name, string? password)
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

                await using var command = connection.CreateCommand();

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
                HttpContext.Session.SetString("AdminAuthenticated", "true");
                HttpContext.Session.SetString("AdminDisplayName", name);
                HttpContext.Session.SetString("AdminLoginName", name);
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
        // ORGANISATION LIST (ADMIN HOME)
        // ==========================================

        [HttpGet]
        public async Task<IActionResult> Index()
        {
            if (!IsAdmin())
                return RedirectToAction(nameof(Login));

            ViewBag.Jobs = Jobs.Values
                .OrderByDescending(j => j.StartedAt)
                .Take(10)
                .ToList();

            ViewBag.ExistingDbs = await GetExistingDatabasesAsync();

            ViewBag.Organisations =
                await _organisations.OrganisationMasters
                    .AsNoTracking()
                    .Where(x =>
                        x.Code != "" &&
                        x.DatabaseName != null &&
                        x.DatabaseName != "")
                    .OrderBy(x => x.OrganisationName)
                    .ToListAsync(HttpContext.RequestAborted);

            return View();
        }

        // ==========================================
        // ADD ORGANISATION - GET
        // ==========================================

        [HttpGet]
        public IActionResult Add()
        {
            if (!IsAdmin())
                return RedirectToAction(nameof(Login));

            return View(new OrganisationFormViewModel { IsEdit = false });
        }

        // ==========================================
        // ADD ORGANISATION - POST
        // ==========================================

        [HttpPost]
        [ValidateAntiForgeryToken]
        [RequestSizeLimit(6 * 1024 * 1024)]
        public async Task<IActionResult> Add(
            OrganisationFormViewModel model,
            IFormFile? bankLogo)
        {
            if (!IsAdmin())
                return RedirectToAction(nameof(Login));

            model.IsEdit = false;

            string? error = NormalizeAndValidate(model);

            if (error == null &&
                await PrefixExistsAsync(model.AppLoginPrefix!, null))
            {
                error =
                    $"App Login Prefix '{model.AppLoginPrefix}' already exists. Please use a different prefix.";
            }

            string? logo = null;

            if (error == null)
                (logo, error) = await ReadLogoAsync(bankLogo);

            if (error != null)
            {
                ViewBag.Error = error;
                return View(model);
            }

            try
            {
                // Generate unique organisation code
                string code;

                do
                {
                    code = "ORG" +
                        RandomNumberGenerator.GetInt32(100000, 1000000);
                }
                while (await _organisations.OrganisationMasters
                    .AsNoTracking()
                    .AnyAsync(x => x.Code == code));

                string targetDb =
                    OrganisationDatabaseHelper.GenerateDatabaseName(code);

                // STEP 1: save the organisation in
                // OrganisationDB.dbo.OrganisationMaster immediately.
                _organisations.OrganisationMasters.Add(
                    new OrganisationMaster
                    {
                        Code = code,
                        OrganisationName = model.Name,
                        DatabaseName = targetDb,
                        AppLoginPrefix = model.AppLoginPrefix,
                        Address = model.Address,
                        ContactPerson = model.ContactPerson,
                        ContactNo = model.ContactNo,
                        EmailId = string.IsNullOrWhiteSpace(model.EmailId)
                            ? null
                            : model.EmailId,
                        Image = logo,
                        IsInactive = !model.IsActive // 0 = Active, 1 = Inactive
                    });

                await _organisations.SaveChangesAsync();

                _logger.LogInformation(
                    "OrganisationMaster row saved for {Code}. Starting database provisioning.",
                    code);

                // STEP 2: create the organisation database in the background
                StartProvisioning(code, model, logo);

                TempData["AdminSuccess"] =
                    $"Organisation saved (Code: {code}). " +
                    "Its database is being prepared in the background - see the status panel below.";

                return RedirectToAction(nameof(Index));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Organisation registration failed.");

                ViewBag.Error =
                    "Organisation registration failed: " +
                    ex.GetBaseException().Message;

                return View(model);
            }
        }

        // ==========================================
        // EDIT ORGANISATION - GET
        // ==========================================

        [HttpGet]
        public async Task<IActionResult> Edit(string? code)
        {
            if (!IsAdmin())
                return RedirectToAction(nameof(Login));

            code = (code ?? "").Trim();

            var entity = await _organisations.OrganisationMasters
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.Code == code);

            if (entity == null)
            {
                TempData["AdminError"] = "Organisation not found.";
                return RedirectToAction(nameof(Index));
            }

            return View(ToModel(entity));
        }

        // ==========================================
        // EDIT ORGANISATION - POST
        // ==========================================

        [HttpPost]
        [ValidateAntiForgeryToken]
        [RequestSizeLimit(6 * 1024 * 1024)]
        public async Task<IActionResult> Edit(
            OrganisationFormViewModel model,
            IFormFile? bankLogo)
        {
            if (!IsAdmin())
                return RedirectToAction(nameof(Login));

            string code = (model.Code ?? "").Trim();

            var entity = await _organisations.OrganisationMasters
                .FirstOrDefaultAsync(x => x.Code == code);

            if (entity == null)
            {
                TempData["AdminError"] = "Organisation not found.";
                return RedirectToAction(nameof(Index));
            }

            model.Code = entity.Code;
            model.DatabaseName = entity.DatabaseName;
            model.ExistingLogo = entity.Image;
            model.IsEdit = true;

            string? error = NormalizeAndValidate(model);

            if (error == null &&
                await PrefixExistsAsync(model.AppLoginPrefix!, entity.Code))
            {
                error =
                    $"App Login Prefix '{model.AppLoginPrefix}' is already used by another organisation.";
            }

            string? newLogo = null;

            if (error == null)
                (newLogo, error) = await ReadLogoAsync(bankLogo);

            if (error != null)
            {
                ViewBag.Error = error;
                return View(model);
            }

            try
            {
                entity.OrganisationName = model.Name;
                entity.AppLoginPrefix = model.AppLoginPrefix;
                entity.Address = model.Address;
                entity.ContactPerson = model.ContactPerson;
                entity.ContactNo = model.ContactNo;
                entity.EmailId = string.IsNullOrWhiteSpace(model.EmailId)
                    ? null
                    : model.EmailId;

                // 0 = Active, 1 = Inactive
                entity.IsInactive = !model.IsActive;

                if (newLogo != null)
                    entity.Image = newLogo;
                else if (model.RemoveLogo)
                    entity.Image = null;

                await _organisations.SaveChangesAsync();

                // Apply the Active / Inactive change immediately
                OrganisationStatusService.Invalidate(entity.Code);

                _logger.LogInformation(
                    "Organisation {Code} updated by admin. Inactive={Inactive}",
                    entity.Code, entity.IsInactive);

                TempData["AdminSuccess"] =
                    $"Organisation {entity.Code} updated successfully. " +
                    (entity.IsInactive
                        ? "The organisation is now INACTIVE and cannot be started. "
                        : "") +
                    "The changes are effective immediately.";

                return RedirectToAction(nameof(Index));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Organisation update failed.");

                ViewBag.Error =
                    "Update failed: " + ex.GetBaseException().Message;

                return View(model);
            }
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
        // HELPERS
        // ==========================================

        private bool IsAdmin()
        {
            return string.Equals(
                HttpContext.Session.GetString("AdminAuthenticated"),
                "true",
                StringComparison.Ordinal);
        }

        private static OrganisationFormViewModel ToModel(OrganisationMaster e)
        {
            return new OrganisationFormViewModel
            {
                Code = e.Code,
                DatabaseName = e.DatabaseName,
                Name = e.OrganisationName,
                AppLoginPrefix = e.AppLoginPrefix,
                Address = e.Address,
                ContactPerson = e.ContactPerson,
                ContactNo = e.ContactNo,
                EmailId = e.EmailId,
                ExistingLogo = e.Image,
                IsActive = !e.IsInactive,
                IsEdit = true
            };
        }

        // Trims / normalises the values and returns an error message
        // (or null when everything is valid).
        private static string? NormalizeAndValidate(OrganisationFormViewModel m)
        {
            m.Name = (m.Name ?? "").Trim();
            m.AppLoginPrefix = (m.AppLoginPrefix ?? "").Trim().ToUpperInvariant();
            m.Address = (m.Address ?? "").Trim();
            m.ContactPerson = (m.ContactPerson ?? "").Trim();
            m.ContactNo = (m.ContactNo ?? "").Trim();
            m.EmailId = (m.EmailId ?? "").Trim();

            if (m.Name.Length == 0 ||
                m.AppLoginPrefix.Length == 0 ||
                m.Address.Length == 0 ||
                m.ContactPerson.Length == 0 ||
                m.ContactNo.Length == 0)
            {
                return "Please fill all required organisation details.";
            }

            if (m.Name.Length > 200 ||
                m.AppLoginPrefix.Length > 50 ||
                m.Address.Length > 500 ||
                m.ContactPerson.Length > 200 ||
                m.ContactNo.Length > 20 ||
                m.EmailId.Length > 150)
            {
                return "One or more fields exceed the allowed length.";
            }

            if (!PrefixRegex.IsMatch(m.AppLoginPrefix))
            {
                return "App Login Prefix can contain only letters, numbers, underscore and hyphen.";
            }

            if (!PhoneRegex.IsMatch(m.ContactNo))
            {
                return "Please enter a valid Contact No.";
            }

            if (m.EmailId.Length > 0 &&
                !new System.ComponentModel.DataAnnotations
                    .EmailAddressAttribute().IsValid(m.EmailId))
            {
                return "Please enter a valid Email ID.";
            }

            return null;
        }

        private async Task<bool> PrefixExistsAsync(
            string prefix, string? excludeCode)
        {
            return await _organisations.OrganisationMasters
                .AsNoTracking()
                .AnyAsync(x =>
                    (excludeCode == null || x.Code != excludeCode) &&
                    x.AppLoginPrefix != null &&
                    x.AppLoginPrefix.Trim().ToUpper() == prefix);
        }

        // Validates the uploaded logo and returns it as a data URI.
        private async Task<(string? Data, string? Error)> ReadLogoAsync(
            IFormFile? file)
        {
            if (file == null || file.Length == 0)
                return (null, null);

            if (file.Length > MaxLogoSize)
                return (null, "Bank Logo size must not exceed 5 MB.");

            string extension =
                Path.GetExtension(file.FileName).ToLowerInvariant();

            if (extension != ".png" &&
                extension != ".jpg" &&
                extension != ".jpeg")
            {
                return (null, "Only PNG, JPG and JPEG Bank Logo files are allowed.");
            }

            using var memoryStream = new MemoryStream();
            await file.CopyToAsync(memoryStream, HttpContext.RequestAborted);
            byte[] bytes = memoryStream.ToArray();

            bool validImage = extension == ".png"
                ? bytes.Length >= 8 &&
                  bytes[0] == 0x89 && bytes[1] == 0x50 &&
                  bytes[2] == 0x4E && bytes[3] == 0x47
                : bytes.Length >= 3 &&
                  bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF;

            if (!validImage)
                return (null, "The selected file is not a valid image.");

            string contentType =
                extension == ".png" ? "image/png" : "image/jpeg";

            return ($"data:{contentType};base64,{Convert.ToBase64String(bytes)}", null);
        }

        // Database creation (structure + master data copy) can take
        // several minutes, so it runs in the background.
        private void StartProvisioning(
            string code,
            OrganisationFormViewModel m,
            string? logo)
        {
            var job = new ProvisionJob { Code = code, Name = m.Name ?? "" };
            Jobs[code] = job;

            string name = m.Name ?? "";
            string address = m.Address ?? "";
            string person = m.ContactPerson ?? "";
            string number = m.ContactNo ?? "";
            string prefix = m.AppLoginPrefix ?? "";
            string email = m.EmailId ?? "";

            _ = Task.Run(async () =>
            {
                try
                {
                    using var scope = _scopeFactory.CreateScope();

                    var svc = scope.ServiceProvider
                        .GetRequiredService<OrganisationProvisioningService>();

                    var result = await svc.CreateOrganisationAsync(
                        code: code,
                        name: name,
                        address: address,
                        contactPerson: person,
                        contactNo: number,
                        ct: CancellationToken.None,
                        appLoginPrefix: prefix,
                        emailId: email,
                        image: logo,
                        skipRegistration: true,
                        progress: step =>
                            job.Message = "Currently: " + step + "...");

                    job.State = result.Success ? "Success" : "Failed";
                    job.Message = result.Message;

                    if (!result.Success)
                        _logger.LogError(
                            "Organisation provisioning failed for {Code}: {Message}",
                            code, result.Message);
                }
                catch (Exception ex)
                {
                    job.State = "Failed";
                    job.Message = ex.GetBaseException().Message;

                    _logger.LogError(ex,
                        "Organisation provisioning crashed for {Code}.", code);
                }
                finally
                {
                    job.FinishedAt = DateTime.Now;
                }
            });
        }

        // Names of databases that exist on the SQL Server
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
    }
}