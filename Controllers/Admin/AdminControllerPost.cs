using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Npgsql;
using System.Data;
using SahayataNidhi.Models.Entities;
using NpgsqlTypes;

namespace SahayataNidhi.Controllers.Admin
{
    public partial class AdminController : Controller
    {
        [Route("api/reviewdsc")]
        [HttpPost]
        public IActionResult ReviewDSC(int certificateId, string action)
        {
            try
            {
                var officer = GetOfficerDetails();
                if (officer == null)
                {
                    return BadRequest(new { status = false, message = "Officer details not found" });
                }

                // Normalize input
                action = (action ?? "").Trim().ToUpperInvariant();
                if (action != "APPROVED" && action != "REJECTED")
                {
                    return BadRequest(new
                    {
                        status = false,
                        message = "Invalid action. Allowed values: APPROVED, REJECTED."
                    });
                }

                var cert = dbcontext.Certificates
                    .FirstOrDefault(c => c.Uuid == certificateId);

                if (cert == null)
                {
                    return NotFound(new { status = false, message = "Certificate not found." });
                }

                // ── Guard against double action ───────────────────────────────────
                var current = (cert.Status ?? "").Trim().ToUpperInvariant();

                if (current == "APPROVED" || current == "REJECTED")
                {
                    return BadRequest(new
                    {
                        status = false,
                        message = $"Certificate is already {current.ToLower()} and cannot be changed."
                    });
                }

                // ── Apply new status ──────────────────────────────────────────────
                cert.Status = action;   // "APPROVED" or "REJECTED"
                dbcontext.SaveChanges();

                return Json(new
                {
                    status = true,
                    message = $"DSC {action.ToLower()} successfully!"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error reviewing DSC {CertificateId}", certificateId);
                return StatusCode(500, new
                {
                    status = false,
                    message = "An error occurred while reviewing the DSC.",
                    details = ex.Message
                });
            }
        }

        [Route("api/updateusertype")]
        [HttpPost]
        public IActionResult UpdateUserType(string username, string userType)
        {
            try
            {
                if (string.IsNullOrEmpty(username) || string.IsNullOrEmpty(userType))
                {
                    return BadRequest(new { status = false, message = "Username and userType are required." });
                }

                if (userType != "Admin" && userType != "Officer")
                {
                    return BadRequest(new { status = false, message = "Invalid userType. Must be 'Admin' or 'Officer'." });
                }

                var user = dbcontext.Users.FirstOrDefault(u => u.Username == username);
                if (user == null)
                {
                    return NotFound(new { status = false, message = "User not found." });
                }

                user.Usertype = userType;
                dbcontext.SaveChanges();

                string currentDateTime = DateTime.Now.AddHours(5.5)
                    .ToString("dd MMM yyyy, hh:mm tt") + " IST";

                return Json(new
                {
                    status = true,
                    message = $"User type changed to {userType}",
                    userType,
                    updatedAt = currentDateTime
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error updating user type for {Username}", username);
                return StatusCode(500, new { status = false, message = "An error occurred while updating user type." });
            }
        }

        [Route("api/addmanager")]
        [HttpPost]
        public IActionResult AddAdmin([FromForm] IFormCollection form)
        {
            try
            {
                if (string.IsNullOrEmpty(form["name"]) || string.IsNullOrEmpty(form["username"]) ||
                    string.IsNullOrEmpty(form["password"]) || string.IsNullOrEmpty(form["email"]) ||
                    string.IsNullOrEmpty(form["mobileNumber"]) || string.IsNullOrEmpty(form["role"]))
                {
                    return Json(new { status = false, response = "Missing required fields" });
                }

                var fullName = form["name"].ToString();
                var username = form["username"].ToString();
                var password = form["password"].ToString();
                var email = form["email"].ToString();
                var mobileNumber = form["mobileNumber"].ToString();
                var profile = "/assets/images/profile.jpg";

                // 🔽 CHANGED: infer UserType correctly (the old code stored "Viewer" as "Officer")
                var roleName = form["role"].ToString();
                var userType = roleName.Contains("Viewer", StringComparison.OrdinalIgnoreCase) ? "Viewer"
                             : roleName.Contains("Admin", StringComparison.OrdinalIgnoreCase) ? "Admin"
                             : "Officer";

                var backupCodes = new
                {
                    unused = helper.GenerateUniqueRandomCodes(10, 8),
                    used = Array.Empty<string>()
                };
                var backupCodesJson = JsonConvert.SerializeObject(backupCodes);

                var additionalDetailsJson = form["Additionaldetails"].ToString();
                if (string.IsNullOrEmpty(additionalDetailsJson))
                    return Json(new { status = false, response = "Additionaldetails is required" });

                dynamic additionalDetails = JsonConvert.DeserializeObject(additionalDetailsJson)!;
                if (!string.IsNullOrEmpty(form["department"]))
                    additionalDetails.Department = int.Parse(form["department"]!);
                var additionalDetailsJsonFinal = JsonConvert.SerializeObject(additionalDetails);

                var registeredDate = DateTime.Now.ToString("dd MMM yyyy hh:mm:ss tt");

                var pBackupCodes = new NpgsqlParameter
                {
                    ParameterName = "p_backupcodes",
                    NpgsqlDbType = NpgsqlDbType.Jsonb,
                    Value = backupCodesJson
                };
                var pAdditionalDetails = new NpgsqlParameter
                {
                    ParameterName = "p_additionaldetails",
                    NpgsqlDbType = NpgsqlDbType.Jsonb,
                    Value = (string)additionalDetailsJsonFinal
                };

                var result = dbcontext.Users.FromSqlRaw(
                    "SELECT * FROM registeruser({0}, {1}, {2}, {3}, {4}, {5}, {6}, {7}, {8}, {9})",
                    fullName, username, password, email, mobileNumber, profile, userType,
                    pBackupCodes, pAdditionalDetails, registeredDate)
                    .ToList();

                if (result.Count > 0)
                    return Json(new { status = true, userId = result[0].Userid });

                return Json(new { status = false, response = "Registration failed." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error creating admin");
                return Json(new { status = false, response = $"Error creating admin: {ex.Message}" });
            }
        }


        [Route("api/adddesignation")]
        [HttpPost]
        public IActionResult AddDesignation()
        {
            try
            {
                var designation = Request.Form["Designation"].ToString();
                var designationShort = Request.Form["DesignationShort"].ToString();
                var accessLevel = Request.Form["Accesslevel"].ToString();
                var departmentId = int.Parse(Request.Form["Departmentid"]!);

                if (string.IsNullOrWhiteSpace(designation) || string.IsNullOrWhiteSpace(designationShort) || string.IsNullOrWhiteSpace(accessLevel))
                {
                    return BadRequest(new { error = "All fields are required" });
                }

                var newDesignation = new Officersdesignations
                {
                    Designation = designation,
                    Designationshort = designationShort,
                    Accesslevel = accessLevel,
                    Departmentid = departmentId
                };

                dbcontext.Officersdesignations.Add(newDesignation);
                dbcontext.SaveChanges();

                return Json(new { status = true });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error adding designation");
                return StatusCode(500, new
                {
                    error = "An error occurred while adding designation",
                    details = ex.Message
                });
            }
        }

        [Route("api/updatedesignation")]
        [HttpPost]
        public IActionResult UpdateDesignation([FromForm] IFormCollection form)
        {
            try
            {
                var officer = GetOfficerDetails();
                if (officer == null)
                {
                    return BadRequest(new { error = "Officer details not found" });
                }

                var designationIdString = form["DesignationId"].ToString();
                var designation = form["Designation"].ToString();
                var designationShort = form["DesignationShort"].ToString();
                var accessLevel = form["Accesslevel"].ToString();
                var departmentIdString = form["Departmentid"].ToString();

                if (string.IsNullOrWhiteSpace(designationIdString) || string.IsNullOrWhiteSpace(designation) ||
                    string.IsNullOrWhiteSpace(designationShort) || string.IsNullOrWhiteSpace(accessLevel) ||
                    string.IsNullOrWhiteSpace(departmentIdString))
                {
                    return BadRequest(new { error = "All fields are required" });
                }

                if (!int.TryParse(designationIdString, out var designationId))
                {
                    return BadRequest(new { error = "Invalid DesignationId format; must be an integer" });
                }
                if (!int.TryParse(departmentIdString, out var departmentId))
                {
                    return BadRequest(new { error = "Invalid Departmentid format; must be an integer" });
                }

                var existingDesignation = dbcontext.Officersdesignations
                    .FirstOrDefault(d => d.Uuid == designationId && d.Departmentid == officer.Department);
                if (existingDesignation == null)
                {
                    return NotFound(new { error = "Designation not found or you do not have permission to update it" });
                }

                existingDesignation.Designation = designation;
                existingDesignation.Designationshort = designationShort;
                existingDesignation.Accesslevel = accessLevel;
                existingDesignation.Departmentid = departmentId;

                dbcontext.SaveChanges();

                return Json(new { status = true });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error updating designation");
                return StatusCode(500, new
                {
                    error = "An error occurred while updating designation",
                    details = ex.Message
                });
            }
        }

        [Route("api/deletedesignation")]
        [HttpPost]
        public IActionResult DeleteDesignation([FromForm] IFormCollection form)
        {
            try
            {
                var officer = GetOfficerDetails();
                if (officer == null)
                {
                    return BadRequest(new { error = "Officer details not found" });
                }

                var designationIdString = form["DesignationId"].ToString();

                if (string.IsNullOrWhiteSpace(designationIdString))
                {
                    return BadRequest(new { error = "DesignationId is required" });
                }

                if (!int.TryParse(designationIdString, out var designationId))
                {
                    return BadRequest(new { error = "Invalid DesignationId format; must be an integer" });
                }

                var designation = dbcontext.Officersdesignations
                    .FirstOrDefault(d => d.Uuid == designationId && d.Departmentid == officer.Department);
                if (designation == null)
                {
                    return NotFound(new { error = "Designation not found or you do not have permission to delete it" });
                }

                dbcontext.Officersdesignations.Remove(designation);
                dbcontext.SaveChanges();

                return Json(new { status = true });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error deleting designation");
                return StatusCode(500, new
                {
                    error = "An error occurred while deleting designation",
                    details = ex.Message
                });
            }
        }

        [Route("api/adddepartment")]
        [HttpPost]
        public IActionResult AddDepartment([FromForm] string Departmentname)
        {
            try
            {
                var department = new Departments { Departmentname = Departmentname };
                dbcontext.Departments.Add(department);
                dbcontext.SaveChanges();
                return Json(new { status = true });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error adding department");
                return Json(new { status = false, message = ex.Message });
            }
        }

        [Route("api/updatedepartment")]
        [HttpPost]
        public IActionResult UpdateDepartment([FromForm] int Departmentid, [FromForm] string Departmentname)
        {
            try
            {
                var department = dbcontext.Departments.Find(Departmentid);
                if (department == null)
                    return Json(new { status = false, message = "Department not found" });

                department.Departmentname = Departmentname;
                dbcontext.SaveChanges();
                return Json(new { status = true });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error updating department");
                return Json(new { status = false, message = ex.Message });
            }
        }

        [Route("api/deletedepartment")]
        [HttpPost]
        public IActionResult DeleteDepartment([FromForm] int Departmentid)
        {
            try
            {
                var department = dbcontext.Departments.Find(Departmentid);
                if (department == null)
                    return Json(new { status = false, message = "Department not found" });

                dbcontext.Departments.Remove(department);
                dbcontext.SaveChanges();
                return Json(new { status = true });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error deleting department");
                return Json(new { status = false, message = ex.Message });
            }
        }

        [Route("api/addoffice")]
        [HttpPost]
        public async Task<IActionResult> AddOffice([FromForm] IFormCollection form)
        {
            try
            {
                if (!form.TryGetValue("Officename", out var officeNameValues) || string.IsNullOrWhiteSpace(officeNameValues[0]))
                    return Json(new { status = false, message = "Office Name is required." });

                if (!form.TryGetValue("Officenameshort", out var officeNameShortValues) || string.IsNullOrWhiteSpace(officeNameShortValues[0]))
                    return Json(new { status = false, message = "Short Name is required." });

                if (!form.TryGetValue("Accesslevel", out var accessLevelValues) || string.IsNullOrWhiteSpace(accessLevelValues[0]))
                    return Json(new { status = false, message = "Access Level is required." });

                if (!form.TryGetValue("Departmentid", out var deptIdValues) || !int.TryParse(deptIdValues[0], out int departmentId))
                    return Json(new { status = false, message = "Invalid Department ID." });

                var office = new Offices
                {
                    Departmentid = departmentId,
                    Officename = officeNameValues[0]!.Trim(),
                    Officenameshort = officeNameShortValues[0]!.Trim(),
                    Accesslevel = accessLevelValues[0]!.Trim()
                };

                dbcontext.Offices.Add(office);
                await dbcontext.SaveChangesAsync();

                return Json(new { status = true, message = "Office added successfully." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error adding office");
                return Json(new { status = false, message = ex.Message });
            }
        }

        [Route("api/updateoffice")]
        [HttpPost]
        public async Task<IActionResult> UpdateOffice([FromForm] IFormCollection form)
        {
            try
            {
                if (!form.TryGetValue("Officeid", out var idValues) || !int.TryParse(idValues[0], out int officeId))
                    return Json(new { status = false, message = "Invalid Office ID." });

                if (!form.TryGetValue("Officename", out var officeNameValues) || string.IsNullOrWhiteSpace(officeNameValues[0]))
                    return Json(new { status = false, message = "Office Name is required." });

                if (!form.TryGetValue("Officenameshort", out var officeNameShortValues) || string.IsNullOrWhiteSpace(officeNameShortValues[0]))
                    return Json(new { status = false, message = "Short Name is required." });

                if (!form.TryGetValue("Accesslevel", out var accessLevelValues) || string.IsNullOrWhiteSpace(accessLevelValues[0]))
                    return Json(new { status = false, message = "Access Level is required." });

                if (!form.TryGetValue("Departmentid", out var deptIdValues) || !int.TryParse(deptIdValues[0], out int departmentId))
                    return Json(new { status = false, message = "Invalid Department ID." });

                var office = await dbcontext.Offices.FindAsync(officeId);
                if (office == null)
                    return Json(new { status = false, message = "Office not found." });

                if (office.Departmentid != departmentId)
                    return Json(new { status = false, message = "You cannot modify offices from another department." });

                office.Officename = officeNameValues[0]!.Trim();
                office.Officenameshort = officeNameShortValues[0]!.Trim();
                office.Accesslevel = accessLevelValues[0]!.Trim();

                await dbcontext.SaveChangesAsync();

                return Json(new { status = true, message = "Office updated successfully." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error updating office");
                return Json(new { status = false, message = ex.Message });
            }
        }
        [Route("api/deleteoffice")]
        [HttpPost]
        public async Task<IActionResult> DeleteOffice([FromForm] IFormCollection form)
        {
            try
            {
                if (!form.TryGetValue("Officeid", out var idValues) || !int.TryParse(idValues[0], out int officeId))
                    return Json(new { status = false, message = "Invalid Office ID." });

                var office = await dbcontext.Offices.FindAsync(officeId);
                if (office == null)
                    return Json(new { status = false, message = "Office not found." });

                dbcontext.Offices.Remove(office);
                await dbcontext.SaveChangesAsync();

                return Json(new { status = true, message = "Office deleted successfully." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error deleting office");
                return Json(new { status = false, message = ex.Message });
            }
        }

        [Route("api/addofficedetail")]
        [HttpPost]
        public async Task<IActionResult> AddOfficeDetail([FromForm] int OfficeTypeId, [FromForm] int DivisionCode, [FromForm] int DistrictCode, [FromForm] string AreaNames, [FromForm] int? ParentOfficeDetailId = null)   // NEW
        {
            try
            {
                var officer = GetOfficerDetails();
                if (officer == null || officer.Department <= 0)
                    return BadRequest(new { status = false, message = "Invalid officer." });

                var office = await dbcontext.Offices
                    .FirstOrDefaultAsync(o => o.Officeid == OfficeTypeId
                                             && o.Departmentid == officer.Department);
                if (office == null)
                    return BadRequest(new { status = false, message = "Invalid office type." });

                if (string.IsNullOrWhiteSpace(AreaNames))
                    return BadRequest(new { status = false, message = "Area names required." });

                var areas = AreaNames.Split(',', StringSplitOptions.RemoveEmptyEntries)
                                     .Select(a => a.Trim())
                                     .Where(a => !string.IsNullOrWhiteSpace(a))
                                     .Distinct()
                                     .ToList();

                // If parent is provided, validate it belongs to the same department and correct office type
                if (ParentOfficeDetailId.HasValue)
                {
                    var parent = await dbcontext.Officesdetails
                        .Include(p => p.Office)
                        .FirstOrDefaultAsync(p => p.Officedetailid == ParentOfficeDetailId.Value);
                    if (parent == null)
                        return BadRequest(new { status = false, message = "Invalid parent office detail." });
                    if (parent.Office.Departmentid != officer.Department)
                        return BadRequest(new { status = false, message = "Parent office not in same department." });
                    // Optional: check hierarchy level (e.g., parent must be DPO if child is CDPO)
                }

                if (office.Accesslevel.Equals("District", StringComparison.OrdinalIgnoreCase))
                {
                    // For District-level offices, area names are district names.
                    var districtCodes = new Dictionary<string, int>();
                    foreach (var area in areas)
                    {
                        var district = await dbcontext.District
                            .FirstOrDefaultAsync(d => d.Division == DivisionCode
                                                     && d.Districtname == area);
                        if (district == null)
                            return BadRequest(new
                            {
                                status = false,
                                message = $"District '{area}' not found in division {DivisionCode}."
                            });
                        districtCodes[area] = district.Districtid;
                    }

                    foreach (var area in areas)
                    {
                        var detail = new Officesdetails
                        {
                            Officeid = OfficeTypeId,
                            Statecode = 0,
                            Divisioncode = DivisionCode,
                            Districtcode = districtCodes[area],
                            Areaname = area,
                            Officename = $"{office.Officename} – {area}",
                            Parentofficedetailid = ParentOfficeDetailId   // set parent
                        };
                        dbcontext.Officesdetails.Add(detail);
                    }
                }
                else
                {
                    // For Tehsil / Block / other levels
                    foreach (var area in areas)
                    {
                        var detail = new Officesdetails
                        {
                            Officeid = OfficeTypeId,
                            Statecode = 0,
                            Divisioncode = DivisionCode,
                            Districtcode = DistrictCode,
                            Areaname = area,
                            Officename = $"{office.Officename} – {area}",
                            Parentofficedetailid = ParentOfficeDetailId
                        };
                        dbcontext.Officesdetails.Add(detail);
                    }
                }

                await dbcontext.SaveChangesAsync();
                return Json(new { status = true, message = $"{areas.Count} detail(s) added." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error adding office details");
                return StatusCode(500, new { status = false, message = ex.Message });
            }
        }
        [Route("api/updateofficedetail")]
        [HttpPost]
        public async Task<IActionResult> UpdateOfficeDetail([FromForm] int OfficeDetailId, [FromForm] string AreaName, [FromForm] int DivisionCode, [FromForm] int DistrictCode)
        {
            try
            {
                var officer = GetOfficerDetails();
                if (officer == null || officer.Department <= 0)
                    return BadRequest(new { status = false, message = "Invalid officer." });

                var detail = await dbcontext.Officesdetails
                    .Include(d => d.Office)
                    .FirstOrDefaultAsync(d => d.Officedetailid == OfficeDetailId);

                if (detail == null)
                    return NotFound(new { status = false, message = "Not found." });

                if (detail.Office.Departmentid != officer.Department)
                    return BadRequest(new { status = false, message = "Access denied." });

                detail.Areaname = AreaName?.Trim() ?? detail.Areaname;
                detail.Divisioncode = DivisionCode;

                if (detail.Office.Accesslevel.Equals("District", StringComparison.OrdinalIgnoreCase))
                {
                    // Look up the district by name in the new division
                    var district = await dbcontext.District
                        .FirstOrDefaultAsync(d => d.Division == DivisionCode
                                                 && d.Districtname == detail.Areaname);
                    if (district == null)
                        return BadRequest(new { status = false, message = "District not found in selected division." });

                    detail.Districtcode = district.Districtid;
                }
                else
                {
                    detail.Districtcode = DistrictCode;
                }

                detail.Officename = $"{detail.Office.Officename} – {detail.Areaname}";

                await dbcontext.SaveChangesAsync();
                return Json(new { status = true, message = "Updated." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error updating");
                return StatusCode(500, new { status = false, message = ex.Message });
            }
        }

        [Route("api/deleteofficedetail")]
        [HttpPost]
        public async Task<IActionResult> DeleteOfficeDetail([FromForm] int OfficeDetailId)
        {
            try
            {
                var officer = GetOfficerDetails();
                if (officer == null || officer.Department <= 0)
                    return BadRequest(new { status = false, message = "Invalid officer." });

                var detail = await dbcontext.Officesdetails
                    .Include(d => d.Office)
                    .FirstOrDefaultAsync(d => d.Officedetailid == OfficeDetailId);

                if (detail == null) return NotFound();
                if (detail.Office.Departmentid != officer.Department) return BadRequest("Access denied.");

                dbcontext.Officesdetails.Remove(detail);
                await dbcontext.SaveChangesAsync();
                return Json(new { status = true, message = "Deleted." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error deleting");
                return StatusCode(500, new { status = false, message = ex.Message });
            }
        }

        #region Eligibility Criteria Management

        /// <summary>
        /// Create a new eligibility criterion
        /// </summary>
        [Route("api/createeligibilitycriteria")]
        [HttpPost]
        public async Task<IActionResult> CreateEligibilityCriteria([FromBody] ExpirationTypes dto)
        {
            try
            {
                var officer = GetOfficerDetails();
                if (officer == null)
                    return Unauthorized(new { status = false, message = "Session expired. Please log in again." });

                if (dto == null)
                    return BadRequest(new { status = false, message = "Invalid payload" });

                if (string.IsNullOrWhiteSpace(dto.ExpirationName))
                    return BadRequest(new { status = false, message = "Criterion name is required" });

                if (string.IsNullOrWhiteSpace(dto.TypeCode))
                    return BadRequest(new { status = false, message = "Type code is required" });

                // TypeCode must be unique
                var duplicate = await dbcontext.ExpirationTypes
                    .AnyAsync(t => t.TypeCode == dto.TypeCode);
                if (duplicate)
                    return Conflict(new { status = false, message = $"TypeCode '{dto.TypeCode}' already exists." });

                // ConditionField should be valid JSON (a JSON object like {"KindOfDisability":"Temporary"})
                // The column is json type - empty strings are not valid JSON, so normalize "" to null.
                string? conditionField = string.IsNullOrWhiteSpace(dto.ConditionField) ? null : dto.ConditionField;
                if (!string.IsNullOrWhiteSpace(conditionField))
                {
                    try { JObject.Parse(conditionField); }
                    catch (JsonException) { return BadRequest(new { status = false, message = "Condition field must be a valid JSON object, e.g. {\"KindOfDisability\":\"Temporary\"}" }); }
                }

                var entity = new ExpirationTypes
                {
                    TypeCode = dto.TypeCode.Trim(),
                    ServiceId = dto.ServiceId,
                    ExpirationName = dto.ExpirationName.Trim(),
                    Description = dto.Description,
                    MessageTemplate = dto.MessageTemplate,
                    BasedOnField = dto.BasedOnField ?? false,
                    ConditionField = conditionField,
                    ValueField = dto.ValueField,
                    ValidityPeriod = dto.ValidityPeriod,
                    ReminderBefore = dto.ReminderBefore,
                    StopPaymentOnExpiry = dto.StopPaymentOnExpiry ?? false,
                    StopPaymentGracePeriod = dto.StopPaymentGracePeriod,
                    IsActive = dto.IsActive ?? true,
                    CreatedAt = DateTime.UtcNow
                };

                dbcontext.ExpirationTypes.Add(entity);
                await dbcontext.SaveChangesAsync();

                return Ok(new { status = true, message = "Eligibility criterion created successfully", data = entity });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error creating eligibility criterion");
                return StatusCode(500, new { status = false, message = "Error creating eligibility criterion: " + ex.Message });
            }
        }

        /// <summary>
        /// Update an existing eligibility criterion
        /// </summary>
        [Route("api/updateeligibilitycriteria/{id:int}")]
        [HttpPut]
        public async Task<IActionResult> UpdateEligibilityCriteria(int id, [FromBody] ExpirationTypes dto)
        {
            try
            {
                var officer = GetOfficerDetails();
                if (officer == null)
                    return Unauthorized(new { status = false, message = "Session expired. Please log in again." });

                var existing = await dbcontext.ExpirationTypes.FindAsync(id);
                if (existing == null)
                    return NotFound(new { status = false, message = "Criterion not found" });

                if (string.IsNullOrWhiteSpace(dto.ExpirationName))
                    return BadRequest(new { status = false, message = "Criterion name is required" });

                if (string.IsNullOrWhiteSpace(dto.TypeCode))
                    return BadRequest(new { status = false, message = "Type code is required" });

                var duplicate = await dbcontext.ExpirationTypes
                    .AnyAsync(t => t.TypeCode == dto.TypeCode && t.Id != id);
                if (duplicate)
                    return Conflict(new { status = false, message = $"TypeCode '{dto.TypeCode}' already exists." });

                if (!string.IsNullOrWhiteSpace(dto.ConditionField))
                {
                    try { JObject.Parse(dto.ConditionField); }
                    catch (JsonException) { return BadRequest(new { status = false, message = "Condition field must be a valid JSON object, e.g. {\"KindOfDisability\":\"Temporary\"}" }); }
                }

                existing.TypeCode = dto.TypeCode.Trim();
                existing.ServiceId = dto.ServiceId;
                existing.ExpirationName = dto.ExpirationName.Trim();
                existing.Description = dto.Description;
                existing.MessageTemplate = dto.MessageTemplate;
                existing.BasedOnField = dto.BasedOnField ?? false;
                existing.ConditionField = string.IsNullOrWhiteSpace(dto.ConditionField) ? null : dto.ConditionField;
                existing.ValueField = dto.ValueField;
                existing.ValidityPeriod = dto.ValidityPeriod;
                existing.ReminderBefore = dto.ReminderBefore;
                existing.StopPaymentOnExpiry = dto.StopPaymentOnExpiry ?? false;
                existing.StopPaymentGracePeriod = dto.StopPaymentGracePeriod;
                existing.IsActive = dto.IsActive ?? true;

                await dbcontext.SaveChangesAsync();

                return Ok(new { status = true, message = "Eligibility criterion updated successfully", data = existing });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error updating eligibility criterion {Id}", id);
                return StatusCode(500, new { status = false, message = "Error updating eligibility criterion: " + ex.Message });
            }
        }

        /// <summary>
        /// Soft-delete (deactivate) an eligibility criterion
        /// </summary>
        [Route("api/deleteeligibilitycriteria/{id:int}")]
        [HttpDelete]
        public async Task<IActionResult> DeleteEligibilityCriteria(int id)
        {
            try
            {
                var officer = GetOfficerDetails();
                if (officer == null)
                    return Unauthorized(new { status = false, message = "Session expired. Please log in again." });

                var existing = await dbcontext.ExpirationTypes.FindAsync(id);
                if (existing == null)
                    return NotFound(new { status = false, message = "Criterion not found" });

                existing.IsActive = false;
                await dbcontext.SaveChangesAsync();

                return Ok(new { status = true, message = "Eligibility criterion deactivated successfully" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error deleting eligibility criterion {Id}", id);
                return StatusCode(500, new { status = false, message = ex.Message });
            }
        }

        #endregion

    }
}