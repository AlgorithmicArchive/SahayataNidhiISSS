using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using SahayataNidhi.Models.Entities;

namespace SahayataNidhi.Helpers
{
    public static class SmsSettingsExtensions
    {
        /// <summary>
        /// Returns the template body for the given action (e.g. "otp", "ack", "body").
        /// Falls back to the first template if no match, or empty string if none.
        /// </summary>
        public static string GetTemplateBody(this Smssettings settings, string action = "body")
        {
            if (settings == null || string.IsNullOrWhiteSpace(settings.Templates))
                return string.Empty;

            List<SmsTemplateConfig> templates;
            try
            {
                templates = JsonConvert.DeserializeObject<List<SmsTemplateConfig>>(settings.Templates)
                            ?? new List<SmsTemplateConfig>();
            }
            catch
            {
                return string.Empty;
            }

            return templates.FirstOrDefault(t =>
                       string.Equals(t.Action, action, StringComparison.OrdinalIgnoreCase))?.Template
                   ?? templates.FirstOrDefault()?.Template
                   ?? string.Empty;
        }
    }
}