namespace SahayataNidhi.Services;

public interface ISmsSender
{
    // Added optional templateId for DLT compliance
    Task SendSmsAsync(string mobileNumber, string message, string? templateId = null);
}