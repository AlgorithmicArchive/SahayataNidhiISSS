using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using BridgePG;
using Microsoft.Extensions.Options;
using SahayataNidhi.Models;

namespace SahayataNidhi.Services
{
    public class BridgePgService
    {
        private static readonly object _lock = new();
        private readonly CscPaymentOptions _o;

        public BridgePgService(IOptions<CscPaymentOptions> options)
        {
            _o = options.Value;
        }

        public static DateTime NowIst() => DateTime.UtcNow.AddHours(5).AddMinutes(30);

        /// <summary>
        /// Builds the encrypted payload EXACTLY matching legacy CreatePGData.
        /// </summary>
        public string CreatePgData(string cscId, string txnAmount, string merchantReceiptNo,
            string productId, string productName, string regNo, string param2, string param3,
            string param4, string serviceName, string cscShareAmount, string emailId)
        {
            var sb = new StringBuilder();
            void Add(string k, string v) => sb.Append(k).Append('=').Append(v).Append('|');

            // Legacy date format: yyyy-MM-dd HH:mm:ss
            string txnDateTime = DateTime.Now.Year.ToString("D4") + "-" +
                                 DateTime.Now.Month.ToString("D2") + "-" +
                                 DateTime.Now.Day.ToString("D2") + " " +
                                 DateTime.Now.Hour.ToString("D2") + ":" +
                                 DateTime.Now.Minute.ToString("D2") + ":" +
                                 DateTime.Now.Second.ToString("D2");

            Add("merchant_id", _o.MerchantId);
            Add("csc_id", cscId);
            Add("merchant_txn", merchantReceiptNo); // Legacy explicitly overwrites this with receipt_no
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
            // Inside CreatePgData method in BridgePgService.cs
            Add("return_url", _o.GatewayCallbackUrl); // 🌟 CHANGED
            Add("cancel_url", _o.GatewayCallbackUrl); // 🌟 CHANGED
            Add("Currency", "INR");
            Add("Discount", "0");
            Add("param_1", regNo);       // Transaction ID
            Add("param_2", param2);
            Add("param_3", param3);
            Add("param_4", param4);
            Add("bill_param", serviceName);

            string privateKey = Base64Decode(_o.PrivateKey);
            string publicKey = Base64Decode(_o.PublicKey);

            string encrypted;
            lock (_lock)
            {
                Crypto.privateKey = privateKey;
                Crypto.publicKey = publicKey;
                encrypted = Crypto.encrypt(sb.ToString(), Crypto.publicKey, Crypto.privateKey);
            }

            // CRITICAL: Return ONLY the encrypted string. Do NOT add MerchantId prefix here.
            return encrypted;
        }

        public string CreatePayUrl()
        {
            var n = NowIst();
            long a = Convert.ToInt64(n.ToString("yyMMddHHmmss", CultureInfo.InvariantCulture)) * 883 + (1000 - 883);
            return _o.PayUrl + a;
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

            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(plain))
            {
                foreach (var pair in plain.Split('|'))
                {
                    int i = pair.IndexOf('=');
                    if (i < 0) continue;
                    d[pair.Substring(0, i).Trim()] = pair.Substring(i + 1).Trim();
                }
            }
            return d;
        }

        /// <summary>
        /// Calls the CSC Bridge PG transaction_status API to fetch the real status
        /// of a payment using the merchant_txn. Mirrors legacy BridgePGUtil.transaction_status.
        /// </summary>
        public string TransactionStatus(string merchantTxn, string cscTxn = "N")
        {
            // 1. Build the plain-text request payload (legacy format)
            string data = $"merchant_id={_o.MerchantId}|merchant_txn={merchantTxn}|csc_txn={cscTxn}|";

            string privateKey = Base64Decode(_o.PrivateKey);
            string publicKey = Base64Decode(_o.PublicKey);

            // 2. Encrypt the payload using BridgePG.dll
            string requestData;
            lock (_lock)
            {
                Crypto.privateKey = privateKey;
                Crypto.publicKey = publicKey;
                requestData = Crypto.encrypt(data, Crypto.publicKey, Crypto.privateKey);
            }

            // 3. Build the XML request body
            var req = new System.Xml.XmlDocument();
            var docNode = req.CreateXmlDeclaration("1.0", "UTF-8", "yes");
            req.AppendChild(docNode);
            var xml = req.AppendChild(req.CreateElement("xml"));
            var merchantIdNode = xml!.AppendChild(req.CreateElement("merchant_id"));
            merchantIdNode!.InnerXml = _o.MerchantId;
            var requestDataNode = xml.AppendChild(req.CreateElement("request_data"));
            requestDataNode!.InnerXml = requestData;

            // 4. POST to the CSC API endpoint
            string apiUrl = $"{_o.ApiUrl.TrimEnd('/')}/transaction/status/format/xml";
            string responseXml;
            using (var httpClient = new HttpClient())
            {
                httpClient.Timeout = TimeSpan.FromSeconds(30);
                var content = new StringContent(req.OuterXml, Encoding.UTF8, "application/xml");
                var httpResp = httpClient.PostAsync(apiUrl, content).GetAwaiter().GetResult();
                responseXml = httpResp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            }

            // 5. Parse the XML response
            var responseDoc = new System.Xml.XmlDocument();
            responseDoc.LoadXml(responseXml);

            var responseStatus = responseDoc.GetElementsByTagName("response_status")[0]?.InnerText;

            if (responseStatus == "Success")
            {
                // 6. Decrypt the response_data node
                string responseData = responseDoc.GetElementsByTagName("response_data")[0]?.InnerText!;
                string decrypted;
                lock (_lock)
                {
                    Crypto.privateKey = privateKey;
                    Crypto.publicKey = publicKey;
                    decrypted = Crypto.decrypt(responseData, privateKey, publicKey, true);
                }
                return decrypted; // Pipe-separated string
            }

            // 7. Return the raw XML on failure (legacy behavior)
            return responseXml;
        }
    }
}