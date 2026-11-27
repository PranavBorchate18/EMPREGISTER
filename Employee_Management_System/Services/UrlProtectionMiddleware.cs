using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace Employee_Management_System.Services
{
    public sealed class UrlProtectionMiddleware
    {
        private readonly RequestDelegate _next;
        private readonly ILogger<UrlProtectionMiddleware> _logger;

        public UrlProtectionMiddleware(
            RequestDelegate next,
            ILogger<UrlProtectionMiddleware> logger)
        {
            _next = next;
            _logger = logger;
        }

        public async Task InvokeAsync(
            HttpContext context,
            UrlEncryptionService urlEncryptionService)
        {
            var path = context.Request.Path.Value ?? "/";

            // Excluded paths remain accessible without URL protection.
            if (IsExcludedPath(path))
            {
                await _next(context);
                return;
            }

            // Handle encrypted URL: /p/{token}
            if (context.Request.Path.StartsWithSegments(
                "/p", out var remaining))
            {
                var token = remaining.Value?.Trim('/');

                if (string.IsNullOrWhiteSpace(token) ||
                    token.Contains('/'))
                {
                    context.Response.StatusCode =
                        StatusCodes.Status404NotFound;
                    return;
                }

                string decoded;

                try
                {
                    decoded = urlEncryptionService.UnprotectToken(token);
                }
                catch (Exception ex) when (
                    ex is not OperationCanceledException)
                {
                    _logger.LogWarning(
                        ex,
                        "Invalid protected URL token.");

                    context.Response.StatusCode =
                        StatusCodes.Status404NotFound;
                    return;
                }

                // Token format: /Controller/Action?query=value
                var questionMark = decoded.IndexOf('?');

                var routePath = questionMark >= 0
                    ? decoded[..questionMark]
                    : decoded;

                var query = questionMark >= 0
                    ? decoded[questionMark..]
                    : string.Empty;

                var parts = routePath.Trim('/')
                    .Split(
                        '/',
                        StringSplitOptions.RemoveEmptyEntries);

                if (parts.Length != 2 ||
                    !IsSafeSegment(parts[0]) ||
                    !IsSafeSegment(parts[1]))
                {
                    context.Response.StatusCode =
                        StatusCodes.Status404NotFound;
                    return;
                }

                var originalPath = context.Request.Path;
                var originalQuery = context.Request.QueryString;

                try
                {
                    // Rewrite request before MVC routing.
                    context.Request.Path = new PathString(routePath);
                    context.Request.QueryString =
                        new QueryString(query);

                    await _next(context);
                }
                finally
                {
                    context.Request.Path = originalPath;
                    context.Request.QueryString = originalQuery;
                }

                return;
            }

            // AJAX (jQuery $.ajax / fetch with X-Requested-With) GET calls
            // data return karatat, page nahi. Tyanna /p/ var redirect karu naye,
            // kaaran redirect fail zala tar live var data dista nahi.
            if (string.Equals(
                    context.Request.Headers["X-Requested-With"].ToString(),
                    "XMLHttpRequest",
                    StringComparison.OrdinalIgnoreCase))
            {
                await _next(context);
                return;
            }

            // Redirect normal MVC GET / HEAD URLs to encrypted URLs.
            // POST requests are never redirected.
            if ((HttpMethods.IsGet(context.Request.Method) ||
                 HttpMethods.IsHead(context.Request.Method)) &&
                LooksLikeMvcPath(path))
            {
                var segments = path.Trim('/')
                    .Split(
                        '/',
                        StringSplitOptions.RemoveEmptyEntries);

                if (segments.Length is 1 or 2 &&
                    segments.All(IsSafeSegment))
                {
                    var controller = segments[0];

                    var action = segments.Length == 2
                        ? segments[1]
                        : "Index";

                    var query = context.Request.QueryString.HasValue
                        ? context.Request.QueryString.Value
                        : null;

                    var protectedUrl =
                        urlEncryptionService.GetProtectedUrl(
                            controller,
                            action,
                            query);

                    // PathBase: site IIS madhe /AppName khali asel tar
                    // redirect /AppName/p/{token} asava lagto.
                    context.Response.Redirect(
                        context.Request.PathBase + protectedUrl);
                    return;
                }
            }

            await _next(context);
        }

        private static bool IsExcludedPath(string path)
        {
            return
                // Organisation Selection pages
                path.StartsWith(
                    "/Organisation",
                    StringComparison.OrdinalIgnoreCase) ||

                // Login and logout
                path.Equals(
                    "/Account/Login",
                    StringComparison.OrdinalIgnoreCase) ||

                path.Equals(
                    "/Account/Logout",
                    StringComparison.OrdinalIgnoreCase) ||

                path.Equals(
                    "/Home/Error",
                    StringComparison.OrdinalIgnoreCase) ||

                // Account AJAX endpoints
                path.Equals(
                    "/Account/ClaimTab",
                    StringComparison.OrdinalIgnoreCase) ||

                path.Equals(
                    "/Account/CheckTab",
                    StringComparison.OrdinalIgnoreCase) ||

                path.Equals(
                    "/Account/TransferTab",
                    StringComparison.OrdinalIgnoreCase) ||

                // House Keeping AJAX endpoints
                path.Equals(
                    "/HouseKeeping/GetBranches",
                    StringComparison.OrdinalIgnoreCase) ||

                path.Equals(
                    "/HouseKeeping/RemoveBranch",
                    StringComparison.OrdinalIgnoreCase) ||

                path.Equals(
                    "/HouseKeeping/RemoveAll",
                    StringComparison.OrdinalIgnoreCase) ||

                // Root
                path.Equals(
                    "/",
                    StringComparison.OrdinalIgnoreCase) ||

                // Static files
                path.StartsWith(
                    "/css/",
                    StringComparison.OrdinalIgnoreCase) ||

                path.StartsWith(
                    "/js/",
                    StringComparison.OrdinalIgnoreCase) ||

                path.StartsWith(
                    "/images/",
                    StringComparison.OrdinalIgnoreCase) ||

                path.StartsWith(
                    "/lib/",
                    StringComparison.OrdinalIgnoreCase) ||

                path.StartsWith(
                    "/favicon",
                    StringComparison.OrdinalIgnoreCase) ||

                path.StartsWith(
                    "/.well-known/",
                    StringComparison.OrdinalIgnoreCase) ||

                // Static files with extensions
                (!path.StartsWith(
                    "/p/",
                    StringComparison.OrdinalIgnoreCase)
                 && path.Contains('.'));
        }

        private static bool LooksLikeMvcPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path) ||
                path == "/")
            {
                return false;
            }

            if (path.StartsWith(
                "/api/",
                StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return !path.Contains('.');
        }

        private static bool IsSafeSegment(string value)
        {
            return !string.IsNullOrWhiteSpace(value) &&
                value.All(c =>
                    char.IsLetterOrDigit(c) ||
                    c == '_' ||
                    c == '-');
        }
    }
}