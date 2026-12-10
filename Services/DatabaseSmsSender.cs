using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SahayataNidhi.Models.Entities;

namespace SahayataNidhi.Services;

public class DatabaseSmsSender : ISmsSender
{
    private readonly SwdjkContext _dbContext;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<DatabaseSmsSender> _logger;

    public DatabaseSmsSender(SwdjkContext dbContext, IHttpClientFactory httpClientFactory, ILogger<DatabaseSmsSender> logger)
    {
        _dbContext = dbContext;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public async Task SendSmsAsync(string mobileNumber, string message, string? templateId = null)
    {
        var settings = await _dbContext.Smssettings.AsNoTracking().FirstOrDefaultAsync(s => s.Enabled == true);
        if (settings == null)
        {
            _logger.LogWarning("No enabled SMS settings found. SMS skipped.");
            return;
        }

        try
        {
            using var client = _httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(15);
            HttpResponseMessage response;

            if (string.Equals(settings.Providertype, "MobileSeva", StringComparison.OrdinalIgnoreCase))
            {
                response = await SendViaMobileSevaAsync(client, settings, mobileNumber, message, templateId);
            }
            else
            {
                response = await SendViaGenericProviderAsync(client, settings, mobileNumber, message, templateId);
            }

            string responseBody = await response.Content.ReadAsStringAsync();

            if (!string.IsNullOrWhiteSpace(settings.Successindicator) &&
                responseBody.Contains(settings.Successindicator, StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogInformation("SMS sent successfully to {Mobile}. Response: {Response}", mobileNumber, responseBody);
            }
            else
            {
                _logger.LogWarning("SMS provider indicated failure for {Mobile}. Response: {Response}", mobileNumber, responseBody);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Critical failure sending SMS to {Mobile}", mobileNumber);
        }
    }

    private async Task<HttpResponseMessage> SendViaMobileSevaAsync(HttpClient client, Smssettings settings, string mobile, string message, string? templateId)
    {
        string encryptedPassword = ComputeHash(settings.Password ?? "", "SHA1");
        string requestKey = ComputeHash($"{settings.Username}{settings.Senderid}{message}{settings.Apikey}", "SHA512");

        var formData = new Dictionary<string, string>
        {
            { "username", settings.Username ?? "" },
            { "password", encryptedPassword },
            { "senderid", settings.Senderid ?? "" },
            { "content", message },
            { "key", requestKey },
            { "smsservicetype", "msg" },
            { "mobileno", mobile }
        };

        if (!string.IsNullOrWhiteSpace(templateId))
            formData.Add("templateid", templateId);

        var content = new FormUrlEncodedContent(formData);
        return await client.PostAsync(settings.Apiurl ?? "https://msdgweb.mgov.gov.in/esms/sendsmsrequestDLT", content);
    }

    private async Task<HttpResponseMessage> SendViaGenericProviderAsync(HttpClient client, Smssettings settings, string mobile, string message, string? templateId)
    {
        string escapedMessage = Uri.EscapeDataString(message);
        string resolvedUrl = settings.Apiurl?
            .Replace("{Mobile}", mobile)
            .Replace("{Message}", escapedMessage)
            .Replace("{SenderId}", settings.Senderid ?? "")
            .Replace("{ApiKey}", settings.Apikey ?? "")
            .Replace("{TemplateId}", templateId ?? "") ?? "";

        var request = new HttpRequestMessage(new HttpMethod(settings.Httpmethod ?? "GET"), resolvedUrl);

        if (string.Equals(settings.Httpmethod, "POST", StringComparison.OrdinalIgnoreCase))
        {
            // FIX: Build a standard form body instead of using the JSON Templates array
            var formData = new Dictionary<string, string>
            {
                { "mobile", mobile },
                { "message", message },
                { "sender", settings.Senderid ?? "" }
            };

            if (!string.IsNullOrWhiteSpace(templateId))
                formData.Add("templateid", templateId);

            request.Content = new FormUrlEncodedContent(formData);
        }

        if (string.Equals(settings.Keylocation, "Header", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(settings.Keyname))
        {
            request.Headers.Add(settings.Keyname, settings.Apikey);
        }

        return await client.SendAsync(request);
    }

    private static string ComputeHash(string input, string algorithm)
    {
        byte[] inputBytes = Encoding.UTF8.GetBytes(input);
        using HashAlgorithm hash = algorithm == "SHA1" ? SHA1.Create() : SHA512.Create();
        byte[] hashBytes = hash.ComputeHash(inputBytes);
        return BitConverter.ToString(hashBytes).Replace("-", "").ToLowerInvariant();
    }
}