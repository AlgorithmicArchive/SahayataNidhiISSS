using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json.Linq;
using Npgsql;
using SahayataNidhi.Models.Entities;
using SendEmails;

namespace SahayataNidhi.Services;

public class NotificationRequest
{
    public int ServiceId { get; set; }
    public string Action { get; set; } = "";
    public JObject FormDetails { get; set; } = new JObject();
    public JArray? ApplicationWorkflow { get; set; }
    public string ReferenceNumber { get; set; } = "";
    public string ActionTaken { get; set; } = "";
    public string OfficerRole { get; set; } = "";
    public string OfficerArea { get; set; } = "";
    public int? ActingOfficerUserId { get; set; }
    public byte[]? AttachmentData { get; set; }
    public string? AttachmentName { get; set; }
}

internal class NotificationTarget
{
    public string Name { get; set; } = "";
    public string Email { get; set; } = "";
    public string Mobile { get; set; } = "";
    public string RecipientType { get; set; } = "";
}

public class NotificationDispatcher(
    SwdjkContext dbcontext,
    ILogger<NotificationDispatcher> logger,
    IReferenceDataService referenceData,
    IBackgroundTaskQueue taskQueue,
    IServiceScopeFactory scopeFactory) : INotificationDispatcher
{
    public async Task DispatchAsync(NotificationRequest request)
    {
        try
        {
            var service = await dbcontext.Services.AsNoTracking()
                .FirstOrDefaultAsync(s => s.Serviceid == request.ServiceId);

            if (service == null || string.IsNullOrWhiteSpace(service.Notificationconfig))
            {
                Log($"No notification rule for service {request.ServiceId}/{request.Action}; skipping.", request);
                return;
            }

            JObject rules;
            try { rules = JObject.Parse(service.Notificationconfig!); }
            catch (Exception ex) { logger.LogError(ex, "Invalid notificationconfig for service {Svc}", request.ServiceId); return; }

            var rawRule = rules[request.Action] ?? rules["OfficerAction"];
            if (rawRule == null || rawRule.Type == JTokenType.Null)
            {
                Log($"No rule configured for action '{request.Action}'; skipping.", request);
                return;
            }

            string serviceName = service.Servicename ?? "";
            var (emailEntries, smsEntries) = NormalizeRule((JObject)rawRule);

            // --- EMAIL ---
            foreach (var entry in emailEntries)
            {
                if (entry["enabled"]?.Value<bool>() == false) continue;

                var targets = await ResolveRecipientsAsync(request, entry["recipients"] as JArray, entry["recipientFields"] as JObject);
                string subject = Render(entry["subject"]?.ToString() ?? $"{serviceName} - {request.ReferenceNumber}", request, serviceName, null);
                string html = Render(entry["template"]?.ToString() ?? "", request, serviceName, null);
                if (string.IsNullOrWhiteSpace(html)) continue;

                string label = entry["name"]?.ToString() ?? "(unnamed)";
                if (targets.Count == 0)
                {
                    logger.LogWarning("NOTIFY: Email entry '{Label}' for {Action}/{Ref} resolved 0 recipients.",
                        label, request.Action, request.ReferenceNumber);
                    continue;
                }

                int queued = 0;
                foreach (var target in targets)
                {
                    if (string.IsNullOrWhiteSpace(target.Email))
                    {
                        logger.LogWarning("NOTIFY: Email target '{Name}' has no email address; skipped.", target.Name);
                        continue;
                    }
                    string to = target.Email, name = target.Name;
                    byte[]? attach = request.AttachmentData; string? attachName = request.AttachmentName;
                    string capturedSubject = subject, capturedHtml = html;

                    taskQueue.QueueBackgroundWorkItem(async _ =>
                    {
                        try
                        {
                            using var scope = scopeFactory.CreateScope();
                            var sender = scope.ServiceProvider.GetRequiredService<IEmailSender>();
                            if (attach != null && attach.Length > 0)
                                await sender.SendEmailWithAttachments(to, capturedSubject, capturedHtml, attach, attachName!);
                            else
                                await sender.SendEmail(to, capturedSubject, capturedHtml);
                        }
                        catch (Exception ex) { logger.LogError(ex, "Email dispatch failed for {Ref} -> {To}", request.ReferenceNumber, to); }
                    });
                    Log($"Queued email '{label}' for {request.Action} -> {name} <{to}>", request);
                    queued++;
                }
                if (queued == 0)
                    logger.LogWarning("NOTIFY: Email entry '{Label}' for {Action}/{Ref} queued 0 sendable targets.",
                        label, request.Action, request.ReferenceNumber);
            }

            // --- SMS ---
            foreach (var entry in smsEntries)
            {
                if (entry["enabled"]?.Value<bool>() == false) continue;

                string text = StripHtml(Render(entry["template"]?.ToString() ?? "", request, serviceName, null));
                if (string.IsNullOrWhiteSpace(text)) continue;
                string? templateId = entry["templateId"]?.ToString();

                var targets = await ResolveRecipientsAsync(request, entry["recipients"] as JArray, entry["recipientFields"] as JObject);

                string label = entry["name"]?.ToString() ?? "(unnamed)";
                if (targets.Count == 0)
                {
                    logger.LogWarning("NOTIFY: SMS entry '{Label}' for {Action}/{Ref} resolved 0 recipients.",
                        label, request.Action, request.ReferenceNumber);
                    continue;
                }

                int queued = 0;
                foreach (var target in targets)
                {
                    if (string.IsNullOrWhiteSpace(target.Mobile))
                    {
                        logger.LogWarning("NOTIFY: SMS target '{Name}' has no mobile number; skipped.", target.Name);
                        continue;
                    }
                    string to = target.Mobile, name = target.Name, capturedText = text;
                    string? capturedTemplateId = templateId;

                    taskQueue.QueueBackgroundWorkItem(async _ =>
                    {
                        try
                        {
                            using var scope = scopeFactory.CreateScope();
                            var sender = scope.ServiceProvider.GetRequiredService<ISmsSender>();
                            await sender.SendSmsAsync(to, capturedText, capturedTemplateId);
                        }
                        catch (Exception ex) { logger.LogError(ex, "SMS dispatch failed for {Ref} -> {To}", request.ReferenceNumber, to); }
                    });
                    Log($"Queued SMS '{label}' for {request.Action} -> {name} <{to}> (Template: {capturedTemplateId})", request);
                    queued++;
                }
                if (queued == 0)
                    logger.LogWarning("NOTIFY: SMS entry '{Label}' for {Action}/{Ref} queued 0 sendable targets.",
                        label, request.Action, request.ReferenceNumber);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Notification dispatch failed for request {Action}/{Ref}", request.Action, request.ReferenceNumber);
        }
    }

    private static (List<JObject> Email, List<JObject> Sms) NormalizeRule(JObject rule)
    {
        var emailList = new List<JObject>();
        var smsList = new List<JObject>();

        // Current shape: { email:[...], sms:[...] } — pass through verbatim.
        if (rule["email"] is JArray || rule["sms"] is JArray)
        {
            if (rule["email"] is JArray ea) emailList.AddRange(ea.OfType<JObject>());
            if (rule["sms"] is JArray sa) smsList.AddRange(sa.OfType<JObject>());
            return (emailList, smsList);
        }

        // Legacy shape: { channel:"Both", recipients:[...], email:{subject,template}, smsTemplate, smsTemplateId, ... }
        string channel = rule["channel"]?.ToString() ?? "Both";
        if (string.Equals(channel, "None", StringComparison.OrdinalIgnoreCase)) return (emailList, smsList);

        bool sendEmail = string.Equals(channel, "Email", StringComparison.OrdinalIgnoreCase) || string.Equals(channel, "Both", StringComparison.OrdinalIgnoreCase);
        bool sendSms = string.Equals(channel, "Sms", StringComparison.OrdinalIgnoreCase) || string.Equals(channel, "Both", StringComparison.OrdinalIgnoreCase);

        var recipients = rule["recipients"] as JArray ?? new JArray();
        var recipientFields = rule["recipientFields"] as JObject;

        if (sendEmail)
        {
            var emailObj = rule["email"] as JObject;
            string subject = emailObj?["subject"]?.ToString() ?? rule["emailSubject"]?.ToString() ?? "";
            string template = emailObj?["template"]?.ToString() ?? rule["emailTemplate"]?.ToString() ?? "";
            if (!string.IsNullOrWhiteSpace(template))
                emailList.Add(new JObject
                {
                    ["enabled"] = true,
                    ["recipients"] = recipients,
                    ["recipientFields"] = recipientFields,
                    ["subject"] = subject,
                    ["template"] = template
                });
        }

        if (sendSms)
        {
            string smsTemplate = rule["smsTemplate"]?.ToString() ?? "";
            if (!string.IsNullOrWhiteSpace(smsTemplate))
                smsList.Add(new JObject
                {
                    ["enabled"] = true,
                    ["recipients"] = recipients,
                    ["recipientFields"] = recipientFields,
                    ["template"] = smsTemplate,
                    ["templateId"] = rule["smsTemplateId"]?.ToString()
                });
        }

        return (emailList, smsList);
    }

    private async Task<List<NotificationTarget>> ResolveRecipientsAsync(NotificationRequest request, JArray? recipients, JObject? recipientFields)
    {
        var targets = new List<NotificationTarget>();

        string citizenEmailField = recipientFields?["citizenEmail"]?.ToString() ?? "";
        string citizenMobileField = recipientFields?["citizenMobile"]?.ToString() ?? "";

        foreach (var recipientToken in recipients ?? new JArray())
        {
            var recipient = (JObject?)recipientToken;
            string type = recipient?["type"]?.ToString() ?? "";

            switch (type)
            {
                case "Citizen":
                    targets.Add(new NotificationTarget
                    {
                        Name = referenceData.GetFieldValue("ApplicantName", request.FormDetails),
                        Email = ResolveCitizenField(request.FormDetails, citizenEmailField, "Email", "CitizenEmail", "ApplicantEmail", "EmailAddress"),
                        Mobile = ResolveCitizenField(request.FormDetails, citizenMobileField, "MobileNumber", "Mobile", "CitizenMobile", "Phone", "PhoneNumber"),
                        RecipientType = "Citizen"
                    });
                    break;

                case "ActingOfficer":
                    if (request.ActingOfficerUserId is int actingId)
                    {
                        var acting = await dbcontext.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Userid == actingId);
                        if (acting != null)
                            targets.Add(new NotificationTarget
                            {
                                Name = acting.Name ?? "",
                                Email = acting.Email ?? "",
                                Mobile = acting.Mobilenumber ?? "",
                                RecipientType = "Officer"
                            });
                    }
                    break;

                case "WorkflowStep":
                    int step = recipient?["step"]?.Value<int?>() ?? -1;
                    if (step < 0 || request.ApplicationWorkflow == null) break;

                    var workflowSteps = request.ApplicationWorkflow.OfType<JObject>().ToList();
                    JObject? stepObj =
                        // Preferred: match by explicit `step` property on the workflow item.
                        workflowSteps.FirstOrDefault(s => s["step"]?.Value<int?>() == step)
                        // Fallback 1: step is a 0-based array index.
                        ?? (step < workflowSteps.Count ? workflowSteps[step] : null)
                        // Fallback 2: step is a 1-based ordinal.
                        ?? (step - 1 >= 0 && step - 1 < workflowSteps.Count ? workflowSteps[step - 1] : null);

                    if (stepObj == null)
                    {
                        logger.LogWarning("NOTIFY: WorkflowStep {Step} could not be resolved for {Ref} (workflow count={Count}).",
                            step, request.ReferenceNumber, workflowSteps.Count);
                        break;
                    }

                    string designation = stepObj["designation"]?.ToString() ?? "";
                    string accessLevel = stepObj["accessLevel"]?.ToString() ?? "";
                    if (string.IsNullOrWhiteSpace(designation)) break;

                    int? accessCode = ResolveAccessCode(accessLevel, request.FormDetails);
                    var officers = await FindOfficersAsync(designation, accessLevel, accessCode);
                    if (officers.Count == 0)
                        logger.LogWarning("NOTIFY: No officers found for designation='{Designation}' level='{Level}' code={Code} (step {Step}).",
                            designation, accessLevel, accessCode, step);

                    foreach (var o in officers)
                        targets.Add(new NotificationTarget
                        {
                            Name = o.Name ?? designation,
                            Email = o.Email ?? "",
                            Mobile = o.MobileNumber ?? "",
                            RecipientType = "WorkflowStep"
                        });
                    break;
            }
        }
        return targets;
    }

    /// <summary>
    /// Resolves a citizen contact value by trying the explicitly configured field
    /// first, then falling back to a list of common field names.
    /// </summary>
    private string ResolveCitizenField(JObject formDetails, string configuredField, params string[] fallbacks)
    {
        if (!string.IsNullOrWhiteSpace(configuredField))
        {
            var v = referenceData.GetFieldValue(configuredField, formDetails);
            if (!string.IsNullOrWhiteSpace(v)) return v;
        }
        foreach (var name in fallbacks)
        {
            var v = referenceData.GetFieldValue(name, formDetails);
            if (!string.IsNullOrWhiteSpace(v)) return v;
        }
        return "";
    }

    private int? ResolveAccessCode(string accessLevel, JObject formDetails)
    {
        switch (accessLevel)
        {
            case "Tehsil": return ParseInt(referenceData.GetFieldValue("Tehsil", formDetails));
            case "District": return ParseInt(referenceData.GetFieldValue("District", formDetails));
            case "Division":
                int districtId = ParseInt(referenceData.GetFieldValue("District", formDetails)) ?? -1;
                var district = districtId > 0 ? dbcontext.District.AsNoTracking().FirstOrDefault(d => d.Districtid == districtId) : null;
                return district?.Division;
            case "State":
            default: return null;
        }
    }

    private async Task<List<OfficerDetailsModal>> FindOfficersAsync(string designation, string accessLevel, int? accessCode)
    {
        const string sql = @"
            SELECT u.userid AS ""UserId"", u.name AS ""Name"", u.email AS ""Email"", u.mobilenumber AS ""MobileNumber""
            FROM users u
            WHERE u.usertype = 'Officer'
              AND u.additionaldetails ->> 'Role' = @role
              AND u.additionaldetails ->> 'AccessLevel' = @level
              AND (@code IS NULL OR (u.additionaldetails ->> 'AccessCode')::int = @code)";

        return await dbcontext.Database.SqlQueryRaw<OfficerDetailsModal>(
            sql,
            new NpgsqlParameter("@role", designation),
            new NpgsqlParameter("@level", accessLevel),
            new NpgsqlParameter("@code", (object?)accessCode ?? DBNull.Value) { IsNullable = true })
            .ToListAsync();
    }

    private static int? ParseInt(string value) => int.TryParse(value, out int n) ? n : (int?)null;

    private string Render(string template, NotificationRequest request, string serviceName, Dictionary<string, string>? extra)
    {
        if (string.IsNullOrWhiteSpace(template)) return template;

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            // Built-ins first so they always win over identically named form fields.
            ["Date"] = DateTime.Now.ToString("dd MMM yyyy, hh:mm tt"),
            ["ApplicantName"] = referenceData.GetFieldValue("ApplicantName", request.FormDetails),
            ["ServiceName"] = serviceName,
            ["ReferenceNumber"] = request.ReferenceNumber,
            ["OfficerRole"] = request.OfficerRole,
            ["OfficerArea"] = request.OfficerArea,
            ["ActionTaken"] = string.IsNullOrEmpty(request.ActionTaken) ? request.Action : request.ActionTaken,
        };

        foreach (var field in EnumerateFormFields(request.FormDetails))
            values.TryAdd(field.Key, field.Value);
        if (extra != null)
            foreach (var kv in extra)
                values.TryAdd(kv.Key, kv.Value);

        string result = template;
        foreach (var kv in values)
            result = result.Replace($"{{{kv.Key}}}", kv.Value, StringComparison.OrdinalIgnoreCase);
        return result;
    }

    private static IEnumerable<KeyValuePair<string, string>> EnumerateFormFields(JObject formDetails)
    {
        foreach (var section in formDetails)
        {
            if (section.Value is JArray fields)
            {
                foreach (var field in fields)
                {
                    string? name = field["name"]?.ToString();
                    if (!string.IsNullOrEmpty(name)) yield return new KeyValuePair<string, string>(name, field["value"]?.ToString() ?? "");
                }
            }
        }
    }

    private static string StripHtml(string input) => Regex.Replace(input, "<[^>]*>", " ").Replace("&nbsp;", " ");

    private void Log(string message, NotificationRequest request) =>
        logger.LogInformation("NOTIFY: {Message} [svc={Svc}, action={Action}, ref={Ref}]", message, request.ServiceId, request.Action, request.ReferenceNumber);
}