using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Microsoft.EntityFrameworkCore;
using SahayataNidhi.Models;
using SahayataNidhi.Models.Entities;
using SahayataNidhi.Services;
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SahayataNidhi.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class PaymentController(
        BridgePgService pg,
        IOptions<CscPaymentOptions> opt,
        ILogger<PaymentController> logger,
        SwdjkContext dbContext,
        PdfService pdfService) : ControllerBase
    {
        private readonly BridgePgService _pg = pg;
        private readonly CscPaymentOptions _opt = opt.Value;
        private readonly SwdjkContext _dbContext = dbContext;
        private readonly ILogger<PaymentController> _logger = logger;
        private readonly PdfService _pdfService = pdfService; // 🌟 ADDED

        [HttpPost("initiate")]
        public async Task<IActionResult> InitiatePayment([FromBody] PaymentInitiateRequest request)
        {
            try
            {
                // 1. Securely fetch CSC ID from the Database based on logged-in User
                string cscId = _opt.TestCscId; // Default fallback

                var userIdClaim = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
                if (int.TryParse(userIdClaim, out int userId))
                {
                    // ⚠️ IMPORTANT: Replace 'Users' and 'AdditionalDetails' with your actual 
                    // DbSet name and property name if they are different (e.g., ApplicationUser, Citizen, etc.)
                    var additionalDetailsJson = await _dbContext.Users
                        .Where(u => u.Userid == userId)
                        .Select(u => u.Additionaldetails)
                        .FirstOrDefaultAsync();

                    if (!string.IsNullOrWhiteSpace(additionalDetailsJson))
                    {
                        try
                        {
                            using var doc = JsonDocument.Parse(additionalDetailsJson);
                            if (doc.RootElement.TryGetProperty("csc_id", out var cscIdElement))
                            {
                                cscId = cscIdElement.GetString() ?? _opt.TestCscId;
                            }
                        }
                        catch (Newtonsoft.Json.JsonException ex)
                        {
                            _logger.LogWarning(ex, "Failed to parse AdditionalDetails JSON for user {UserId}", userId);
                        }
                    }
                }

                // Sanitize the fetched CSC ID
                cscId = Clean(cscId);
                string referenceNumber = Clean(request.ReferenceNumber);

                if (string.IsNullOrEmpty(referenceNumber))
                    return BadRequest(new { status = false, message = "Reference Number is required." });

                // 2. Calculate Amount (Legacy uses INTEGER math for amount, no decimals)
                int amountInt = Convert.ToInt32(decimal.Parse(request.Amount ?? "0"));
                int productAmountInt = Convert.ToInt32(decimal.Parse(_opt.ProductAmount ?? "0"));
                string txnAmount = (amountInt + productAmountInt).ToString();

                // 3. Generate Unique Merchant Receipt No (Legacy format: MerchantId + yyyyMMddHHmmssffff)
                string merchantReceiptNo = _opt.MerchantId + "SW" + DateTime.Now.ToString("yyyyMMddHHmmssffff", CultureInfo.InvariantCulture);

                // 4. Create Encrypted Payload
                string encryptedMessage = _pg.CreatePgData(
                    cscId: cscId,
                    txnAmount: txnAmount,
                    merchantReceiptNo: merchantReceiptNo,
                    productId: _opt.ProductId,
                    productName: _opt.ProductName,
                    regNo: referenceNumber,      // Maps to param_1
                    param2: "",
                    param3: "",     // Maps to param_3 (ApplicationNo)
                    param4: "",
                    serviceName: Clean(request.ServiceType ?? "NA"), // Maps to bill_param
                    cscShareAmount: "0",
                    emailId: Clean(request.EmailId ?? "NA")
                );

                // 5. Legacy adds prefix here: message = MERCHANT_ID + "|" + encryptedMessage
                string finalMessage = $"{_opt.MerchantId}|{encryptedMessage}";
                string payUrl = _pg.CreatePayUrl();

                // 6. Save to DB with "PaymentPending" status
                var paymentRequest = new CscPaymentRequest
                {
                    RefNo = referenceNumber,
                    CscId = cscId,
                    MerchantId = _opt.MerchantId,
                    MerchantTxn = merchantReceiptNo,
                    MerchantTxnDateTime = DateTime.Now,
                    TxnMode = "D",
                    TxnType = "P",
                    MerchantReceiptNo = merchantReceiptNo,
                    CscShareAmount = 0,
                    Currency = "INR",
                    ServiceType = request.ServiceType,
                    ProductId = _opt.ProductId,
                    TxnAmount = amountInt + productAmountInt,
                    Cscservicecharges = productAmountInt,
                    Applicationno = referenceNumber,
                    CrDate = DateTime.Now,
                    TxnStatus = "PENDING"
                };

                _dbContext.CscPaymentRequest.Add(paymentRequest);
                await _dbContext.SaveChangesAsync();

                _logger.LogInformation("Payment initiated for Ref: {RefNo}, Txn: {TxnId}, CSC ID: {CscId}", referenceNumber, merchantReceiptNo, cscId);

                return Ok(new
                {
                    status = true,
                    url = payUrl,
                    message = finalMessage,
                    referenceNumber = referenceNumber
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Payment initiation failed for Ref: {RefNo}", request.ReferenceNumber);
                return StatusCode(500, new { status = false, message = "Unable to start payment. Please try again." });
            }
        }

        [HttpPost("response")]
        [IgnoreAntiforgeryToken]
        public async Task<IActionResult> PaymentResponse()
        {
            if (!Request.HasFormContentType || !Request.Form.ContainsKey("bridgeResponseMessage"))
                return Redirect(_opt.FrontendFailureUrl + "?error=invalid_request");

            string raw = Request.Form["bridgeResponseMessage"].ToString();
            if (string.IsNullOrEmpty(raw))
                return Redirect(_opt.FrontendFailureUrl + "?error=missing_data");

            try
            {
                Dictionary<string, string> d = _pg.DecryptResponse(raw);
                string Get(string k) => d.TryGetValue(k, out var v) ? v : "";

                string merchantTxn = Get("merchant_txn");
                string cscTxn = Get("csc_txn");
                string txnStatus = Get("txn_status");
                string referenceNumber = Get("param_1");
                bool isSuccess = txnStatus == "100";

                var existingRequest = await _dbContext.CscPaymentRequest.FirstOrDefaultAsync(r => r.MerchantTxn == merchantTxn);
                if (existingRequest == null)
                    return Redirect(_opt.FrontendFailureUrl + "?error=unknown_transaction");

                if (existingRequest.TxnStatus == "SUCCESS" || existingRequest.TxnStatus == "FAILED")
                {
                    string redirectUrl = existingRequest.TxnStatus == "SUCCESS" ? _opt.FrontendSuccessUrl : _opt.FrontendFailureUrl;
                    return Redirect($"{redirectUrl}?ref={referenceNumber}&duplicate=true");
                }

                var paymentResponse = new CscPaymentResponse
                {
                    RefNo = referenceNumber,
                    Param1 = Get("param_1"),
                    CscTxn = cscTxn,
                    MerchantTxn = merchantTxn,
                    MerchantId = Get("merchant_id"),
                    MerchantTxnDateTime = Get("merchant_txn_date_time"),
                    CscId = Get("csc_id"),
                    ProductId = Get("product_id"),
                    ProductName = Get("product_name"),
                    TxnAmount = Get("txn_amount"),
                    StatusMessage = Get("status_message"),
                    TxnStatusMessage = Get("txn_status_message"),
                    TxnStatus = txnStatus,
                    CrDate = DateTime.Now,
                    Applicationno = referenceNumber,
                    Flag = isSuccess
                };

                _dbContext.CscPaymentResponse.Add(paymentResponse);

                // 🌟 Update Request Status and Application Status on Success
                existingRequest.TxnStatus = isSuccess ? "SUCCESS" : "FAILED";
                existingRequest.CscTxn = cscTxn;
                existingRequest.UpdatedAt = DateTime.Now;

                // Inside PaymentResponse method, inside the if (isSuccess) block:

                if (isSuccess)
                {
                    var application = await _dbContext.CitizenApplications
                        .FirstOrDefaultAsync(a => a.Referencenumber == referenceNumber || a.Referencenumber == referenceNumber);

                    if (application != null && application.Status == "Incomplete")
                    {
                        application.Status = "Initiated";

                        try
                        {
                            // 🌟 Extract CSC Txn and Date from the decrypted response
                            string cscTxnDateTime = Get("merchant_txn_date_time");

                            // 🌟 Pass them to the acknowledgement generator
                            await GenerateCscAcknowledgementAsync(
                                referenceNumber,
                                existingRequest.TxnAmount ?? 0,
                                cscTxn,
                                cscTxnDateTime
                            );
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError(ex, "Failed to generate CSC acknowledgement for Ref: {RefNo}", referenceNumber);
                        }
                    }
                }


                await _dbContext.SaveChangesAsync();

                string frontendUrl = isSuccess
                ? $"{_opt.FrontendSuccessUrl}?ref={referenceNumber}"
                : $"{_opt.FrontendFailureUrl}?ref={referenceNumber}";

                return Redirect(frontendUrl);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Gateway response could not be processed");
                return Redirect(_opt.FrontendFailureUrl + "?error=decryption_failed");
            }
        }

        /// <summary>
        /// Manually reconciles a stuck payment by querying the CSC transaction_status API.
        /// Mirrors legacy btnReconcile_Click.
        /// </summary>
        [HttpPost("reconcile")]
        public async Task<IActionResult> Reconcile([FromBody] ReconcileRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.ReferenceNumber))
                return BadRequest(new { status = false, message = "Reference Number is required." });

            string referenceNumber = Clean(request.ReferenceNumber);

            try
            {
                // 1. Find the latest PENDING payment request for this application
                var paymentReq = await _dbContext.CscPaymentRequest
                    .Where(r => r.Applicationno == referenceNumber)
                    .OrderByDescending(r => r.CrDate)
                    .FirstOrDefaultAsync();

                if (paymentReq == null)
                    return Ok(new { status = false, message = "No payment attempt found for this application." });

                // 2. Idempotency: If already in a final state, return current status
                if (paymentReq.TxnStatus == "SUCCESS" || paymentReq.TxnStatus == "FAILED")
                {
                    return Ok(new
                    {
                        status = true,
                        alreadyFinal = true,
                        txnStatus = paymentReq.TxnStatus,
                        cscTxn = paymentReq.CscTxn,
                        message = $"Transaction is already {paymentReq.TxnStatus}."
                    });
                }

                // 3. Call the CSC transaction_status API (legacy: merchant_txn = BankRefNo)
                string transactionResult = _pg.TransactionStatus(paymentReq.MerchantTxn, "N");

                // 4. Handle XML error response (e.g., 905 - not traceable)
                if (transactionResult.StartsWith("<?xml"))
                {
                    var doc = System.Xml.Linq.XDocument.Parse(transactionResult);
                    string responseCode = doc.Root?.Element("response_code")?.Value ?? "UNKNOWN";
                    string responseMessage = doc.Root?.Element("response_message")?.Value ?? "No message";
                    string responseDate = doc.Root?.Element("response_date")?.Value ?? DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

                    // Update DB with the error
                    paymentReq.TxnStatus = "FAILED";
                    paymentReq.ErrorCode = responseCode;
                    paymentReq.ErrorMessage = responseMessage;
                    paymentReq.TxnStatusMessage = responseMessage;
                    paymentReq.UpdatedAt = DateTime.Now;

                    // Persist the raw response as a CscPaymentResponse for audit
                    var errorResponse = new CscPaymentResponse
                    {
                        RefNo = referenceNumber,
                        CscTxn = "N",
                        MerchantTxn = paymentReq.MerchantTxn,
                        MerchantId = _opt.MerchantId,
                        MerchantTxnDateTime = responseDate,
                        TxnStatus = responseCode,
                        TxnStatusMessage = responseMessage,
                        StatusMessage = responseCode,
                        CrDate = DateTime.Now,
                        Applicationno = referenceNumber,
                        Flag = false
                    };
                    _dbContext.CscPaymentResponse.Add(errorResponse);

                    await _dbContext.SaveChangesAsync();

                    return Ok(new
                    {
                        status = true,
                        reconciled = false,
                        txnStatus = responseCode,
                        message = responseMessage
                    });
                }

                // 5. Handle pipe-separated success response
                var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var pair in transactionResult.Split('|'))
                {
                    int i = pair.IndexOf('=');
                    if (i < 0) continue;
                    d[pair.Substring(0, i).Trim()] = pair.Substring(i + 1).Trim();
                }

                string Get(string k) => d.TryGetValue(k, out var v) ? v : "";

                string txnStatus = Get("txn_status");
                string cscTxn = Get("csc_txn");
                string txnAmount = Get("txn_amount");
                string creationDate = Get("creation_date");
                string responseStatus = Get("response_status");
                string merchantId = Get("merchant_id");
                string cscId = Get("csc_id");
                string productId = Get("product_id");
                string txnMode = Get("txn_mode");

                bool isSuccess = txnStatus == "100";

                // 6. Save the reconciled response to CscPaymentResponse
                var paymentResponse = new CscPaymentResponse
                {
                    RefNo = referenceNumber,
                    Param1 = Get("param_1"),
                    CscTxn = cscTxn,
                    MerchantTxn = paymentReq.MerchantTxn,
                    MerchantId = merchantId,
                    MerchantTxnDateTime = creationDate,
                    CscId = cscId,
                    ProductId = productId,
                    ProductName = Get("product_name"),
                    TxnAmount = txnAmount,
                    StatusMessage = responseStatus,
                    TxnStatusMessage = Get("txn_status_message"),
                    TxnStatus = txnStatus,
                    CrDate = DateTime.Now,
                    Applicationno = referenceNumber,
                    Flag = isSuccess
                };
                _dbContext.CscPaymentResponse.Add(paymentResponse);

                // 7. Update the original payment request
                paymentReq.TxnStatus = isSuccess ? "SUCCESS" : "FAILED";
                paymentReq.CscTxn = cscTxn;
                paymentReq.TxnStatusMessage = responseStatus;
                paymentReq.UpdatedAt = DateTime.Now;

                // 8. If success, finalize the application + generate acknowledgement
                if (isSuccess)
                {
                    var application = await _dbContext.CitizenApplications
                        .FirstOrDefaultAsync(a => a.Referencenumber == referenceNumber);

                    if (application != null && application.Status == "Incomplete")
                    {
                        application.Status = "Initiated";

                        try
                        {
                            decimal paidAmount = decimal.TryParse(txnAmount, out var amt) ? amt : (paymentReq.TxnAmount ?? 0);
                            await GenerateCscAcknowledgementAsync(referenceNumber, paidAmount, cscTxn, creationDate);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError(ex, "Failed to generate acknowledgement during reconciliation for Ref: {RefNo}", referenceNumber);
                        }
                    }
                }

                await _dbContext.SaveChangesAsync();

                _logger.LogInformation(
                    "Reconciliation complete for Ref: {RefNo}, MerchantTxn: {Txn}, Status: {Status}",
                    referenceNumber, paymentReq.MerchantTxn, txnStatus);

                return Ok(new
                {
                    status = true,
                    reconciled = true,
                    txnStatus = txnStatus,
                    cscTxn = cscTxn,
                    txnAmount = txnAmount,
                    creationDate = creationDate,
                    applicationStatus = isSuccess ? "Initiated" : "Incomplete",
                    message = isSuccess ? "Payment confirmed successful." : "Payment confirmed failed."
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Reconciliation failed for Ref: {RefNo}", request.ReferenceNumber);
                return StatusCode(500, new { status = false, message = "Reconciliation failed. Please try again later." });
            }
        }

        public class ReconcileRequest
        {
            public string ReferenceNumber { get; set; } = string.Empty;
        }

        // 🌟 1. GetFormattedValue (Instance method, accesses _dbContext safely)
        private dynamic GetFormattedValue(dynamic item, JObject data, CitizenApplications details)
        {
            if (item == null)
                return new { Label = "[No Label]", Value = "[Item is null]" };

            string label = item.label?.ToString() ?? "[No Label]";
            string fmt = item.transformString?.ToString() ?? "{0}";

            if (!Regex.IsMatch(fmt, @"\{\d+\}"))
                return new { Label = label, Value = fmt };

            var rawValues = (item.selectedFields as IEnumerable<object> ?? Enumerable.Empty<object>())
                .Select(sf =>
                {
                    string fieldName = sf?.ToString() ?? "";
                    if (string.IsNullOrWhiteSpace(fieldName))
                        return "";

                    string value = "";
                    // Step 1: Check if field is a property of 'details'
                    var property = details.GetType().GetProperties()
                    .FirstOrDefault(p =>
                        string.Equals(
                            p.Name.Replace("_", ""),
                            fieldName.Replace("_", ""),
                            StringComparison.OrdinalIgnoreCase
                        )
                    );

                    if (property != null)
                    {
                        value = property.GetValue(details)?.ToString() ?? "";
                    }
                    else
                    {
                        // Step 2: If not found in 'details', continue JSON lookup
                        var fieldObj = FormJsonHelper.FindFieldRecursively(data, fieldName);
                        if (fieldObj != null)
                        {
                            value = ExtractValueWithSpecials(fieldObj, fieldName);
                        }
                    }

                    // Step 3: Format date values (optional)
                    if (DateTime.TryParseExact(value,
                        new[] { "dd/MM/yyyy", "yyyy-MM-dd", "dd MMM yyyy hh:mm:ss tt" },
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None,
                        out DateTime dt))
                    {
                        value = dt.ToString("dd MMM yyyy");
                    }

                    return string.IsNullOrWhiteSpace(value) ? "" : value;
                })
                .ToList();

            // Formatting logic remains the same...
            var tokens = Regex.Split(fmt, @"(\{\d+\})").Where(t => !string.IsNullOrEmpty(t)).ToList();

            var outputParts = new List<string>();
            string literalAccumulator = "";

            for (int i = 0; i < tokens.Count; i++)
            {
                var token = tokens[i];
                if (Regex.IsMatch(token, @"^\{\d+\}$"))
                {
                    var indexStr = token.Substring(1, token.Length - 2);
                    if (int.TryParse(indexStr, out int index) && index < rawValues.Count && !string.IsNullOrWhiteSpace(rawValues[index]))
                    {
                        outputParts.Add(literalAccumulator);
                        outputParts.Add(rawValues[index]);
                    }
                    literalAccumulator = "";
                }
                else
                {
                    literalAccumulator += token;
                }
            }

            var result = string.Join("", outputParts);
            result = Regex.Replace(result, @",(\s*,)*\s*$", "");
            result = Regex.Replace(result, @"\s*,\s*,", ",").Trim();

            return new { Label = label, Value = result };
        }

        // 🌟 2. ExtractValueWithSpecials (Resolves IDs to Names using _dbContext)
        private string ExtractValueWithSpecials(JObject fieldObj, string fieldName)
        {
            var tok = fieldObj["value"] ?? fieldObj["File"] ?? fieldObj["Enclosure"];
            if (tok == null) return "";

            var s = tok.ToString();

            if (fieldName.Contains("District", StringComparison.OrdinalIgnoreCase) && int.TryParse(s, out int did))
                return _dbContext.District.FirstOrDefault(d => d.Districtid == did)?.Districtname ?? "Unknown District";

            if (fieldName.Contains("Tehsil", StringComparison.OrdinalIgnoreCase) && int.TryParse(s, out int tid))
                return _dbContext.Tswotehsil.FirstOrDefault(t => t.Tehsilid == tid)?.Tehsilname ?? "Unknown Tehsil";

            if (fieldName.Contains("Muncipality", StringComparison.OrdinalIgnoreCase) && int.TryParse(s, out int muncipalityId))
                return _dbContext.Muncipalities.FirstOrDefault(m => m.Muncipalityid == muncipalityId)?.Muncipalityname ?? "Unknown Municipality";

            if (fieldName.Contains("Ward", StringComparison.OrdinalIgnoreCase) && int.TryParse(s, out int WardId))
                return _dbContext.Wards.FirstOrDefault(m => m.Wardcode == WardId)?.Wardno?.ToString() ?? "Unknown Ward";

            if (fieldName.Contains("Block", StringComparison.OrdinalIgnoreCase) && int.TryParse(s, out int BlockId))
                return _dbContext.Blocks.FirstOrDefault(m => m.Blockid == BlockId)?.Blockname ?? "Unknown Block";

            if (fieldName.Contains("HalqaPanchayat", StringComparison.OrdinalIgnoreCase) && int.TryParse(s, out int HalqaPanchayatId))
                return _dbContext.Halqapanchayat.FirstOrDefault(m => m.Halqapanchayatid == HalqaPanchayatId)?.Halqapanchayatname ?? "Unknown Halqa Panchayat";

            if (fieldName.Contains("Village", StringComparison.OrdinalIgnoreCase) && int.TryParse(s, out int VillageId))
                return _dbContext.Villages.FirstOrDefault(m => m.Villageid == VillageId)?.Villagename ?? "Unknown Village";

            if (fieldName.Contains("BankName", StringComparison.OrdinalIgnoreCase) && int.TryParse(s, out int BankId))
                return _dbContext.Bank.FirstOrDefault(b => b.Id == BankId)?.Bankname ?? "Unknown Bank";

            return s;
        }

        // 🌟 3. GenerateCscAcknowledgementAsync (Updated to call the instance methods above)
        // 🌟 UPDATED SIGNATURE: Added cscTxn and cscTxnDateTime parameters
        private async Task GenerateCscAcknowledgementAsync(string applicationId, decimal cscAmount, string cscTxn, string cscTxnDateTime)
        {
            // 1. Fetch application details
            var details = _dbContext.CitizenApplications
                .FirstOrDefault(ca => ca.Referencenumber == applicationId);

            if (details == null) return;

            // 2. Fetch service configuration
            var service = _dbContext.Services.FirstOrDefault(s => s.Serviceid == details.Serviceid);
            if (service == null || string.IsNullOrEmpty(service.Letters)) return;

            var parsedLetters = JsonConvert.DeserializeObject<Dictionary<string, dynamic>>(service.Letters);
            if (parsedLetters == null || !parsedLetters.TryGetValue("Acknowledgement", out var ackSection)) return;

            var tableFields = (IEnumerable<dynamic>)ackSection.tableFields;
            var formData = JsonConvert.DeserializeObject<JObject>(details.Formdetails!);
            if (formData == null) return;

            var acknowledgementDetails = new OrderedDictionary();

            // 🌟 FIX: Use your existing GetFormattedValue method instead of a broken manual loop.
            // This correctly reads 'selectedFields' and uses FormJsonHelper to find nested values.
            foreach (var fieldConfig in tableFields)
            {
                var formatted = GetFormattedValue(fieldConfig, formData, details);
                acknowledgementDetails[formatted.Label] = formatted.Value;
            }

            // 🌟 3. Append the CSC-specific reconciliation data
            if (cscAmount > 0)
            {
                acknowledgementDetails["CSC CHARGES"] = $"Rs. {cscAmount:F2}";
            }

            if (!string.IsNullOrEmpty(cscTxn))
            {
                acknowledgementDetails["CSC TRANSACTION ID"] = cscTxn;
            }

            if (!string.IsNullOrEmpty(cscTxnDateTime))
            {
                acknowledgementDetails["CSC TRANSACTION DATE"] = cscTxnDateTime;
            }

            // 4. Generate the PDF
            await _pdfService.CreateAcknowledgement(acknowledgementDetails, applicationId, service.Servicename!);
        }


        private static string Clean(string? s) =>
                            string.IsNullOrWhiteSpace(s) ? "NA" : s.Replace("|", "").Replace("!", "").Trim();
    }

    public class PaymentInitiateRequest
    {
        public string ReferenceNumber { get; set; } = string.Empty;
        public string Amount { get; set; } = string.Empty;
        public string CscId { get; set; } = string.Empty;
        public string ServiceType { get; set; } = string.Empty;
        public string Param2 { get; set; } = string.Empty;
        public string Param4 { get; set; } = string.Empty;
        public string EmailId { get; set; } = string.Empty;
    }
}