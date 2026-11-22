
using Employee_Management_System.Data;
using Employee_Management_System.Models;
using Employee_Management_System.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using System.Data;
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

        public AdminController(
            IConfiguration configuration,
            OrganisationDbContext organisations,
            OrganisationProvisioningService provisioning,
            ILogger<AdminController> logger)
        {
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

                command.CommandText = @"
                    SELECT TOP (1) [Name]
                    FROM dbo.UserMast
                    WHERE LTRIM(RTRIM([Name])) = @Name
                      AND [Password] = @Password
                      AND [IsAdmin] = 1;";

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

                _logger.LogInformation(
                    "Starting organisation provisioning for {Code}.",
                    code);

                // IMPORTANT:
                // Do not use HttpContext.RequestAborted for the long
                // database provisioning operation.
                // A browser disconnect should not cancel database creation.

                var result = await _provisioning.CreateOrganisationAsync(
                    code: code,
                    name: name,
                    address: address,
                    contactPerson: contactPerson,
                    contactNo: contactNo,
                    ct: CancellationToken.None,
                    appLoginPrefix: appLoginPrefix,
                    emailId: emailId,
                    image: bankLogoBase64
                );

                if (!result.Success)
                {
                    _logger.LogError(
                        "Organisation provisioning failed for {Code}: {Message}",
                        code,
                        result.Message);

                    TempData["AdminError"] = result.Message;

                    return RedirectToAction(nameof(Index));
                }

                // Confirm that record exists in OrganisationMaster.
                bool registered = await _organisations.OrganisationMasters
                    .AsNoTracking()
                    .AnyAsync(x =>
                        x.Code == code &&
                        x.DatabaseName != null &&
                        x.DatabaseName != "");

                if (!registered)
                {
                    _logger.LogError(
                        "Provisioning reported success but organisation {Code} was not found in OrganisationMaster.",
                        code);

                    TempData["AdminError"] =
                        "Database was created, but OrganisationMaster registration could not be confirmed. Please check the database before retrying.";

                    return RedirectToAction(nameof(Index));
                }

                _logger.LogInformation(
                    "Organisation {Code} registered successfully.",
                    code);

                TempData["AdminSuccess"] =
                    $"Organisation added successfully. Organisation Code: {code}";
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
