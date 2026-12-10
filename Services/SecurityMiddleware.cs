using System.Security.Cryptography;

public class SecurityMiddleware(RequestDelegate next, IConfiguration config)
{
    private readonly RequestDelegate _next = next;
    private readonly IConfiguration _config = config;

    public async Task InvokeAsync(HttpContext context)
    {
        // 1. Host Header Injection protection
        var allowedHosts = _config.GetSection("AllowedHosts").Get<string[]>()
            ?? new[] { "10.148.2.25", "localhost" };

        var requestHost = context.Request.Host.Host;
        if (!allowedHosts.Contains(requestHost, StringComparer.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = 400;
            await context.Response.WriteAsync("Invalid Host header");
            return;
        }

        // 2. Security Headers
        context.Response.Headers["X-Frame-Options"] = "DENY";
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        context.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
        context.Response.Headers["Permissions-Policy"] =
            "accelerometer=(), camera=(), geolocation=(), gyroscope=(), magnetometer=(), microphone=(), payment=(), usb=()";

        // 3. CSP - Hardened with nonce
        var stagingHost = _config["StagingHost"] ?? "10.148.2.25";
        var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
        context.Items["CspNonce"] = nonce;

        var env = context.RequestServices.GetRequiredService<IHostEnvironment>();
        var isDev = env.IsDevelopment();

        var scriptSrc = isDev
            ? $"script-src 'nonce-{nonce}' 'strict-dynamic' 'self' 'unsafe-eval' http://localhost:5004 https://translate.google.com https://translate.googleapis.com; "
            : $"script-src 'nonce-{nonce}' 'strict-dynamic' 'wasm-unsafe-eval' https://translate.google.com https://translate.googleapis.com; ";

        var styleSrc = "style-src 'self' 'unsafe-inline' https://www.gstatic.com; ";

        var imgSrc = "img-src 'self' data: blob: https://fonts.gstatic.com https://www.google.com https://www.gstatic.com https://translate.googleapis.com; ";

        var connectSrc = isDev
            ? $"connect-src 'self' http://localhost:5004 ws://localhost:5004 wss://localhost:5004 https://translate.googleapis.com https://localhost:8000 http://localhost:8000; "
            : $"connect-src 'self' http://{stagingHost} https://translate.googleapis.com https://localhost:8000 http://localhost:8000; ";

        // Form-action is config-driven so it stays in lockstep with
        // CscPaymentOptions.PayUrl — no more silent CSP blocks after a
        // gateway domain change.
        //
        // Expected appsettings.json shape:
        //   "ContentSecurityPolicy": {
        //     "FormActionAllowedOrigins": [
        //       "'self'",
        //       "https://wallet.csccloud.in"
        //     ]
        //   }
        //
        // Note: bridge.csccloud.in is used server-side only (BridgePgService),
        // so it never appears in a browser form submission and does not need
        // to be listed here.
        var formActionOrigins = _config
            .GetSection("ContentSecurityPolicy:FormActionAllowedOrigins")
            .Get<string[]>()
            ?? new[] { "'self'", "https://wallet.csccloud.in" };

        var formActionDirective =
            $"form-action {string.Join(" ", formActionOrigins)};";

        context.Response.Headers.ContentSecurityPolicy =
            "default-src 'self'; " +
            scriptSrc +
            styleSrc +
            imgSrc +
            "font-src 'self'; " +
            connectSrc +
            "frame-ancestors 'none'; " +
            "base-uri 'self'; " +
            formActionDirective;

        // 4. Block standalone OPTIONS
        if (context.Request.Method == "OPTIONS" && !context.Request.Headers.ContainsKey("Origin"))
        {
            context.Response.StatusCode = 405;
            return;
        }

        // 5. Remove server fingerprinting.
        context.Response.OnStarting(() =>
        {
            context.Response.Headers.Remove("Server");
            context.Response.Headers.Remove("X-Powered-By");
            return Task.CompletedTask;
        });

        await _next(context);
    }
}