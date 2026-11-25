namespace SahayataNidhi.Models
{
    public class CscPaymentOptions
    {
        public string MerchantId { get; set; } = string.Empty;
        public string MerchantName { get; set; } = string.Empty;
        public string PublicKey { get; set; } = string.Empty;
        public string PrivateKey { get; set; } = string.Empty;
        public string PayUrl { get; set; } = string.Empty;
        public string ApiUrl { get; set; } = string.Empty;

        // 🌟 NEW: Separate Gateway Callback from Frontend Redirects
        public string GatewayCallbackUrl { get; set; } = "http://localhost:5004/api/payment/response";
        public string FrontendSuccessUrl { get; set; } = "http://localhost:5004/user/acknowledge";
        public string FrontendFailureUrl { get; set; } = "http://localhost:5004/user/payment-failed";

        public string ProductId { get; set; } = "8489823823";
        public string ProductName { get; set; } = string.Empty;
        public string ProductAmount { get; set; } = "60";
        public string TestCscId { get; set; } = "500100100014";
    }
}