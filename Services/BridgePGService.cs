using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using System.Xml;
using BridgePG;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SahayataNidhi.Models;

namespace SahayataNidhi.Services
{
    // Custom exception to bubble up CSC API terminal errors to the controller
    public class CscApiException : Exception
    {
        public string ResponseCode { get; }
        public CscApiException(string responseCode, string message) : base(message)
        {
            ResponseCode = responseCode;
        }
    }

    public class BridgePgService
    {
        private static readonly object _lock = new();
        private static readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(30) };
        private readonly CscPaymentOptions _o;
        private readonly ILogger<BridgePgService> _logger;

        public BridgePgService(
            IOptions<CscPaymentOptions> options,
            ILogger<BridgePgService> logger)
        {
            _o = options.Value;
            _logger = logger;
            // Production hosts from the CSC Bridge PG merchant configuration.
            ValidateHttps(_o.PayUrl, "wallet.csccloud.in");
            ValidateHttps(_o.ApiUrl, "bridge.csccloud.in");
            ValidateHttps(_o.GatewayCallbackUrl, "swdassistance.jk.gov.in");
            ValidateHttps(_o.FrontendSuccessUrl, "swdassistance.jk.gov.in");
            ValidateHttps(_o.FrontendFailureUrl, "swdassistance.jk.gov.in");
            if (new Uri(_o.GatewayCallbackUrl).AbsolutePath.TrimEnd('/') != "/api/payment/response" ||
                new Uri(_o.FrontendSuccessUrl).AbsolutePath.TrimEnd('/') != "/user/acknowledge" ||
                new Uri(_o.FrontendFailureUrl).AbsolutePath.TrimEnd('/') != "/user/payment-failed")
                throw new InvalidOperationException("Unexpected Social Welfare payment response URL.");
            if (!Regex.IsMatch(_o.MerchantId, @"\A[0-9]{5}\z") ||
                !Regex.IsMatch(_o.ProductId, @"\A[0-9]{10}\z"))
                throw new InvalidOperationException("Invalid production merchant/product ID.");
            if (string.IsNullOrWhiteSpace(_o.ProductName))
                throw new InvalidOperationException("Invalid product name.");
            if (_o.ProductName.Length > 32)
            {
                if (!string.Equals(_o.ProductName, "Soc-Sanction of Pension Under JK-ISSS", StringComparison.Ordinal))
                    throw new InvalidOperationException("Product name exceeds the documented 32-character limit.");
                _logger.LogWarning("Configured product name exceeds the Bridge PG v3.4 documented limit; confirm acceptance with CSC before going live.");
            }
            if (string.IsNullOrWhiteSpace(Base64Decode(_o.PrivateKey)) || string.IsNullOrWhiteSpace(Base64Decode(_o.PublicKey)))
                throw new InvalidOperationException("Bridge PG key configuration is incomplete.");
        }

        private static void ValidateHttps(string value, string? expectedHost = null)
        {
            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
                uri.IsLoopback || !string.IsNullOrEmpty(uri.UserInfo) ||
                (expectedHost != null && !string.Equals(uri.Host, expectedHost, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Invalid production HTTPS endpoint configuration.");
        }

        // FIX: SpecifyKind ensures PostgreSQL does not throw a UTC exception
        public static DateTime NowIst() =>
            DateTime.SpecifyKind(DateTime.UtcNow.AddHours(5).AddMinutes(30), DateTimeKind.Unspecified);

        public string CreatePgData(string cscId, string txnAmount, string merchantReceiptNo,
             string productId, string productName, string regNo, string param2, string param3,
             string param4, string serviceName, string cscShareAmount, string emailId,
             DateTime? transactionTime = null)
        {
            if (!Regex.IsMatch(cscId, @"\A[0-9]{12}\z") ||
                !Regex.IsMatch(merchantReceiptNo, @"\ASW[0-9]{21}\z") ||
                !decimal.TryParse(txnAmount, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) || amount <= 0)
                throw new InvalidOperationException("Invalid payment request.");
            if (productId != _o.ProductId || productName != _o.ProductName)
                throw new InvalidOperationException("Product is not the configured production product.");

            var fields = new List<KeyValuePair<string, string>>();
            void Add(string k, string v)
            {
                if (v == null || v.Any(c => char.IsControl(c) || "|<>\"'".Contains(c)))
                    throw new InvalidOperationException($"Invalid gateway parameter: {k}.");
                fields.Add(new KeyValuePair<string, string>(k, v));
            }

            string txnDateTime = (transactionTime ?? NowIst()).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

            Add("merchant_id", _o.MerchantId);
            Add("csc_id", cscId);
            Add("merchant_txn", merchantReceiptNo);
            Add("merchant_txn_date_time", txnDateTime);
            Add("product_id", productId);
            Add("product_name", productName);
            Add("txn_amount", txnAmount);
            Add("amount_parameter", "NA");
            Add("txn_mode", "D");
            Add("txn_type", "P");
            Add("merchant_receipt_no", merchantReceiptNo);
            Add("csc_share_amount", cscShareAmount);
            Add("pay_to_email", string.IsNullOrWhiteSpace(emailId) ? "NA" : emailId);
            Add("return_url", _o.GatewayCallbackUrl);
            Add("cancel_url", _o.GatewayCallbackUrl);
            Add("Currency", "INR");
            Add("Discount", "0");
            Add("param_1", regNo);
            Add("param_2", "");
            Add("param_3", "");
            Add("param_4", "");
            Add("bill_param", "Social Welfare");

            _logger.LogDebug("Building production CSC request {Txn}", merchantReceiptNo);

            var sb = new StringBuilder();
            foreach (var kv in fields)
                sb.Append(kv.Key).Append('=').Append(kv.Value).Append('|');

            string privateKey = Base64Decode(_o.PrivateKey);
            string publicKey = Base64Decode(_o.PublicKey);

            string encrypted;
            lock (_lock)
            {
                Crypto.privateKey = privateKey;
                Crypto.publicKey = publicKey;
                encrypted = Crypto.encrypt(sb.ToString(), Crypto.publicKey, Crypto.privateKey);
            }

            return encrypted;
        }

        public string CreatePayUrl()
        {
            var n = NowIst();
            long a = Convert.ToInt64(n.ToString("yyMMddHHmmss", CultureInfo.InvariantCulture)) * 883 + (1000 - 883);
            return _o.PayUrl.TrimEnd('/') + "/" + a.ToString(CultureInfo.InvariantCulture);
        }

        private static string Base64Decode(string s) =>
            Encoding.UTF8.GetString(Convert.FromBase64String(s));

        public Dictionary<string, string> DecryptResponse(string raw)
        {
            string privateKey = Base64Decode(_o.PrivateKey);
            string publicKey = Base64Decode(_o.PublicKey);

            string plain;
            lock (_lock)
            {
                Crypto.privateKey = privateKey;
                Crypto.publicKey = publicKey;
                plain = Crypto.decrypt(raw, privateKey, publicKey, true);
            }

            return ParsePipeResponse(plain);
        }

        public static Dictionary<string, string> ParsePipeResponse(string plain)
        {
            if (string.IsNullOrWhiteSpace(plain))
                throw new InvalidOperationException("Empty gateway response.");
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in plain.Split('|', StringSplitOptions.RemoveEmptyEntries))
            {
                int i = pair.IndexOf('=');
                if (i <= 0 || !d.TryAdd(pair.Substring(0, i).Trim(), pair.Substring(i + 1).Trim()))
                    throw new InvalidOperationException("Malformed or duplicate gateway response field.");
            }
            return d;
        }

        public string TransactionStatus(string merchantTxn, string cscTxn = "N") =>
            TransactionStatusAsync(merchantTxn, cscTxn, CancellationToken.None).GetAwaiter().GetResult();

        public async Task<string> TransactionStatusAsync(string merchantTxn, string cscTxn = "N",
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(merchantTxn) || merchantTxn.Length > 50 ||
                merchantTxn.Any(c => char.IsControl(c) || "|=<>\"'".Contains(c)) ||
                string.IsNullOrWhiteSpace(cscTxn) || cscTxn.Any(c => char.IsControl(c) || "|=<>\"'".Contains(c)))
                throw new InvalidOperationException("Invalid transaction status query.");

            string data = $"merchant_id={_o.MerchantId}|merchant_txn={merchantTxn}|csc_txn={cscTxn}|";

            string privateKey = Base64Decode(_o.PrivateKey);
            string publicKey = Base64Decode(_o.PublicKey);

            string requestData;
            lock (_lock)
            {
                Crypto.privateKey = privateKey;
                Crypto.publicKey = publicKey;
                requestData = Crypto.encrypt(data, Crypto.publicKey, Crypto.privateKey);
            }

            var req = new System.Xml.XmlDocument();
            var docNode = req.CreateXmlDeclaration("1.0", "UTF-8", "yes");
            req.AppendChild(docNode);
            var xml = req.AppendChild(req.CreateElement("xml"));
            var merchantIdNode = xml!.AppendChild(req.CreateElement("merchant_id"));
            merchantIdNode!.InnerText = _o.MerchantId;
            var requestDataNode = xml.AppendChild(req.CreateElement("request_data"));
            requestDataNode!.InnerText = requestData;

            string apiUrl = $"{_o.ApiUrl.TrimEnd('/')}/transaction/status/format/xml";
            using var content = new StringContent(req.OuterXml, Encoding.UTF8, "application/xml");
            using var httpResp = await _http.PostAsync(apiUrl, content, cancellationToken);
            httpResp.EnsureSuccessStatusCode();
            string responseXml = await httpResp.Content.ReadAsStringAsync(cancellationToken);

            var responseDoc = new XmlDocument { XmlResolver = null };
            using (var reader = XmlReader.Create(new System.IO.StringReader(responseXml),
                new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null,
                    MaxCharactersInDocument = 1_000_000
                }))
                responseDoc.Load(reader);

            var responseStatus = responseDoc.GetElementsByTagName("response_status")[0]?.InnerText;

            if (responseStatus == "Success")
            {
                string responseData = responseDoc.GetElementsByTagName("response_data")[0]?.InnerText ?? "";
                if (string.IsNullOrWhiteSpace(responseData))
                    throw new InvalidOperationException("Missing encrypted transaction status response.");
                string decrypted;
                lock (_lock)
                {
                    Crypto.privateKey = privateKey;
                    Crypto.publicKey = publicKey;
                    decrypted = Crypto.decrypt(responseData, privateKey, publicKey, true);
                }
                return decrypted;
            }

            // FIX: Throw the custom exception so the controller can handle it
            string responseCode = responseDoc.GetElementsByTagName("response_code")[0]?.InnerText ?? "";
            string responseMessage = responseDoc.GetElementsByTagName("response_message")[0]?.InnerText ?? "";

            throw new CscApiException(responseCode, responseMessage);
        }
    }
}