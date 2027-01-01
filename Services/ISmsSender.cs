using System.Threading.Tasks;

namespace SahayataNidhi.Services;

public interface ISmsSender
{
    /// <summary>
    /// Sends a standard SMS message.
    /// </summary>
    /// <param name="mobileNumber">The recipient's mobile number.</param>
    /// <param name="message">The text content of the message.</param>
    /// <param name="templateId">Optional DLT Template ID for compliance.</param>
    /// <returns>True if the SMS was successfully dispatched, false otherwise.</returns>
    Task<bool> SendSmsAsync(string mobileNumber, string message, string? templateId = null);

    /// <summary>
    /// Sends an SMS using a pre-registered DLT template with variables.
    /// </summary>
    /// <param name="mobileNumber">The recipient's mobile number.</param>
    /// <param name="templateId">The registered DLT Template ID.</param>
    /// <param name="variables">The variables to replace in the template (e.g., var1, var2).</param>
    /// <returns>True if the SMS was successfully dispatched, false otherwise.</returns>
    Task<bool> SendTemplateSmsAsync(string mobileNumber, string templateId, params string[] variables);
}