using Newtonsoft.Json.Linq;

namespace SahayataNidhi.Controllers.Test
{
    /// <summary>
    /// Copy of UserController.BuildNestedFromFlat (flat form payload -> nested section/field document),
    /// kept here so the test sandbox does not depend on or modify the real controller.
    /// </summary>
    public static class TestFormBuilder
    {
        public static JObject BuildNestedFromFlat(
            JObject flatDetails,
            JArray formConfig,
            Dictionary<string, string> uploadedFilePaths)   // fieldName -> saved file path
        {
            var result = new JObject();
            var knownNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Pass 0 – collect every field name in config (including unselected branches)
            void Collect(JObject f)
            {
                var n = f["name"]?.ToString();
                if (!string.IsNullOrEmpty(n)) knownNames.Add(n);
                if (f["additionalFields"] is JObject add)
                    foreach (var kv in add)
                        if (kv.Value is JArray arr)
                            foreach (JObject af in arr) Collect(af);
            }
            foreach (JObject sec in formConfig)
                if (sec["fields"] is JArray fs)
                    foreach (JObject f in fs) Collect(f);

            // Pass 1 – walk config, pull values out of the flat object
            JObject BuildField(JObject cfg)
            {
                var name = cfg["name"]?.ToString();
                if (string.IsNullOrEmpty(name)) return null!;

                var type = cfg["type"]?.ToString();

                // ---- FIX: skip hidden dependent enclosures ----
                // The frontend omits these from the flat payload (walk() returns early).
                // If we still emit an empty shell here, UpdateApplicationDetails will
                // see a field with no File and conclude the user "removed" the file,
                // deleting it via helper.DeleteFile(oldFilePath). Skipping them here
                // matches the old processField() behaviour exactly.
                if (type == "enclosure")
                {
                    var isDepToken = cfg["isDependentEnclosure"];
                    bool isDep;
                    if (isDepToken == null || isDepToken.Type == JTokenType.Null)
                        isDep = false;
                    else if (isDepToken.Type == JTokenType.Boolean)
                        isDep = isDepToken.Value<bool>();
                    else
                        isDep = !string.IsNullOrEmpty(isDepToken.ToString());

                    var depField = cfg["dependentField"]?.ToString();

                    if (isDep && !string.IsNullOrEmpty(depField))
                    {
                        var depVal = flatDetails[depField]?.ToString() ?? "";
                        var depValuesArr = cfg["dependentValues"] as JArray ?? new JArray();
                        bool shouldShow = depValuesArr.Any(v =>
                            string.Equals(v?.ToString(), depVal, StringComparison.OrdinalIgnoreCase));

                        if (!shouldShow)
                            return null!;
                    }
                }

                var output = new JObject
                {
                    ["label"] = cfg["label"]?.DeepClone(),
                    ["name"] = name
                };

                JToken selectedValue = null!;

                if (type == "enclosure")
                {
                    selectedValue = flatDetails[name]!;
                    if (selectedValue != null)
                        output["Enclosure"] = selectedValue.DeepClone();

                    if (uploadedFilePaths.TryGetValue(name, out var uploadedPath))
                        output["File"] = uploadedPath;
                    else if (flatDetails.TryGetValue($"{name}_file", out var fileVal))
                        output["File"] = fileVal.DeepClone();           // string path OR null (explicit removal)
                }
                else if (type == "file" ||
                         string.Equals(name, "ApplicantImage", StringComparison.OrdinalIgnoreCase))
                {
                    if (uploadedFilePaths.TryGetValue(name, out var uploadedPath))
                        output["File"] = uploadedPath;
                    else if (flatDetails[name] != null)
                        output["File"] = flatDetails[name]!.DeepClone();
                }
                else
                {
                    output["value"] = flatDetails[name]?.DeepClone() ?? JValue.CreateString("");
                    selectedValue = flatDetails[name]!;
                }

                // additionalFields: only the branch matching the selected value, as an array
                if (cfg["additionalFields"] is JObject addCfg && addCfg.HasValues)
                {
                    var key = selectedValue?.ToString() ?? "";
                    if (addCfg[key] is JArray branch)
                    {
                        var built = new JArray();
                        foreach (JObject af in branch)
                        {
                            var b = BuildField(af);
                            if (b != null) built.Add(b);
                        }
                        output["additionalFields"] = built;
                    }
                }

                return output;
            }

            foreach (JObject section in formConfig)
            {
                var sectionName = section["section"]?.ToString();
                var fields = section["fields"] as JArray;
                if (string.IsNullOrEmpty(sectionName) || fields == null) continue;

                var built = new JArray();
                foreach (JObject fieldCfg in fields)
                {
                    var b = BuildField(fieldCfg);
                    if (b != null) built.Add(b);
                }
                result[sectionName] = built;
            }

            // Pass 2 – dynamic "Other Document" entries (not in config, name pattern CustomDocument_*)
            var dynamicDocs = flatDetails.Properties()
                .Where(p => !p.Name.EndsWith("_file", StringComparison.OrdinalIgnoreCase)
                            && !knownNames.Contains(p.Name)
                            && (p.Value is JValue || p.Value is JArray))
                .ToList();

            if (dynamicDocs.Count > 0)
            {
                if (result["Documents"] is not JArray docs)
                {
                    docs = new JArray();
                    result["Documents"] = docs;
                }

                foreach (var p in dynamicDocs)
                {
                    var entry = new JObject
                    {
                        ["label"] = "Other Document",
                        ["name"] = p.Name,
                        ["Enclosure"] = p.Value.DeepClone()
                    };
                    if (uploadedFilePaths.TryGetValue(p.Name, out var up))
                        entry["File"] = up;
                    else if (flatDetails.TryGetValue($"{p.Name}_file", out var fv))
                        entry["File"] = fv.DeepClone();
                    docs.Add(entry);
                }
            }

            return result;
        }
    }
}
