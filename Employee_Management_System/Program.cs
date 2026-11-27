using Employee_Management_System.Data;
using Employee_Management_System.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Localization;
using System.Globalization;

var builder = WebApplication.CreateBuilder(args);

// ==========================================
// FILE LOGGING  (live var asli error baghayla)
// Logs\app-yyyyMMdd.log madhe Warning/Error lihile jatat.
// ==========================================

builder.Logging.AddProvider(
    new FileLoggerProvider(
        Path.Combine(builder.Environment.ContentRootPath, "Logs"),
        LogLevel.Warning));

// ==========================================
// CONNECTION STRINGS
// ==========================================

var organisationConnectionString =
    builder.Configuration.GetConnectionString("OrganisationConnection");

var mainConnectionString =
    builder.Configuration.GetConnectionString("DefaultConnection");

if (string.IsNullOrWhiteSpace(organisationConnectionString))
{
    throw new InvalidOperationException(
        "OrganisationConnection is missing in appsettings.json.");
}

if (string.IsNullOrWhiteSpace(mainConnectionString))
{
    throw new InvalidOperationException(
        "DefaultConnection is missing in appsettings.json.");
}

// The application database name comes from DefaultConnection
// (Database=...), so changing it in appsettings.json is enough.
OrganisationDatabaseHelper.Initialize(mainConnectionString);

// ==========================================
// MVC AND AUTHORIZATION
// ==========================================

builder.Services.AddControllersWithViews();
builder.Services.AddAuthorization();

// ==========================================
// DATA PROTECTION AND URL PROTECTION
// ==========================================

// Keys disk var save kele jatat. Tyamule IIS app pool recycle zalyavar
// /p/{token} URLs, antiforgery token aani session cookie invalid hot nahit.
// App pool identity la ya folder var Modify permission dyaa.
var keysPath =
    builder.Configuration["DataProtection:KeysPath"];

if (string.IsNullOrWhiteSpace(keysPath))
{
    keysPath = Path.Combine(
        builder.Environment.ContentRootPath,
        "DataProtection-Keys");
}

Directory.CreateDirectory(keysPath);

builder.Services
    .AddDataProtection()
    .SetApplicationName("EmployeeManagementSystem")
    .PersistKeysToFileSystem(new DirectoryInfo(keysPath));

// Proxy / IIS cha scheme aani host barobar vachnyasathi
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders =
        ForwardedHeaders.XForwardedFor |
        ForwardedHeaders.XForwardedProto;

    options.KnownNetworks.Clear();
    options.KnownProxies.Clear();
});

builder.Services.AddSingleton<UrlEncryptionService>();

// ==========================================
// HTTP CONTEXT ACCESSOR
// ==========================================

builder.Services.AddHttpContextAccessor();

// ==========================================
// ORGANISATION DATABASE
// ==========================================

builder.Services.AddDbContext<OrganisationDbContext>(options =>
{
    options.UseSqlServer(
        organisationConnectionString,
        sqlOptions =>
        {
            sqlOptions.CommandTimeout(120);
        });
});

// ==========================================
// MAIN APPLICATION DATABASE - DYNAMIC
// ==========================================

builder.Services.AddDbContext<ApplicationDbContext>(
    (serviceProvider, options) =>
    {
        var httpContext = serviceProvider
            .GetRequiredService<IHttpContextAccessor>()
            .HttpContext;

        var organisationDatabase =
            httpContext?.Session.GetString("OrganisationDatabase");

        if (string.IsNullOrWhiteSpace(organisationDatabase) ||
            !OrganisationDatabaseHelper.IsValidDatabaseName(
                organisationDatabase))
        {
            throw new InvalidOperationException(
                "Please select an organisation before accessing the application database.");
        }

        string dynamicConnectionString =
            OrganisationDatabaseHelper.BuildConnectionString(
                mainConnectionString,
                organisationDatabase);

        options.UseSqlServer(
            dynamicConnectionString,
            sqlOptions =>
            {
                sqlOptions.CommandTimeout(120);
            });
    });

// ==========================================
// SESSION
// ==========================================

builder.Services.AddDistributedMemoryCache();

builder.Services.AddSession(options =>
{
    options.IdleTimeout = TimeSpan.FromMinutes(30);

    options.Cookie.HttpOnly = true;
    options.Cookie.IsEssential = true;

    options.Cookie.Name = ".EmployeeManagement.Session";

    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy =
        // SameAsRequest: the session cookie also works when the published
        // site is opened over plain http (e.g. http://192.168.0.x).
        // With "Always" the browser drops the cookie on http and the app
        // keeps redirecting to /Organisation/Index.
        CookieSecurePolicy.SameAsRequest;
});

// ==========================================
// ACTIVE SESSION SERVICE
// ==========================================

builder.Services.AddSingleton<ActiveSessionService>();

// ==========================================
// ORGANISATION DATABASE PROVISIONING
// ==========================================

builder.Services.AddScoped<OrganisationProvisioningService>();

// ==========================================
// ORGANISATION ACTIVE / INACTIVE STATUS
// ==========================================

builder.Services.AddSingleton<OrganisationStatusService>();

// ==========================================
// BUILD APPLICATION
// ==========================================

var app = builder.Build();

// ==========================================
// ENSURE OrganisationMaster.Active COLUMN EXISTS
// 0 = Active, 1 = Inactive
// ==========================================

using (var startupScope = app.Services.CreateScope())
{
    try
    {
        var organisationDb = startupScope.ServiceProvider
            .GetRequiredService<OrganisationDbContext>();

        organisationDb.Database.ExecuteSqlRaw(
            @"IF COL_LENGTH('dbo.OrganisationMaster', 'Active') IS NULL
                  ALTER TABLE dbo.OrganisationMaster
                  ADD [Active] INT NOT NULL
                      CONSTRAINT DF_OrganisationMaster_Active DEFAULT (0);

              IF COL_LENGTH('dbo.OrganisationMaster', 'Active') IS NOT NULL
                  EXEC('UPDATE dbo.OrganisationMaster SET [Active] = 0 WHERE [Active] IS NULL');");
    }
    catch (Exception ex)
    {
        app.Logger.LogWarning(ex,
            "Could not verify OrganisationMaster.Active column. Run SQL/Add_Active_Column.sql manually.");
    }
}

// ==========================================
// ERROR HANDLING
// ==========================================

app.UseForwardedHeaders();

// Server cha Windows culture kahihi aso, decimal/date parsing
// localhost sarkhech vagave mhanun culture fixed kela aahe.
var appCulture = new CultureInfo("en-IN");

app.UseRequestLocalization(new RequestLocalizationOptions
{
    DefaultRequestCulture = new RequestCulture(appCulture),
    SupportedCultures = new List<CultureInfo> { appCulture },
    SupportedUICultures = new List<CultureInfo> { appCulture },
    RequestCultureProviders = new List<IRequestCultureProvider>()
});

CultureInfo.DefaultThreadCurrentCulture = appCulture;
CultureInfo.DefaultThreadCurrentUICulture = appCulture;

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();

app.UseStaticFiles();

// ==========================================
// SESSION MIDDLEWARE
// ==========================================

app.UseSession();

// ==========================================
// URL PROTECTION
// ==========================================

app.UseMiddleware<UrlProtectionMiddleware>();

// ==========================================
// ROUTING
// ==========================================

app.UseRouting();

// ==========================================
// ORGANISATION AND LOGIN SESSION VALIDATION
// ==========================================

app.Use(async (context, next) =>
{
    var path = context.Request.Path;

    // --------------------------------------
    // ADMIN ROUTES
    // --------------------------------------

    // Admin login and dashboard use their own
    // AdminAuthenticated session flag.
    if (path.StartsWithSegments(
        "/Admin",
        StringComparison.OrdinalIgnoreCase))
    {
        await next();
        return;
    }

    // --------------------------------------
    // ORGANISATION SELECTION PAGE
    // --------------------------------------

    if (path.Value == "/" ||
        path.StartsWithSegments(
            "/Organisation",
            StringComparison.OrdinalIgnoreCase))
    {
        await next();
        return;
    }

    // --------------------------------------
    // ERROR PAGE
    // --------------------------------------

    if (path.StartsWithSegments(
        "/Home/Error",
        StringComparison.OrdinalIgnoreCase))
    {
        await next();
        return;
    }

    // --------------------------------------
    // ORGANISATION SELECTION REQUIRED
    // --------------------------------------

    var organisationCode =
        context.Session.GetString("OrganisationCode");

    if (string.IsNullOrWhiteSpace(organisationCode))
    {
        context.RequestServices
            .GetRequiredService<ILoggerFactory>()
            .CreateLogger("OrganisationGuard")
            .LogWarning(
                "No OrganisationCode in session for {Path}. Session cookie received: {HasCookie}",
                path,
                context.Request.Cookies.ContainsKey(
                    ".EmployeeManagement.Session"));

        context.Response.Redirect(context.Request.PathBase + "/Organisation/Index");
        return;
    }

    // --------------------------------------
    // INACTIVE ORGANISATION CHECK
    // OrganisationMaster.Active: 0 = Active, 1 = Inactive
    // An inactive organisation cannot be used.
    // --------------------------------------

    var organisationStatus = await context.RequestServices
        .GetRequiredService<OrganisationStatusService>()
        .GetAsync(organisationCode, context.RequestAborted);

    if (organisationStatus.IsInactive)
    {
        context.Session.Clear();

        context.Session.SetString(
            "InactiveOrganisationName",
            string.IsNullOrWhiteSpace(organisationStatus.Name)
                ? organisationCode
                : organisationStatus.Name);

        // AJAX request
        if (string.Equals(
            context.Request.Headers["X-Requested-With"].ToString(),
            "XMLHttpRequest",
            StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode =
                StatusCodes.Status403Forbidden;

            await context.Response.WriteAsJsonAsync(new
            {
                success = false,
                message = "This organisation is inactive. Please contact the administrator."
            });
        }
        else
        {
            context.Response.Redirect(context.Request.PathBase + "/Organisation/Index");
        }

        return;
    }

    // --------------------------------------
    // LOGIN / LOGOUT / TAKEOVER PAGES
    // --------------------------------------

    if (path.StartsWithSegments(
            "/Account/Login",
            StringComparison.OrdinalIgnoreCase) ||
        path.StartsWithSegments(
            "/Account/Logout",
            StringComparison.OrdinalIgnoreCase) ||
        path.StartsWithSegments(
            "/Account/ConfirmTakeover",
            StringComparison.OrdinalIgnoreCase))
    {
        await next();
        return;
    }

    // --------------------------------------
    // ACTIVE LOGIN SESSION VALIDATION
    // --------------------------------------

    string? loginId =
        context.Session.GetString("LoginId");

    string? token =
        context.Session.GetString("ActiveSessionToken");

    var sessions = context.RequestServices
        .GetRequiredService<ActiveSessionService>();

    string sessionKey =
        !string.IsNullOrWhiteSpace(loginId)
            ? $"{organisationCode}:{loginId}"
            : "";

    if (string.IsNullOrWhiteSpace(loginId) ||
        string.IsNullOrWhiteSpace(token) ||
        !sessions.IsCurrent(sessionKey, token))
    {
        context.Session.Remove("LoginId");
        context.Session.Remove("UserName");
        context.Session.Remove("MarathiName");
        context.Session.Remove("Authority");
        context.Session.Remove("Access");
        context.Session.Remove("WorkingDate");
        context.Session.Remove("ActiveSessionToken");

        // AJAX request
        if (string.Equals(
            context.Request.Headers["X-Requested-With"].ToString(),
            "XMLHttpRequest",
            StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode =
                StatusCodes.Status401Unauthorized;

            await context.Response.WriteAsJsonAsync(new
            {
                success = false,
                message = "Session expired. Please login again."
            });
        }
        else
        {
            context.Response.Redirect(context.Request.PathBase + "/Account/Login");
        }

        return;
    }

    await next();
});

// ==========================================
// AUTHORIZATION
// ==========================================

app.UseAuthorization();

// ==========================================
// DEFAULT ROUTE
// ==========================================

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Organisation}/{action=Index}/{id?}");

// ==========================================
// RUN
// ==========================================

app.Run();