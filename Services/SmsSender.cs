using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using EncryptionHelper;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SahayataNidhi.Helpers;
using SahayataNidhi.Models.Entities;
using SahayataNidhi.Services;

namespace SahayataNidhi.Services;

public class SmsSender(
    ILogger<SmsSender> logger,
    SwdjkContext dbcontext,
    IHttpClientFactory httpClientFactory,
    IEncryptionService encryptionService,
    IConfiguration configuration) : ISmsSender
{
    private readonly ILogger<SmsSender> _logger = logger;
    private readonly SwdjkContext _dbcontext = dbcontext;
    private readonly IHttpClientFactory _httpClientFactory = httpClientFactory;
    private readonly IEncryptionService _encryptionService = encryptionService;
    private readonly IConfiguration _configuration = configuration;

    public Task<bool> SendSmsAsync(string to, string message, string? templateId = null)
        => SendCoreAsync(to, message, templateId, Array.Empty<string>());

    public Task<bool> SendTemplateSmsAsync(string to, string templateId, params string[] variables)
        => SendCoreAsync(to, message: null, templateId, variables);

    private async Task<bool> SendCoreAsync(string to, string? message, string? templateId, string[] variables)
    {
        var sms = await _dbcontext.Smssettings.AsNoTracking().FirstOrDefaultAsync();
        if (sms == null)
        {
            _logger.LogInformation("SMS: No provider configured; skipping send to {To}", to);
            return true;
        }
        if (sms.Enabled != true)
        {
            _logger.LogInformation("SMS: Provider '{Provider}' disabled; simulated send to {To}", sms.Providername, to);
            return true;
        }

        try
        {
            // Route on the integration type selected in the Designer (providertype),
            // not the free-text display name (providername).
            if (string.Equals(sms.Providertype, "MobileSeva", StringComparison.OrdinalIgnoreCase))
            {
                return await SendMobileSevaAsync(sms, to, message, templateId);
            }

            return await SendGenericAsync(sms, to, message, templateId, variables);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "SMS: Send failed to {To}", to);
            return false;
        }
    }

    private async Task<bool> SendMobileSevaAsync(Smssettings sms, string to, string? message, string? templateId)
    {
        string username = sms.Username ?? "";
        string password = string.IsNullOrEmpty(sms.Password)
            ? ""
            : _encryptionService.Decrypt(sms.Password, _configuration["Encryption:Key"]!);
        string senderId = sms.Senderid ?? "";
        string secureKey = string.IsNullOrEmpty(sms.Apikey)
            ? ""
            : _encryptionService.Decrypt(sms.Apikey, _configuration["Encryption:Key"]!);

        // The DLT template id is supplied per-service by the NotificationDispatcher.
        string currentTemplateId = templateId ?? "";
        string content = (message ?? "").Trim();

        // Mobile Seva strictly requires SHA1 for password and SHA512 for the composite request key
        string encryptedPassword = ComputeHash(password, "SHA1");
        string requestKey = ComputeHash($"{username}{senderId}{content}{secureKey}", "SHA512");

        var values = new Dictionary<string, string>
        {
            { "username", username },
            { "password", encryptedPassword },
            { "senderid", senderId },
            { "content", content },
            { "key", requestKey },
            { "templateid", currentTemplateId },
            { "smsservicetype", "transactional" },
            { "mobileno", to.Trim() }
        };

        string url = string.IsNullOrWhiteSpace(sms.Apiurl)
            ? "https://msdgweb.mgov.gov.in/esms/sendsmsrequestDLT"
            : sms.Apiurl;

        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new FormUrlEncodedContent(values)
        };

        return await ExecuteRequestAsync(sms, to, request, templateId);
    }

    private async Task<bool> SendGenericAsync(Smssettings sms, string to, string? message, string? templateId, string[] variables)
    {
        if (string.IsNullOrWhiteSpace(sms.Apiurl))
        {
            _logger.LogWarning("SMS: Provider '{Provider}' enabled but ApiUrl is empty.", sms.Providername);
            return false;
        }

        string apikey = string.IsNullOrEmpty(sms.Apikey)
            ? ""
            : _encryptionService.Decrypt(sms.Apikey, _configuration["Encryption:Key"]!);

        string senderId = sms.Senderid ?? "";
        string method = string.IsNullOrWhiteSpace(sms.Httpmethod) ? "POST" : sms.Httpmethod.ToUpperInvariant();
        string url = Replace(sms.Apiurl, to, message, senderId, apikey, templateId, variables);

        var request = new HttpRequestMessage(new HttpMethod(method), url);

        if (string.Equals(sms.Keylocation, "header", StringComparison.OrdinalIgnoreCase))
        {
            request.Headers.TryAddWithoutValidation(sms.Keyname ?? "authkey", apikey);
        }

        // FIX: forward BOTH the rendered message body and the templateId.
        // Previously the message was discarded whenever a templateId was set, so
        // any provider that reads `message`/`content` received nothing, and the
        // template path emitted a `templateid` with zero variables.
        if (method != "GET")
        {
            var body = new StringBuilder();
            body.Append("mobile=").Append(Uri.EscapeDataString(to));
            body.Append("&message=").Append(Uri.EscapeDataString(message ?? ""));
            body.Append("&sender=").Append(Uri.EscapeDataString(senderId));
            body.Append("&key=").Append(Uri.EscapeDataString(apikey));

            if (!string.IsNullOrWhiteSpace(templateId))
                body.Append("&templateid=").Append(Uri.EscapeDataString(templateId));

            for (int i = 0; i < variables.Length; i++)
                body.Append("&var").Append(i + 1).Append('=').Append(Uri.EscapeDataString(variables[i] ?? ""));

            request.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body.ToString()));
            request.Content.Headers.TryAddWithoutValidation("Content-Type", "application/x-www-form-urlencoded");
        }

        return await ExecuteRequestAsync(sms, to, request, templateId);
    }
    private async Task<bool> ExecuteRequestAsync(Smssettings sms, string to, HttpRequestMessage request, string? templateId)
    {
        _logger.LogInformation(
            "SMS: Sending to {To} via {Provider} -> {Method} {Url} [template={TemplateId}]",
            to, sms.Providername, request.Method, SanitizeUrl(request.RequestUri?.ToString() ?? ""), templateId ?? "-");

        var client = _httpClientFactory.CreateClient("SmsSender");
        client.Timeout = TimeSpan.FromSeconds(30);

        using var response = await client.SendAsync(request);
        string responseBody = await response.Content.ReadAsStringAsync();

        bool ok = response.IsSuccessStatusCode;
        if (!string.IsNullOrWhiteSpace(sms.Successindicator))
        {
            var indicator = sms.Successindicator.Trim();
            bool contains = responseBody.Contains(indicator, StringComparison.OrdinalIgnoreCase);
            ok = ok && contains;
            _logger.LogInformation("SMS: Provider response matched success indicator '{Indicator}': {Matched}", indicator, contains);
        }

        if (!ok)
        {
            _logger.LogWarning("SMS: Provider returned {StatusCode}: {Body}", (int)response.StatusCode, Truncate(responseBody, 500));
        }

        return ok;
    }

    private static string Replace(string template, string to, string? message, string senderId, string apikey, string? templateId, string[] variables)
    {
        string result = template
            .Replace("{to}", Uri.EscapeDataString(to))
            .Replace("{message}", Uri.EscapeDataString(message ?? ""))
            .Replace("{senderid}", Uri.EscapeDataString(senderId))
            .Replace("{apikey}", Uri.EscapeDataString(apikey))
            .Replace("{templateid}", Uri.EscapeDataString(templateId ?? ""));

        for (int i = 0; i < variables.Length; i++)
            result = result.Replace($"{{var{i + 1}}}", Uri.EscapeDataString(variables[i] ?? ""));

        return result;
    }

    private static string SanitizeUrl(string? url)
    {
        if (string.IsNullOrEmpty(url)) return "";
        try
        {
            var uri = new Uri(url);
            if (string.IsNullOrEmpty(uri.Query)) return url;
            var q = string.Join("&", uri.Query.TrimStart('?').Split('&')
                .Select(p => p.Split('=', 2) is var kv && kv.Length == 2 && IsSensitive(kv[0]) ? kv[0] + "=***" : p));
            return uri.GetLeftPart(UriPartial.Path) + "?" + q;
        }
        catch { return url; }
    }

    private static bool IsSensitive(string key) =>
        key.Contains("key", StringComparison.OrdinalIgnoreCase) ||
        key.Contains("auth", StringComparison.OrdinalIgnoreCase) ||
        key.Contains("token", StringComparison.OrdinalIgnoreCase) ||
        key.Contains("pass", StringComparison.OrdinalIgnoreCase);

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max] + "…";

    private static string ComputeHash(string input, string algorithm)
    {
        using var hash = algorithm.ToUpperInvariant() switch
        {
            "SHA1" => (HashAlgorithm)SHA1.Create(),
            "SHA512" => (HashAlgorithm)SHA512.Create(),
            _ => throw new ArgumentException($"Unsupported hash algorithm: {algorithm}")
        };

        byte[] inputBytes = Encoding.UTF8.GetBytes(input);
        byte[] hashBytes = hash.ComputeHash(inputBytes);

        var result = new StringBuilder(hashBytes.Length * 2);
        foreach (byte value in hashBytes)
            result.Append(value.ToString("x2"));

        return result.ToString();
    }
}