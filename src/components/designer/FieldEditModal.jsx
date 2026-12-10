  import React, { useState, useEffect } from "react";
  import {
    Dialog,
    DialogTitle,
    DialogContent,
    TextField,
    Typography,
    Button,
    Select,
    MenuItem,
    FormControlLabel,
    Checkbox,
    FormControl,
    InputLabel,
    Box,
    Chip,
    Paper,
    Alert,
    CircularProgress,
    Grid,
    Radio,
    RadioGroup,
    FormHelperText,
    Accordion,
    AccordionSummary,
    AccordionDetails,
    Divider,
  } from "@mui/material";
  import ExpandMoreIcon from "@mui/icons-material/ExpandMore";
  import AddIcon from "@mui/icons-material/Add";
  import AccountTreeOutlinedIcon from "@mui/icons-material/AccountTreeOutlined";
  import {
    validationFunctionsList,
    transformationFunctionsList,
  } from "../../assets/formvalidations";
  import axiosInstance from "../../axiosConfig";
  import { toast } from "react-toastify";
  import { TypeBadge, HelpTip, WIDTH_OPTIONS, FieldPreview } from "./uxHelpers";

  // ---------- Helper: friendly section heading with help popper ----------
  const SectionTitle = ({
    children,
    helpTitle,
    helpText,
    example,
    first = false,
  }) => (
    <Box
      sx={{
        display: "flex",
        alignItems: "center",
        gap: 0.5,
        mt: first ? 1 : 3,
        mb: 1,
      }}
    >
      <Typography
        variant="h6"
        sx={{ fontWeight: 700, color: "#0F172A", fontSize: "1.05rem" }}
      >
        {children}
      </Typography>
      <HelpTip title={helpTitle} text={helpText} example={example} />
    </Box>
  );

  // ---------- Helper Functions ----------
  const fetchDistricts = async () => {
    try {
      const response = await axiosInstance.get("/Base/GetDistricts");
      const data = await response.data;
      if (data.status) return data.districts;
      return [];
    } catch (error) {
      console.error("Error fetching districts:", error);
      return [];
    }
  };

  const getSelectableFields = (sections = [], actionForm = []) => {
    const selectableFields = [];
    const processFields = (fields, parentLabel = "", parentFieldName = "") => {
      fields.forEach((field) => {
        if (
          field.name?.toLowerCase().includes("withhold") ||
          field.label?.toLowerCase().includes("withhold")
        )
          return;
        selectableFields.push({
          id: field.name,
          label: parentLabel ? `${parentLabel} > ${field.label}` : field.label,
          options: field.options || [],
          isAdditional: !!parentFieldName,
          type: field.type,
          parentFieldName: parentFieldName || undefined,
        });
        if (field.additionalFields) {
          Object.values(field.additionalFields).forEach(
            (additionalFieldArray) => {
              processFields(
                additionalFieldArray,
                parentLabel ? `${parentLabel} > ${field.label}` : field.label,
                field.name,
              );
            },
          );
        }
      });
    };
    if (sections?.length > 0)
      sections.forEach((s) => processFields(s.fields || []));
    if (actionForm?.length > 0) processFields(actionForm);
    return selectableFields;
  };

  const fetchFormFieldsFromAPI = async (serviceId) => {
    if (!serviceId) return [];
    try {
      const response = await axiosInstance.get(`/Designer/GetFormElements`, {
        params: { serviceId },
      });
      if (response.data.status && response.data.sections) {
        const allFields = [];
        response.data.sections.forEach((section) => {
          if (section.fields && Array.isArray(section.fields)) {
            section.fields.forEach((field) => {
              if (field.name && field.label) {
                allFields.push({
                  id: field.name,
                  name: field.name,
                  label: field.label,
                  type: field.type || "text",
                  options: field.options || [],
                });
              }
            });
          }
        });
        return allFields;
      }
      return [];
    } catch (error) {
      console.error("Error fetching form fields:", error);
      toast.error("Failed to load form fields");
      return [];
    }
  };

  const cleanDeclarationData = (fieldData) => {
    if (fieldData.isConsentCheckbox && fieldData.type === "checkbox") {
      const cleanedFields = Array.isArray(fieldData.declarationFields)
        ? fieldData.declarationFields
        : [];
      const sanitizedFields = cleanedFields.map((field) => ({
        id: field.id || field.name,
        name: field.name,
        label: field.label || field.name,
        type: field.type || "text",
        required: field.required || false,
        source: field.source || "form_designer",
      }));
      return {
        ...fieldData,
        declarationFields: sanitizedFields,
        declaration: fieldData.declaration || "",
        isDeclaration: true,
      };
    }
    return fieldData;
  };

  const DECLARATION_TEMPLATES = [
    {
      id: 1,
      name: "Standard Declaration",
      template:
        "I hereby declare that the information provided in this application is true, correct and complete to the best of my knowledge and belief.",
    },
    {
      id: 2,
      name: "Detailed Declaration",
      template:
        "I hereby solemnly declare that the particulars furnished by me in this application form are true and correct to the best of my knowledge and belief. I understand that any false information provided may lead to rejection of my application and legal action as per applicable laws.",
    },
    {
      id: 3,
      name: "Short Declaration",
      template:
        "I declare that all information provided herein is accurate and complete.",
    },
    {
      id: 4,
      name: "Legal Declaration",
      template:
        "I do hereby declare that the statements made in this application are true, complete and correct to the best of my knowledge and belief. I am aware that if any of the statements are found to be false or misleading, I will be subject to legal consequences as per prevailing laws.",
    },
    {
      id: 5,
      name: "Customizable Declaration",
      template:
        "I hereby declare that {field1}, {field2} and all other information provided is true to the best of my knowledge.",
    },
  ];

  // ---------- DeclarationConfiguration ----------
  const DeclarationConfiguration = ({
    formData,
    setFormData,
    serviceId,
    allAvailableFields = [],
  }) => {
    const [declarationFields, setDeclarationFields] = useState(
      formData.declarationFields || [],
    );
    const [declarationText, setDeclarationText] = useState(
      formData.declaration || "",
    );
    const [availableFields, setAvailableFields] = useState([]);
    const [searchQuery, setSearchQuery] = useState("");
    const [selectedTemplate, setSelectedTemplate] = useState(null);
    const [declarationOption, setDeclarationOption] = useState(
      formData.declaration
        ? DECLARATION_TEMPLATES.some((t) => t.template === formData.declaration)
          ? "template"
          : "custom"
        : "template",
    );

    useEffect(() => {
      const usedFieldIds = new Set(declarationFields.map((f) => f.id));
      const filteredFields = allAvailableFields
        .filter((f) => f && !usedFieldIds.has(f.id))
        .map((f) => ({
          id: f.id,
          name: f.name,
          label: f.label || f.name,
          type: f.type || "text",
          source: f.source || "form_designer",
        }));
      setAvailableFields(filteredFields);
    }, [allAvailableFields, declarationFields]);

    useEffect(() => {
      if (formData.isConsentCheckbox) {
        setFormData((prev) => ({
          ...prev,
          declarationFields,
          declaration: declarationText,
          isDeclaration: true,
        }));
      }
    }, [
      declarationFields,
      declarationText,
      setFormData,
      formData.isConsentCheckbox,
    ]);

    const handleTemplateSelect = (template) => {
      setSelectedTemplate(template);
      setDeclarationText(template.template);
      setDeclarationOption("template");
    };
    const handleCustomDeclarationChange = (text) => {
      setDeclarationText(text);
      setSelectedTemplate(null);
      setDeclarationOption("custom");
    };

    const handleAddField = (field) => {
      if (field) {
        const fieldData = allAvailableFields.find((f) => f.id === field.id);
        if (fieldData) {
          const newField = {
            id: fieldData.id,
            name: fieldData.name,
            label: fieldData.label || fieldData.name,
            type: fieldData.type || "text",
            source: fieldData.source || "form_designer",
            required: false,
          };
          const updatedFields = [...declarationFields, newField];
          setDeclarationFields(updatedFields);
          if (declarationOption === "custom") {
            setDeclarationText(
              declarationText +
                (declarationText.endsWith(" ") ? "" : " ") +
                `{${fieldData.name}}`,
            );
          }
        }
      }
    };

    const handleRemoveField = (fieldId) => {
      const updatedFields = declarationFields.filter(
        (field) => field.id !== fieldId,
      );
      setDeclarationFields(updatedFields);
      if (declarationOption === "custom") {
        const regex = new RegExp(`\\{${fieldId}\\}`, "g");
        setDeclarationText(
          declarationText.replace(regex, "").replace(/\s+/g, " ").trim(),
        );
      }
    };

    const handleAddPlaceholder = (fieldName) => {
      setDeclarationText(
        declarationText +
          (declarationText.endsWith(" ") ? "" : " ") +
          `{${fieldName}}`,
      );
      setDeclarationOption("custom");
    };

    const filteredFields = availableFields.filter(
      (field) =>
        field.label.toLowerCase().includes(searchQuery.toLowerCase()) ||
        field.name.toLowerCase().includes(searchQuery.toLowerCase()),
    );

    return (
      <Box
        sx={{
          mt: 2,
          p: 3,
          border: "1px solid",
          borderColor: "divider",
          borderRadius: 2,
          bgcolor: "background.paper",
        }}
      >
        <Box sx={{ display: "flex", alignItems: "center", gap: 0.5, mb: 2 }}>
          <Typography
            variant="h6"
            sx={{ fontWeight: 700, color: "primary.main" }}
          >
            Consent text (declaration) settings
          </Typography>
          <HelpTip
            title="Consent text"
            text="The statement the citizen must tick to agree to before submitting. You can insert the citizen's own answers into the text using placeholders."
            example="I declare that {Name}, {DOB} are correct."
          />
        </Box>

        <Box sx={{ mb: 3 }}>
          <Typography variant="subtitle2" sx={{ mb: 1, fontWeight: 600 }}>
            How do you want to write it?
          </Typography>
          <RadioGroup
            value={declarationOption}
            onChange={(e) => setDeclarationOption(e.target.value)}
            row
          >
            <FormControlLabel
              value="template"
              control={<Radio />}
              label="Pick a ready-made template"
            />
            <FormControlLabel
              value="custom"
              control={<Radio />}
              label="Write my own"
            />
          </RadioGroup>
        </Box>

        {declarationOption === "template" && (
          <Box sx={{ mb: 3 }}>
            <Grid container spacing={2}>
              {DECLARATION_TEMPLATES.map((template) => (
                <Grid item xs={12} key={template.id}>
                  <Paper
                    elevation={selectedTemplate?.id === template.id ? 3 : 1}
                    sx={{
                      p: 2,
                      cursor: "pointer",
                      border:
                        selectedTemplate?.id === template.id
                          ? "2px solid"
                          : "1px solid",
                      borderColor:
                        selectedTemplate?.id === template.id
                          ? "primary.main"
                          : "divider",
                      bgcolor:
                        selectedTemplate?.id === template.id
                          ? "primary.light"
                          : "background.paper",
                      "&:hover": {
                        borderColor: "primary.main",
                        bgcolor: "primary.light",
                      },
                    }}
                    onClick={() => handleTemplateSelect(template)}
                  >
                    <Typography
                      variant="subtitle2"
                      sx={{ fontWeight: 600, mb: 1 }}
                    >
                      {template.name}
                    </Typography>
                    <Typography
                      variant="body2"
                      sx={{ fontStyle: "italic", color: "text.secondary" }}
                    >
                      {template.template}
                    </Typography>
                  </Paper>
                </Grid>
              ))}
            </Grid>
          </Box>
        )}

        <Box sx={{ mb: 3 }}>
          <Typography variant="subtitle2" sx={{ mb: 1, fontWeight: 600 }}>
            Insert the citizen's own answers (optional)
          </Typography>
          <Box sx={{ display: "flex", alignItems: "center", mb: 2 }}>
            <TextField
              fullWidth
              size="small"
              placeholder="Search form fields..."
              value={searchQuery}
              onChange={(e) => setSearchQuery(e.target.value)}
              variant="outlined"
              sx={{ mr: 1 }}
            />
          </Box>
          {filteredFields.length > 0 ? (
            <Paper sx={{ maxHeight: 200, overflow: "auto", p: 1, mb: 2 }}>
              {filteredFields.slice(0, 10).map((field) => (
                <Box
                  key={field.id}
                  sx={{
                    display: "flex",
                    alignItems: "center",
                    justifyContent: "space-between",
                    p: 1,
                    mb: 0.5,
                    borderRadius: 1,
                    bgcolor: "grey.50",
                    "&:hover": { bgcolor: "grey.100" },
                  }}
                >
                  <Box>
                    <Typography variant="body2" sx={{ fontWeight: 500 }}>
                      {field.label}
                    </Typography>
                    <Typography variant="caption" color="text.secondary">
                      {field.name} • {field.type}
                    </Typography>
                  </Box>
                  <Button
                    size="small"
                    variant="outlined"
                    onClick={() => handleAddField(field)}
                  >
                    Add
                  </Button>
                </Box>
              ))}
            </Paper>
          ) : (
            <Paper sx={{ p: 2, bgcolor: "warning.light", mb: 2 }}>
              <Typography variant="body2">No matching fields found.</Typography>
            </Paper>
          )}
        </Box>

        {declarationFields.length > 0 && (
          <Box sx={{ mb: 3 }}>
            <Typography variant="subtitle2" sx={{ mb: 1, fontWeight: 600 }}>
              Selected Fields ({declarationFields.length})
            </Typography>
            <Paper sx={{ p: 2, bgcolor: "grey.50" }}>
              <Grid container spacing={1}>
                {declarationFields.map((field) => (
                  <Grid item key={field.id}>
                    <Chip
                      label={`${field.label} ({${field.name}})`}
                      onDelete={() => handleRemoveField(field.id)}
                      size="small"
                      color="primary"
                      variant="outlined"
                    />
                  </Grid>
                ))}
              </Grid>
            </Paper>
          </Box>
        )}

        <Box sx={{ mb: 3 }}>
          <Typography variant="subtitle2" sx={{ mb: 1, fontWeight: 600 }}>
            {declarationOption === "template"
              ? "Selected Declaration"
              : "Custom Declaration"}
          </Typography>
          <TextField
            fullWidth
            multiline
            rows={4}
            value={declarationText}
            onChange={(e) => handleCustomDeclarationChange(e.target.value)}
            placeholder="Enter your declaration text here. Use {fieldName} to insert field placeholders."
            sx={{ mb: 1 }}
          />
        </Box>

        {declarationFields.length > 0 && (
          <Box sx={{ mb: 3 }}>
            <Typography
              variant="caption"
              sx={{ display: "block", mb: 1, fontWeight: 600 }}
            >
              Quick Insert Placeholders:
            </Typography>
            <Box sx={{ display: "flex", flexWrap: "wrap", gap: 1 }}>
              {declarationFields.map((field) => (
                <Chip
                  key={field.id}
                  label={`{${field.name}}`}
                  size="small"
                  onClick={() => handleAddPlaceholder(field.name)}
                  sx={{ cursor: "pointer" }}
                />
              ))}
            </Box>
          </Box>
        )}

        <Box sx={{ mt: 3, p: 2, bgcolor: "grey.100", borderRadius: 2 }}>
          <Typography variant="subtitle2" sx={{ mb: 1, fontWeight: 600 }}>
            Preview:
          </Typography>
          <Paper sx={{ p: 3, bgcolor: "white" }}>
            <Typography variant="body2" sx={{ fontStyle: "italic" }}>
              {declarationFields.reduce(
                (text, field) =>
                  text.replace(
                    new RegExp(`\\{${field.name}\\}`, "g"),
                    `[${field.label}]`,
                  ),
                declarationText,
              )}
            </Typography>
          </Paper>
        </Box>
      </Box>
    );
  };

  // ========== Follow-up Fields Manager Component ==========
  const FollowUpFieldsManager = ({
    fieldData,
    setFieldData,
    sections,
    serviceId,
    availableFormFields,
  }) => {
    const [selectedOption, setSelectedOption] = useState(
      fieldData.options?.length > 0 ? fieldData.options[0].value : "",
    );
    const [nestedEditingField, setNestedEditingField] = useState(null);

    const currentFields = fieldData.additionalFields?.[selectedOption] || [];

    const addNestedField = () => {
      const newField = {
        id: `field-${Date.now()}-${Math.random().toString(36).substr(2, 9)}`,
        type: "text",
        label: "New follow-up field",
        name: `NewField_${Date.now()}`,
        span: 12,
        options: [],
        validationFunctions: [],
        transformationFunctions: [],
        additionalFields: {},
        required: false,
      };
      setFieldData((prev) => ({
        ...prev,
        additionalFields: {
          ...prev.additionalFields,
          [selectedOption]: [
            ...(prev.additionalFields?.[selectedOption] || []),
            newField,
          ],
        },
      }));
    };

    const updateNestedField = (updatedField) => {
      setFieldData((prev) => ({
        ...prev,
        additionalFields: {
          ...prev.additionalFields,
          [selectedOption]:
            prev.additionalFields?.[selectedOption]?.map((f) =>
              f.id === updatedField.id ? updatedField : f,
            ) || [],
        },
      }));
      setNestedEditingField(null);
    };

    const removeNestedField = (fieldId) => {
      setFieldData((prev) => ({
        ...prev,
        additionalFields: {
          ...prev.additionalFields,
          [selectedOption]:
            prev.additionalFields?.[selectedOption]?.filter(
              (f) => f.id !== fieldId,
            ) || [],
        },
      }));
    };

    const handleOptionChange = (e) => {
      setSelectedOption(e.target.value);
      setNestedEditingField(null);
    };

    const selectedOptionLabel =
      fieldData.options?.find((o) => o.value === selectedOption)?.label ||
      selectedOption;

    return (
      <Box>
        <FormControl fullWidth size="small" sx={{ mb: 2 }}>
          <InputLabel>When the citizen chooses...</InputLabel>
          <Select
            value={selectedOption}
            label="When the citizen chooses..."
            onChange={handleOptionChange}
          >
            {fieldData.options?.map((opt) => (
              <MenuItem key={opt.value} value={opt.value}>
                {opt.label}
              </MenuItem>
            ))}
          </Select>
        </FormControl>

        <Box
          sx={{
            bgcolor: "#F8FAFC",
            p: 2,
            borderRadius: 2,
            border: "1px dashed #CBD5E1",
          }}
        >
          {currentFields.length === 0 ? (
            <Typography
              variant="body2"
              sx={{ color: "#64748B", textAlign: "center", py: 2 }}
            >
              No follow-up fields for "{selectedOptionLabel}" yet.
            </Typography>
          ) : (
            currentFields.map((field) => (
              <Paper
                key={field.id}
                elevation={0}
                sx={{
                  p: 1.5,
                  mb: 1,
                  border: "1px solid #E2E8F0",
                  borderRadius: 1,
                  display: "flex",
                  justifyContent: "space-between",
                  alignItems: "center",
                  bgcolor: "white",
                }}
              >
                <Box>
                  <Typography variant="body2" sx={{ fontWeight: 600 }}>
                    {field.label}
                  </Typography>
                  <Typography variant="caption" color="text.secondary">
                    {field.type}
                  </Typography>
                </Box>
                <Box sx={{ display: "flex", gap: 1 }}>
                  <Button
                    size="small"
                    variant="outlined"
                    onClick={() => setNestedEditingField(field)}
                  >
                    Edit
                  </Button>
                  <Button
                    size="small"
                    variant="outlined"
                    color="error"
                    onClick={() => removeNestedField(field.id)}
                  >
                    Remove
                  </Button>
                </Box>
              </Paper>
            ))
          )}
          <Button
            fullWidth
            variant="outlined"
            startIcon={<AddIcon />}
            onClick={addNestedField}
            sx={{
              mt: 1,
              textTransform: "none",
              borderColor: "#CBD5E1",
              color: "#475569",
              "&:hover": {
                borderColor: "#2562E9",
                color: "#2562E9",
                bgcolor: "#EFF6FF",
              },
            }}
          >
            Add follow-up field
          </Button>
        </Box>

        {nestedEditingField && (
          <FieldEditModal
            selectedField={nestedEditingField}
            sections={sections}
            onClose={() => setNestedEditingField(null)}
            updateField={updateNestedField}
            serviceId={serviceId}
            availableFormFields={availableFormFields}
          />
        )}
      </Box>
    );
  };

  // ========== MAIN COMPONENT ==========
  const FieldEditModal = ({
    selectedField,
    sections = [],
    actionForm = [],
    onClose,
    updateField,
    serviceId,
    availableFormFields = [],
  }) => {
    const [dependentOn, setDependentOn] = useState(
      selectedField?.dependentOn || "",
    );
    const [formData, setFormData] = useState({
      id: selectedField?.id || `field-${Date.now()}`,
      type: selectedField?.type || "text",
      label: selectedField?.label || "New Field",
      name: selectedField?.name || `NewField_${Date.now()}`,
      minLength: selectedField?.minLength ?? 5,
      maxLength: selectedField?.maxLength ?? 50,
      options: Array.isArray(selectedField?.options) ? selectedField.options : [],
      span: selectedField?.span ?? 12,
      validationFunctions: Array.isArray(selectedField?.validationFunctions)
        ? selectedField.validationFunctions
        : [],
      transformationFunctions: Array.isArray(
        selectedField?.transformationFunctions,
      )
        ? selectedField.transformationFunctions
        : [],
      additionalFields: selectedField?.additionalFields || {}, // 🔥 ADDED: Preserve follow-up fields
      accept: selectedField?.accept || "",
      editable: selectedField?.editable ?? true,
      value: selectedField?.value ?? undefined,
      optionsType:
        selectedField?.optionsType ||
        (selectedField?.type === "select" ? "independent" : ""),
      dependentOn: selectedField?.dependentOn || "",
      dependentOptions: selectedField?.dependentOptions || {},
      dependentTable: selectedField?.dependentTable || "",
      isDependentEnclosure: selectedField?.isDependentEnclosure || false,
      dependentField: selectedField?.dependentField || "",
      dependentValues: selectedField?.dependentValues || [],
      checkboxLayout: selectedField?.checkboxLayout || "vertical",
      isConsentCheckbox: selectedField?.isConsentCheckbox ?? false,
      declaration: selectedField?.declaration || "",
      required: selectedField?.required ?? false,
      isCheckboxDependent: selectedField?.isCheckboxDependent ?? false,
      checkboxDependentOn: selectedField?.checkboxDependentOn || "",
      checkboxDependentValue: selectedField?.checkboxDependentValue || "",
      isDeclaration: selectedField?.isDeclaration || false,
      declarationFields: Array.isArray(selectedField?.declarationFields)
        ? selectedField.declarationFields
        : [],
      isOfficeField:
        selectedField?.isOfficeField !== undefined
          ? selectedField.isOfficeField
          : false,
      officeTypeId:
        selectedField?.officeTypeId !== undefined
          ? selectedField.officeTypeId
          : "",
      enableConditionalVisibility:
        selectedField?.enableConditionalVisibility || false,
      conditionalField: selectedField?.conditionalField || "",
      conditionalValues: selectedField?.conditionalValues || [],
      enableValueDependency: selectedField?.enableValueDependency || false,
      valueDependentOn: selectedField?.valueDependentOn || "",
      dateGreaterThanConfig: selectedField?.dateGreaterThanConfig || null,
    });

    const [optionInputText, setOptionInputText] = useState(
      formData.options.map((opt) => opt.label).join(";"),
    );
    const initialIsDependentMinLength =
      typeof selectedField?.minLength === "object" &&
      selectedField?.minLength?.dependentOn;
    const [isDependentMinLength, setIsDependentMinLength] = useState(
      initialIsDependentMinLength,
    );
    const [secondaryMinLengthDependentOn, setSecondaryMinLengthDependentOn] =
      useState(
        typeof selectedField?.minLength === "object"
          ? selectedField.minLength.secondaryDependentOn || ""
          : "",
      );
    const initialIsDependentMaxLength =
      typeof selectedField?.maxLength === "object" &&
      selectedField?.maxLength?.dependentOn;
    const [isDependentMaxLength, setIsDependentMaxLength] = useState(
      initialIsDependentMaxLength,
    );
    const [secondaryMaxLengthDependentOn, setSecondaryMaxLengthDependentOn] =
      useState(
        typeof selectedField?.maxLength === "object"
          ? selectedField.maxLength.secondaryDependentOn || ""
          : "",
      );
    const [dependentOptionInputs, setDependentOptionInputs] = useState({});
    const [availableFields, setAvailableFields] = useState(availableFormFields);
    const [isFetchingFormFields, setIsFetchingFormFields] = useState(false);
    const [officeTypes, setOfficeTypes] = useState([]);
    const [loadingOfficeTypes, setLoadingOfficeTypes] = useState(false);
    const [availableTables, setAvailableTables] = useState([]);
    const [loadingTables, setLoadingTables] = useState(false);

    const isWorkflowContext = sections.length === 0 && actionForm.length > 0;
    const selectableFields = getSelectableFields(sections, actionForm);
    const filteredSelectableFields = selectableFields.filter(
      (field) => field.id !== selectedField?.name,
    );
    const [enableValueDependency, setEnableValueDependency] = useState(
      selectedField?.enableValueDependency || false,
    );
    const [valueDependentOn, setValueDependentOn] = useState(
      selectedField?.valueDependentOn || "",
    );

    useEffect(() => {
      const fetchTables = async () => {
        setLoadingTables(true);
        try {
          const response = await axiosInstance.get("/Designer/GetTables");
          if (response.data && Array.isArray(response.data))
            setAvailableTables(response.data);
          else setAvailableTables([]);
        } catch (error) {
          console.error("Error fetching tables:", error);
          toast.error("Failed to load database tables");
          setAvailableTables([]);
        } finally {
          setLoadingTables(false);
        }
      };
      fetchTables();
    }, []);

    useEffect(() => {
      async function fetchFields() {
        if (serviceId && availableFormFields.length === 0) {
          setIsFetchingFormFields(true);
          const fields = await fetchFormFieldsFromAPI(serviceId);
          setAvailableFields(fields);
          setIsFetchingFormFields(false);
        } else if (availableFormFields.length > 0) {
          setAvailableFields(availableFormFields);
        }
      }
      fetchFields();
    }, [serviceId, availableFormFields]);

    useEffect(() => {
      const fetchOfficeTypes = async () => {
        setLoadingOfficeTypes(true);
        try {
          const response = await axiosInstance.get("/Base/GetOfficesType");
          setOfficeTypes(response.data.officesType || []);
        } catch (error) {
          console.error("Error fetching office types:", error);
          toast.error("Failed to load office types");
        } finally {
          setLoadingOfficeTypes(false);
        }
      };
      fetchOfficeTypes();
    }, []);

    useEffect(() => {
      if (!formData.isConsentCheckbox && formData.type === "checkbox") {
        setFormData((prev) => ({
          ...prev,
          declaration: "",
          isDeclaration: false,
          declarationFields: [],
        }));
      } else if (formData.isConsentCheckbox && formData.type === "checkbox") {
        setFormData((prev) => ({ ...prev, isDeclaration: true }));
      }
    }, [formData.isConsentCheckbox, formData.type]);

    const handleDistrictCheckboxChange = async (e) => {
      const checked = e.target.checked;
      if (checked) {
        const districts = await fetchDistricts();
        const districtOptions = districts.map((d) => ({
          value: d.districtId,
          label: d.districtName,
        }));
        setFormData((prev) => ({
          ...prev,
          options: [
            { value: "Please Select", label: "Please Select" },
            ...districtOptions,
          ],
          optionsType: "independent",
        }));
        setOptionInputText(districtOptions.map((opt) => opt.label).join(";"));
      } else {
        setFormData((prev) => ({ ...prev, options: [], optionsType: "" }));
        setOptionInputText("");
      }
    };

    const validateField = (fieldData) => {
      if (
        fieldData.label?.toLowerCase().includes("withhold") ||
        fieldData.name?.toLowerCase().includes("withhold")
      ) {
        toast.error("Field label or name cannot include 'withhold'.");
        return false;
      }
      return true;
    };

    const saveChanges = () => {
      if (!validateField(formData)) return;
      let finalFormData = {
        ...formData,
        options: formData.isConsentCheckbox ? [] : formData.options,
        optionsType: formData.isConsentCheckbox ? "" : formData.optionsType,
        dependentOn: formData.isConsentCheckbox ? "" : formData.dependentOn,
        dependentOptions: formData.isConsentCheckbox
          ? {}
          : formData.dependentOptions,
        dependentTable: enableValueDependency ? formData.dependentTable : "",
        isCheckboxDependent:
          formData.type === "checkbox" ? formData.isCheckboxDependent : false,
        checkboxDependentOn:
          formData.type === "checkbox" && formData.isCheckboxDependent
            ? formData.checkboxDependentOn
            : "",
        checkboxDependentValue:
          formData.type === "checkbox" && formData.isCheckboxDependent
            ? formData.checkboxDependentValue
            : "",
        isOfficeField: formData.isOfficeField,
        officeTypeId: formData.isOfficeField ? formData.officeTypeId : undefined,
        enableConditionalVisibility: formData.enableConditionalVisibility,
        conditionalField: formData.enableConditionalVisibility
          ? formData.conditionalField
          : "",
        conditionalValues: formData.enableConditionalVisibility
          ? formData.conditionalValues
          : [],
        enableValueDependency: enableValueDependency,
        valueDependentOn: enableValueDependency ? valueDependentOn : "",
      };
      if (formData.type === "checkbox" && formData.isConsentCheckbox) {
        finalFormData = {
          ...finalFormData,
          isDeclaration: true,
          declaration: formData.declaration || "",
          declarationFields: Array.isArray(formData.declarationFields)
            ? formData.declarationFields
            : [],
        };
      } else {
        delete finalFormData.declaration;
        delete finalFormData.declarationFields;
        delete finalFormData.isDeclaration;
      }
      if (finalFormData.declarationFields?.length === 0)
        delete finalFormData.declarationFields;
      if (!finalFormData.declaration?.trim()) delete finalFormData.declaration;
      finalFormData = cleanDeclarationData(finalFormData);
      updateField(finalFormData);
      onClose();
    };

    const renderPrimaryConfigPanel = (
      lengthObject,
      setLengthObject,
      primaryFieldId,
      secondaryFieldId,
      label = "Value",
    ) => {
      const primaryField = selectableFields.find((f) => f.id === primaryFieldId);
      const secondaryField = selectableFields.find(
        (f) => f.id === secondaryFieldId,
      );
      if (!primaryField || !secondaryField) return null;
      const primaryOptions = primaryField.options || [];
      const secondaryOptions = secondaryField.options || [];
      if (primaryOptions.length === 0)
        return (
          <Alert severity="warning" sx={{ mt: 2 }}>
            The primary field must have defined options.
          </Alert>
        );

      const getPrimaryConfig = (primaryValue) => {
        const config = lengthObject?.primaryConfig?.[primaryValue] || {};
        return {
          useSecondary: config.useSecondary || false,
          singleValue: config.singleValue || "",
          secondaryValues: config.secondaryValues || {},
        };
      };

      return (
        <Box sx={{ mt: 2 }}>
          <Typography variant="subtitle2" gutterBottom>
            Set the {label.toLowerCase()} for each answer of "{primaryField.label}
            ":
          </Typography>
          {primaryOptions.map((primOpt) => {
            const config = getPrimaryConfig(primOpt.value);
            const useSecondary = config.useSecondary;
            return (
              <Paper key={primOpt.value} sx={{ p: 2, mb: 2, bgcolor: "grey.50" }}>
                <Box
                  sx={{
                    display: "flex",
                    alignItems: "center",
                    mb: 1,
                    flexWrap: "wrap",
                  }}
                >
                  <Typography variant="subtitle2" sx={{ fontWeight: 600, mr: 2 }}>
                    If citizen chooses "{primOpt.label}"
                  </Typography>
                  {secondaryOptions.length > 0 && (
                    <FormControlLabel
                      control={
                        <Checkbox
                          checked={useSecondary}
                          onChange={(e) => {
                            const checked = e.target.checked;
                            setLengthObject((prev) => ({
                              ...prev,
                              primaryConfig: {
                                ...prev.primaryConfig,
                                [primOpt.value]: {
                                  ...prev.primaryConfig?.[primOpt.value],
                                  useSecondary: checked,
                                },
                              },
                            }));
                          }}
                        />
                      }
                      label={`Also depends on "${secondaryField.label}"`}
                    />
                  )}
                </Box>
                {!useSecondary ? (
                  <TextField
                    fullWidth
                    size="small"
                    type="number"
                    label={`${label} when "${primOpt.label}"`}
                    value={config.singleValue}
                    onChange={(e) => {
                      const newVal = parseInt(e.target.value, 10) || 0;
                      setLengthObject((prev) => ({
                        ...prev,
                        primaryConfig: {
                          ...prev.primaryConfig,
                          [primOpt.value]: {
                            ...prev.primaryConfig?.[primOpt.value],
                            singleValue: newVal,
                          },
                        },
                      }));
                    }}
                    inputProps={{ min: 0 }}
                  />
                ) : (
                  <Grid container spacing={2}>
                    {secondaryOptions.map((secOpt) => (
                      <Grid item xs={6} sm={4} key={secOpt.value}>
                        <TextField
                          fullWidth
                          size="small"
                          type="number"
                          label={`When "${secOpt.label}"`}
                          value={config.secondaryValues?.[secOpt.value] || ""}
                          onChange={(e) => {
                            const newVal = parseInt(e.target.value, 10) || 0;
                            setLengthObject((prev) => ({
                              ...prev,
                              primaryConfig: {
                                ...prev.primaryConfig,
                                [primOpt.value]: {
                                  ...prev.primaryConfig?.[primOpt.value],
                                  secondaryValues: {
                                    ...prev.primaryConfig?.[primOpt.value]
                                      ?.secondaryValues,
                                    [secOpt.value]: newVal,
                                  },
                                },
                              },
                            }));
                          }}
                          inputProps={{ min: 0 }}
                        />
                      </Grid>
                    ))}
                  </Grid>
                )}
              </Paper>
            );
          })}
        </Box>
      );
    };

    return (
      <Dialog
        open={true}
        onClose={onClose}
        aria-labelledby="form-dialog-title"
        PaperProps={{ style: { width: "90%", maxWidth: 900 } }}
      >
        <DialogTitle id="form-dialog-title">
          <Box sx={{ display: "flex", alignItems: "center", gap: 1, mb: 0.5 }}>
            <Typography variant="h6" sx={{ fontWeight: 800, color: "#0F172A" }}>
              Edit field
            </Typography>
            <TypeBadge type={formData.type} />
          </Box>
          <Typography variant="body2" sx={{ color: "#64748B", fontWeight: 400 }}>
            Changes apply to the form canvas when you press <b>"Apply to Form"</b>
            . Nothing is published until you press <b>"Save Service"</b> on the
            builder page.
          </Typography>
        </DialogTitle>
        <DialogContent>
          <Box sx={{ mb: 3, mt: 1 }}>
            <FieldPreview field={formData} />
          </Box>

          <SectionTitle
            first
            helpTitle="field basics"
            helpText="The label is what the citizen reads. The name is the internal code used by the system — avoid spaces."
            example="Label: 'Applicant Name' • Name: 'ApplicantName'"
          >
            What the field asks
          </SectionTitle>
          <TextField
            fullWidth
            label="field label (shown to citizen)"
            value={formData.label}
            onChange={(e) =>
              setFormData((prev) => ({ ...prev, label: e.target.value }))
            }
            margin="dense"
          />
          <TextField
            fullWidth
            label="Internal name (for system use)"
            value={formData.name}
            onChange={(e) =>
              setFormData((prev) => ({ ...prev, name: e.target.value }))
            }
            margin="dense"
            helperText="No spaces. Example: ApplicantName"
          />

          <SectionTitle
            helpTitle="Type of answer"
            helpText="Choose how the citizen answers: typing text, picking from a dropdown, uploading a file, etc."
          >
            Type of answer
          </SectionTitle>
          <FormControl fullWidth margin="dense">
            <InputLabel id="field-type-label">Type of answer</InputLabel>
            <Select
              labelId="field-type-label"
              value={formData.type}
              label="Type of answer"
              onChange={(e) => {
                const newType = e.target.value;
                setFormData((prev) => ({
                  ...prev,
                  type: newType,
                  options:
                    newType === "select"
                      ? [{ value: "Please Select", label: "Please Select" }]
                      : [],
                  optionsType: newType === "select" ? "independent" : "",
                  isConsentCheckbox:
                    newType === "checkbox" ? prev.isConsentCheckbox : false,
                  declaration:
                    newType === "checkbox" && prev.isConsentCheckbox
                      ? prev.declaration
                      : "",
                  isDeclaration:
                    newType === "checkbox" && prev.isConsentCheckbox
                      ? prev.isDeclaration
                      : false,
                  declarationFields:
                    newType === "checkbox" && prev.isConsentCheckbox
                      ? prev.declarationFields
                      : [],
                  accept:
                    newType === "file" ||
                    (newType === "select" && prev.isDependentEnclosure)
                      ? prev.accept
                      : "",
                  isCheckboxDependent:
                    newType === "checkbox" ? prev.isCheckboxDependent : false,
                  checkboxDependentOn:
                    newType === "checkbox" ? prev.checkboxDependentOn : "",
                  checkboxDependentValue:
                    newType === "checkbox" ? prev.checkboxDependentValue : "",
                  isOfficeField: prev.isOfficeField,
                  officeTypeId: prev.officeTypeId,
                  enableValueDependency: false,
                  valueDependentOn: "",
                  dependentTable: "",
                }));
                setEnableValueDependency(false);
                setValueDependentOn("");
              }}
            >
              <MenuItem value="text">Typed text</MenuItem>
              <MenuItem value="email">Email address</MenuItem>
              <MenuItem value="select">Dropdown choice</MenuItem>
              <MenuItem value="checkbox">Tick box</MenuItem>
              <MenuItem value="file">File upload</MenuItem>
              <MenuItem value="date">Date picker</MenuItem>
              <MenuItem value="enclosure">Attachment group</MenuItem>
            </Select>
          </FormControl>

          <FormControl fullWidth margin="dense">
            <InputLabel id="span-label">Width on the form</InputLabel>
            <Select
              labelId="span-label"
              value={formData.span}
              label="Width on the form"
              onChange={(e) =>
                setFormData((prev) => ({
                  ...prev,
                  span: parseInt(e.target.value, 10) || 12,
                }))
              }
            >
              {WIDTH_OPTIONS.map((w) => (
                <MenuItem key={w.value} value={w.value}>
                  {w.label}
                </MenuItem>
              ))}
              {!WIDTH_OPTIONS.some((w) => w.value === formData.span) && (
                <MenuItem value={formData.span}>
                  Custom ({formData.span})
                </MenuItem>
              )}
            </Select>
            <FormHelperText>
              How much horizontal space this field takes on the citizen's form.
            </FormHelperText>
          </FormControl>

          <Box sx={{ mt: 2, p: 2, bgcolor: "grey.50", borderRadius: 1 }}>
            <Box sx={{ display: "flex", alignItems: "center", gap: 0.5, mb: 1 }}>
              <Typography variant="h6" sx={{ fontWeight: 700, fontSize: "1rem" }}>
                Office lookup settings
              </Typography>
              <HelpTip
                title="Office field"
                text="Turn this on when the answer must be an office from the department's office list, instead of free text."
              />
            </Box>
            <FormControlLabel
              control={
                <Checkbox
                  checked={formData.isOfficeField}
                  onChange={(e) => {
                    const checked = e.target.checked;
                    setFormData((prev) => ({
                      ...prev,
                      isOfficeField: checked,
                      officeTypeId: checked ? prev.officeTypeId : "",
                    }));
                  }}
                />
              }
              label="This field asks for an Office"
            />
            {formData.isOfficeField && (
              <FormControl fullWidth margin="dense">
                <InputLabel id="office-type-label">Which office list?</InputLabel>
                <Select
                  labelId="office-type-label"
                  value={formData.officeTypeId}
                  label="Which office list?"
                  onChange={(e) =>
                    setFormData((prev) => ({
                      ...prev,
                      officeTypeId: e.target.value,
                    }))
                  }
                  disabled={loadingOfficeTypes}
                >
                  <MenuItem value="">
                    <em>Select office list</em>
                  </MenuItem>
                  {loadingOfficeTypes ? (
                    <MenuItem disabled>Loading...</MenuItem>
                  ) : (
                    officeTypes.map((office) => (
                      <MenuItem key={office.officeid} value={office.officeid}>
                        {office.officename ||
                          office.officenameshort ||
                          `Office ${office.officeid}`}
                      </MenuItem>
                    ))
                  )}
                </Select>
              </FormControl>
            )}
          </Box>

          <Box sx={{ mt: 2, border: "1px solid #e0e0e0", borderRadius: 1, p: 2 }}>
            <Box sx={{ display: "flex", alignItems: "center", gap: 0.5 }}>
              <Typography variant="h6" sx={{ fontWeight: 700, fontSize: "1rem" }}>
                Answer length rules
              </Typography>
              <HelpTip
                title="Length rules"
                text="The minimum and maximum number of characters the citizen's answer may have. Advanced: the limits can change based on another field's answer."
              />
            </Box>
            <Box sx={{ mt: 1 }}>
              <Typography variant="body2" fontWeight="bold">
                Minimum characters
              </Typography>
              {!isWorkflowContext && (
                <FormControlLabel
                  control={
                    <Checkbox
                      checked={isDependentMinLength}
                      onChange={(e) => {
                        const checked = e.target.checked;
                        setIsDependentMinLength(checked);
                        if (!checked) {
                          setFormData((prev) => ({ ...prev, minLength: 5 }));
                          setSecondaryMinLengthDependentOn("");
                        } else {
                          setFormData((prev) => ({
                            ...prev,
                            minLength: { dependentOn: "" },
                          }));
                        }
                      }}
                    />
                  }
                  label="Change the limit based on another field (advanced)"
                />
              )}
              {isDependentMinLength && !isWorkflowContext ? (
                <Box sx={{ mt: 1 }}>
                  <FormControl fullWidth margin="dense">
                    <InputLabel>Depending on field</InputLabel>
                    <Select
                      value={
                        typeof formData.minLength === "object"
                          ? formData.minLength.dependentOn || ""
                          : ""
                      }
                      label="Depending on field"
                      onChange={(e) => {
                        const newPrimary = e.target.value;
                        setFormData((prev) => ({
                          ...prev,
                          minLength: {
                            dependentOn: newPrimary,
                            secondaryDependentOn: "",
                          },
                        }));
                        setSecondaryMinLengthDependentOn("");
                      }}
                    >
                      <MenuItem value="">
                        <em>Select a field</em>
                      </MenuItem>
                      {filteredSelectableFields.map((field) => (
                        <MenuItem key={field.id} value={field.id}>
                          {field.label} ({field.type})
                        </MenuItem>
                      ))}
                    </Select>
                  </FormControl>
                  {typeof formData.minLength === "object" &&
                    formData.minLength.dependentOn && (
                      <>
                        <FormControl fullWidth margin="dense">
                          <InputLabel>Second field (optional)</InputLabel>
                          <Select
                            value={secondaryMinLengthDependentOn}
                            label="Second field (optional)"
                            onChange={(e) => {
                              const newSecondary = e.target.value;
                              setSecondaryMinLengthDependentOn(newSecondary);
                              setFormData((prev) => ({
                                ...prev,
                                minLength: {
                                  ...prev.minLength,
                                  secondaryDependentOn: newSecondary || undefined,
                                },
                              }));
                            }}
                          >
                            <MenuItem value="">
                              <em>None</em>
                            </MenuItem>
                            {filteredSelectableFields
                              .filter(
                                (f) => f.id !== formData.minLength.dependentOn,
                              )
                              .map((field) => (
                                <MenuItem key={field.id} value={field.id}>
                                  {field.label} ({field.type})
                                </MenuItem>
                              ))}
                          </Select>
                        </FormControl>
                        {!secondaryMinLengthDependentOn ? (
                          <>
                            {(() => {
                              const primarySource = selectableFields.find(
                                (f) => f.id === formData.minLength.dependentOn,
                              );
                              if (primarySource?.options?.length > 0) {
                                return primarySource.options.map((option) => (
                                  <TextField
                                    key={option.value}
                                    fullWidth
                                    label={`Minimum characters when "${option.label}"`}
                                    type="number"
                                    value={
                                      formData.minLength?.[option.value] || ""
                                    }
                                    onChange={(e) => {
                                      const newValue =
                                        parseInt(e.target.value, 10) || 0;
                                      setFormData((prev) => ({
                                        ...prev,
                                        minLength: {
                                          ...prev.minLength,
                                          [option.value]: newValue,
                                        },
                                      }));
                                    }}
                                    margin="dense"
                                  />
                                ));
                              }
                              return (
                                <TextField
                                  fullWidth
                                  label="Minimum Length Condition"
                                  value={formData.minLength?.condition || ""}
                                  onChange={(e) =>
                                    setFormData((prev) => ({
                                      ...prev,
                                      minLength: {
                                        ...prev.minLength,
                                        condition: e.target.value,
                                      },
                                    }))
                                  }
                                  margin="dense"
                                  placeholder="e.g., 'Not empty'"
                                />
                              );
                            })()}
                          </>
                        ) : (
                          renderPrimaryConfigPanel(
                            formData.minLength,
                            (updater) =>
                              setFormData((prev) => ({
                                ...prev,
                                minLength:
                                  typeof updater === "function"
                                    ? updater(prev.minLength)
                                    : updater,
                              })),
                            formData.minLength.dependentOn,
                            secondaryMinLengthDependentOn,
                            "Minimum characters",
                          )
                        )}
                      </>
                    )}
                </Box>
              ) : (
                <TextField
                  fullWidth
                  label="Minimum characters"
                  type="number"
                  value={
                    typeof formData.minLength === "number"
                      ? formData.minLength
                      : 5
                  }
                  onChange={(e) =>
                    setFormData((prev) => ({
                      ...prev,
                      minLength: parseInt(e.target.value, 10) || 0,
                    }))
                  }
                  margin="dense"
                />
              )}
            </Box>
            <Box sx={{ mt: 2 }}>
              <Typography variant="body2" fontWeight="bold">
                Maximum characters
              </Typography>
              {!isWorkflowContext && (
                <FormControlLabel
                  control={
                    <Checkbox
                      checked={isDependentMaxLength}
                      onChange={(e) => {
                        const checked = e.target.checked;
                        setIsDependentMaxLength(checked);
                        if (!checked) {
                          setFormData((prev) => ({ ...prev, maxLength: 50 }));
                          setSecondaryMaxLengthDependentOn("");
                        } else {
                          setFormData((prev) => ({
                            ...prev,
                            maxLength: { dependentOn: "" },
                          }));
                        }
                      }}
                    />
                  }
                  label="Change the limit based on another field (advanced)"
                />
              )}
              {isDependentMaxLength && !isWorkflowContext ? (
                <Box sx={{ mt: 1 }}>
                  <FormControl fullWidth margin="dense">
                    <InputLabel>Depending on field</InputLabel>
                    <Select
                      value={
                        typeof formData.maxLength === "object"
                          ? formData.maxLength.dependentOn || ""
                          : ""
                      }
                      label="Depending on field"
                      onChange={(e) => {
                        const newPrimary = e.target.value;
                        setFormData((prev) => ({
                          ...prev,
                          maxLength: {
                            dependentOn: newPrimary,
                            secondaryDependentOn: "",
                          },
                        }));
                        setSecondaryMaxLengthDependentOn("");
                      }}
                    >
                      <MenuItem value="">
                        <em>Select a field</em>
                      </MenuItem>
                      {filteredSelectableFields.map((field) => (
                        <MenuItem key={field.id} value={field.id}>
                          {field.label} ({field.type})
                        </MenuItem>
                      ))}
                    </Select>
                  </FormControl>
                  {typeof formData.maxLength === "object" &&
                    formData.maxLength.dependentOn && (
                      <>
                        <FormControl fullWidth margin="dense">
                          <InputLabel>Second field (optional)</InputLabel>
                          <Select
                            value={secondaryMaxLengthDependentOn}
                            label="Second field (optional)"
                            onChange={(e) => {
                              const newSecondary = e.target.value;
                              setSecondaryMaxLengthDependentOn(newSecondary);
                              setFormData((prev) => ({
                                ...prev,
                                maxLength: {
                                  ...prev.maxLength,
                                  secondaryDependentOn: newSecondary || undefined,
                                },
                              }));
                            }}
                          >
                            <MenuItem value="">
                              <em>None</em>
                            </MenuItem>
                            {filteredSelectableFields
                              .filter(
                                (f) => f.id !== formData.maxLength.dependentOn,
                              )
                              .map((field) => (
                                <MenuItem key={field.id} value={field.id}>
                                  {field.label} ({field.type})
                                </MenuItem>
                              ))}
                          </Select>
                        </FormControl>
                        {!secondaryMaxLengthDependentOn ? (
                          <>
                            {(() => {
                              const primarySource = selectableFields.find(
                                (f) => f.id === formData.maxLength.dependentOn,
                              );
                              if (primarySource?.options?.length > 0) {
                                return primarySource.options.map((option) => (
                                  <TextField
                                    key={option.value}
                                    fullWidth
                                    label={`Maximum characters when "${option.label}"`}
                                    type="number"
                                    value={
                                      formData.maxLength?.[option.value] || ""
                                    }
                                    onChange={(e) => {
                                      const newValue =
                                        parseInt(e.target.value, 10) || 0;
                                      setFormData((prev) => ({
                                        ...prev,
                                        maxLength: {
                                          ...prev.maxLength,
                                          [option.value]: newValue,
                                        },
                                      }));
                                    }}
                                    margin="dense"
                                  />
                                ));
                              }
                              return (
                                <TextField
                                  fullWidth
                                  label="Maximum Length Condition"
                                  value={formData.maxLength?.condition || ""}
                                  onChange={(e) =>
                                    setFormData((prev) => ({
                                      ...prev,
                                      maxLength: {
                                        ...prev.maxLength,
                                        condition: e.target.value,
                                      },
                                    }))
                                  }
                                  margin="dense"
                                  placeholder="e.g., 'Not empty'"
                                />
                              );
                            })()}
                          </>
                        ) : (
                          renderPrimaryConfigPanel(
                            formData.maxLength,
                            (updater) =>
                              setFormData((prev) => ({
                                ...prev,
                                maxLength:
                                  typeof updater === "function"
                                    ? updater(prev.maxLength)
                                    : updater,
                              })),
                            formData.maxLength.dependentOn,
                            secondaryMaxLengthDependentOn,
                            "Maximum characters",
                          )
                        )}
                      </>
                    )}
                </Box>
              ) : (
                <TextField
                  fullWidth
                  label="Maximum characters"
                  type="number"
                  value={
                    typeof formData.maxLength === "number"
                      ? formData.maxLength
                      : 50
                  }
                  onChange={(e) =>
                    setFormData((prev) => ({
                      ...prev,
                      maxLength: parseInt(e.target.value, 10) || 50,
                    }))
                  }
                  margin="dense"
                />
              )}
            </Box>
          </Box>

          <Box sx={{ mt: 2, border: "1px solid #e0e0e0", borderRadius: 1, p: 2 }}>
            <Box sx={{ display: "flex", alignItems: "center", gap: 0.5 }}>
              <Typography variant="h6" sx={{ fontWeight: 700, fontSize: "1rem" }}>
                Show / hide based on another answer
              </Typography>
              <HelpTip
                title="Conditional visibility"
                text="Only show this field when the citizen has chosen specific answers in another field."
                example="Show 'Caste Certificate No.' only when 'Caste' = 'OBC'."
              />
            </Box>
            <FormControlLabel
              control={
                <Checkbox
                  checked={formData.enableConditionalVisibility}
                  onChange={(e) =>
                    setFormData((prev) => ({
                      ...prev,
                      enableConditionalVisibility: e.target.checked,
                      conditionalField: e.target.checked
                        ? prev.conditionalField
                        : "",
                      conditionalValues: e.target.checked
                        ? prev.conditionalValues
                        : [],
                    }))
                  }
                />
              }
              label="Only show this field in certain cases"
            />
            {formData.enableConditionalVisibility && (
              <>
                <FormControl fullWidth margin="dense">
                  <InputLabel>Watch which field?</InputLabel>
                  <Select
                    value={formData.conditionalField}
                    label="Watch which field?"
                    onChange={(e) => {
                      const newField = e.target.value;
                      setFormData((prev) => ({
                        ...prev,
                        conditionalField: newField,
                        conditionalValues: [],
                      }));
                    }}
                  >
                    <MenuItem value="">
                      <em>Select a field</em>
                    </MenuItem>
                    {filteredSelectableFields
                      .filter((f) => f.id !== selectedField?.name)
                      .map((field) => (
                        <MenuItem key={field.id} value={field.id}>
                          {field.label} ({field.type})
                        </MenuItem>
                      ))}
                  </Select>
                </FormControl>
                {formData.conditionalField && (
                  <FormControl fullWidth margin="dense">
                    <InputLabel>Show when the answer is one of</InputLabel>
                    <Select
                      multiple
                      value={formData.conditionalValues || []}
                      label="Show when the answer is one of"
                      onChange={(e) =>
                        setFormData((prev) => ({
                          ...prev,
                          conditionalValues: e.target.value,
                        }))
                      }
                      renderValue={(selected) =>
                        selected
                          .map((val) => {
                            const watchField = selectableFields.find(
                              (f) => f.id === formData.conditionalField,
                            );
                            const option = watchField?.options.find(
                              (opt) => opt.value === val,
                            );
                            return option ? option.label : val;
                          })
                          .join(", ")
                      }
                    >
                      {(() => {
                        const watchField = selectableFields.find(
                          (f) => f.id === formData.conditionalField,
                        );
                        if (!watchField?.options?.length) {
                          return (
                            <MenuItem disabled>
                              <em>No options available</em>
                            </MenuItem>
                          );
                        }
                        return watchField.options.map((opt) => (
                          <MenuItem key={opt.value} value={opt.value}>
                            {opt.label}
                          </MenuItem>
                        ));
                      })()}
                    </Select>
                    <Typography variant="caption" sx={{ mt: 1 }}>
                      If no answers are selected, the field will always be shown.
                    </Typography>
                  </FormControl>
                )}
              </>
            )}
          </Box>

          <Box sx={{ mt: 2, border: "1px solid #e0e0e0", borderRadius: 1, p: 2 }}>
            <Box sx={{ display: "flex", alignItems: "center", gap: 0.5 }}>
              <Typography variant="h6" sx={{ fontWeight: 700, fontSize: "1rem" }}>
                Copy answer from another field
              </Typography>
              <HelpTip
                title="Value dependency"
                text="Automatically fills this field with the same answer the citizen gave in another field, so they don't type it twice."
              />
            </Box>
            <FormControlLabel
              control={
                <Checkbox
                  checked={enableValueDependency}
                  onChange={(e) => {
                    const checked = e.target.checked;
                    setEnableValueDependency(checked);
                    setFormData((prev) => ({
                      ...prev,
                      enableValueDependency: checked,
                      valueDependentOn: checked ? prev.valueDependentOn : "",
                      dependentTable: checked ? prev.dependentTable : "",
                    }));
                    if (!checked) setValueDependentOn("");
                  }}
                />
              }
              label="Copy the answer from another field"
            />
            {enableValueDependency && (
              <>
                <FormControl fullWidth margin="dense">
                  <InputLabel>Copy value from field</InputLabel>
                  <Select
                    value={valueDependentOn}
                    label="Copy value from field"
                    onChange={(e) => {
                      const newSource = e.target.value;
                      setValueDependentOn(newSource);
                      setFormData((prev) => ({
                        ...prev,
                        valueDependentOn: newSource,
                      }));
                    }}
                  >
                    <MenuItem value="">
                      <em>Select a field</em>
                    </MenuItem>
                    {filteredSelectableFields
                      .filter((f) => f.id !== selectedField?.name)
                      .map((field) => (
                        <MenuItem key={field.id} value={field.id}>
                          {field.label} ({field.type})
                        </MenuItem>
                      ))}
                  </Select>
                </FormControl>
                <FormControl fullWidth margin="dense">
                  <InputLabel id="value-dep-table-label">
                    Source table (for options)
                  </InputLabel>
                  <Select
                    labelId="value-dep-table-label"
                    value={formData.dependentTable || ""}
                    label="Source table (for options)"
                    onChange={(e) =>
                      setFormData((prev) => ({
                        ...prev,
                        dependentTable: e.target.value,
                      }))
                    }
                    disabled={loadingTables}
                  >
                    <MenuItem value="">
                      <em>Select a table</em>
                    </MenuItem>
                    {loadingTables ? (
                      <MenuItem disabled>Loading tables...</MenuItem>
                    ) : (
                      availableTables.map((table) => (
                        <MenuItem key={table} value={table}>
                          {table}
                        </MenuItem>
                      ))
                    )}
                  </Select>
                  <FormHelperText>
                    Choose the database table that provides options for the source
                    field (if needed).
                  </FormHelperText>
                </FormControl>
              </>
            )}
          </Box>

          <SectionTitle
            helpTitle="Answer checks"
            helpText="Tick the checks the system should run on the citizen's answer before accepting it."
            example="Tick 'Valid Aadhaar' to require a 12-digit Aadhaar number."
          >
            Checks performed on the answer
          </SectionTitle>
          <Grid container spacing={1}>
            {validationFunctionsList.map((func) => (
              <Grid item xs={6} sm={4} key={func.id}>
                <FormControlLabel
                  control={
                    <Checkbox
                      checked={formData.validationFunctions.includes(func.id)}
                      onChange={(e) => {
                        let updated = [...formData.validationFunctions];
                        if (e.target.checked) updated.push(func.id);
                        else updated = updated.filter((id) => id !== func.id);
                        setFormData((prev) => ({
                          ...prev,
                          validationFunctions: updated,
                        }));
                      }}
                    />
                  }
                  label={func.label}
                />
              </Grid>
            ))}
          </Grid>

          {formData.validationFunctions.includes("isDateGreaterThan") && (
            <Box sx={{ mt: 2, p: 2, bgcolor: "#F3F4F6", borderRadius: 2 }}>
              <Typography
                variant="subtitle2"
                gutterBottom
                sx={{ fontWeight: 700 }}
              >
                The entered date must be after…
              </Typography>
              <FormControl fullWidth margin="dense">
                <InputLabel>Compare against</InputLabel>
                <Select
                  value={formData.dateGreaterThanConfig?.type || "field"}
                  label="Compare against"
                  onChange={(e) => {
                    const newType = e.target.value;
                    setFormData((prev) => ({
                      ...prev,
                      dateGreaterThanConfig: {
                        type: newType,
                        fieldName:
                          newType === "field"
                            ? prev.dateGreaterThanConfig?.fieldName || ""
                            : undefined,
                        staticDate:
                          newType === "static"
                            ? prev.dateGreaterThanConfig?.staticDate || ""
                            : undefined,
                      },
                    }));
                  }}
                >
                  <MenuItem value="field">Another date field</MenuItem>
                  <MenuItem value="static">A fixed date</MenuItem>
                </Select>
              </FormControl>
              {formData.dateGreaterThanConfig?.type === "field" && (
                <FormControl fullWidth margin="dense">
                  <InputLabel>Which date field?</InputLabel>
                  <Select
                    value={formData.dateGreaterThanConfig?.fieldName || ""}
                    label="Which date field?"
                    onChange={(e) => {
                      const fieldName = e.target.value;
                      setFormData((prev) => ({
                        ...prev,
                        dateGreaterThanConfig: {
                          ...prev.dateGreaterThanConfig,
                          fieldName,
                        },
                      }));
                    }}
                  >
                    <MenuItem value="">Select a date field</MenuItem>
                    {filteredSelectableFields
                      .filter((f) => f.type === "date")
                      .map((f) => (
                        <MenuItem key={f.id} value={f.id}>
                          {f.label} ({f.id})
                        </MenuItem>
                      ))}
                  </Select>
                </FormControl>
              )}
              {formData.dateGreaterThanConfig?.type === "static" && (
                <TextField
                  fullWidth
                  label="Fixed date (DD/MM/YYYY)"
                  value={formData.dateGreaterThanConfig?.staticDate || ""}
                  onChange={(e) => {
                    const dateStr = e.target.value;
                    setFormData((prev) => ({
                      ...prev,
                      dateGreaterThanConfig: {
                        ...prev.dateGreaterThanConfig,
                        staticDate: dateStr,
                      },
                    }));
                  }}
                  margin="dense"
                  placeholder="e.g., 01/01/2023"
                  helperText="Enter a fixed date in DD/MM/YYYY format."
                />
              )}
            </Box>
          )}

          <SectionTitle
            helpTitle="Auto clean-up"
            helpText="The system can automatically tidy the citizen's answer, for example removing spaces or converting to uppercase."
          >
            Automatic clean-up of the answer
          </SectionTitle>
          <Grid container spacing={1}>
            {transformationFunctionsList.map((func) => (
              <Grid item xs={6} sm={4} key={func.id}>
                <FormControlLabel
                  control={
                    <Checkbox
                      checked={formData.transformationFunctions.includes(func.id)}
                      onChange={(e) => {
                        let updated = [...formData.transformationFunctions];
                        if (e.target.checked) updated.push(func.id);
                        else updated = updated.filter((id) => id !== func.id);
                        setFormData((prev) => ({
                          ...prev,
                          transformationFunctions: updated,
                        }));
                      }}
                    />
                  }
                  label={func.label}
                />
              </Grid>
            ))}
          </Grid>

          {formData.type === "checkbox" && (
            <>
              <SectionTitle
                helpTitle="Tick-box settings"
                helpText="A tick box can be a simple yes/no, or a consent statement the citizen must agree to."
              >
                Tick-box settings
              </SectionTitle>
              <FormControlLabel
                control={
                  <Checkbox
                    checked={formData.isConsentCheckbox}
                    onChange={(e) => {
                      const checked = e.target.checked;
                      setFormData((prev) => ({
                        ...prev,
                        isConsentCheckbox: checked,
                        options: checked ? [] : prev.options,
                        optionsType: checked ? "" : prev.optionsType,
                        dependentOn: checked ? "" : prev.dependentOn,
                        dependentOptions: checked ? {} : prev.dependentOptions,
                        declaration: checked ? prev.declaration : "",
                        isDeclaration: checked,
                        declarationFields: checked ? prev.declarationFields : [],
                      }));
                      if (checked) {
                        setOptionInputText("");
                        setDependentOn("");
                      }
                    }}
                  />
                }
                label="This is a consent statement (citizen must agree)"
              />
              {formData.isConsentCheckbox && (
                <>
                  <DeclarationConfiguration
                    formData={formData}
                    setFormData={setFormData}
                    serviceId={serviceId}
                    allAvailableFields={availableFields}
                  />
                  {isFetchingFormFields && (
                    <Box
                      sx={{
                        display: "flex",
                        alignItems: "center",
                        gap: 1,
                        mt: 2,
                      }}
                    >
                      <CircularProgress size={16} />
                      <Typography variant="caption">
                        Loading form fields...
                      </Typography>
                    </Box>
                  )}
                </>
              )}
              {!isWorkflowContext && (
                <FormControlLabel
                  control={
                    <Checkbox
                      checked={formData.isCheckboxDependent}
                      onChange={(e) => {
                        const checked = e.target.checked;
                        setFormData((prev) => ({
                          ...prev,
                          isCheckboxDependent: checked,
                          checkboxDependentOn: checked
                            ? prev.checkboxDependentOn
                            : "",
                          checkboxDependentValue: checked
                            ? prev.checkboxDependentValue
                            : "",
                        }));
                      }}
                    />
                  }
                  label="Only show this tick box in certain cases"
                />
              )}
              {formData.isCheckboxDependent && !isWorkflowContext && (
                <>
                  <FormControl fullWidth margin="dense">
                    <InputLabel id="checkbox-dependent-on-label">
                      Watch which field?
                    </InputLabel>
                    <Select
                      labelId="checkbox-dependent-on-label"
                      value={formData.checkboxDependentOn}
                      label="Watch which field?"
                      onChange={(e) => {
                        const newDependentOn = e.target.value;
                        setFormData((prev) => ({
                          ...prev,
                          checkboxDependentOn: newDependentOn,
                          checkboxDependentValue: "",
                        }));
                      }}
                    >
                      <MenuItem value="">
                        <em>Select a field</em>
                      </MenuItem>
                      {filteredSelectableFields
                        .filter((field) => field.type === "select")
                        .map((field) => (
                          <MenuItem key={field.id} value={field.id}>
                            {field.label} ({field.type})
                          </MenuItem>
                        ))}
                    </Select>
                  </FormControl>
                  {formData.checkboxDependentOn && (
                    <FormControl fullWidth margin="dense">
                      <InputLabel id="checkbox-dependent-value-label">
                        Show when the answer is
                      </InputLabel>
                      <Select
                        labelId="checkbox-dependent-value-label"
                        value={formData.checkboxDependentValue}
                        label="Show when the answer is"
                        onChange={(e) =>
                          setFormData((prev) => ({
                            ...prev,
                            checkboxDependentValue: e.target.value,
                          }))
                        }
                      >
                        <MenuItem value="">
                          <em>Select a value</em>
                        </MenuItem>
                        {(() => {
                          const watchSource = selectableFields.find(
                            (f) => f.id === formData.checkboxDependentOn,
                          );
                          return (
                            watchSource?.options?.map((option) => (
                              <MenuItem key={option.value} value={option.value}>
                                {option.label}
                              </MenuItem>
                            )) || []
                          );
                        })()}
                      </Select>
                    </FormControl>
                  )}
                </>
              )}
              <FormControlLabel
                control={
                  <Checkbox
                    checked={formData.required}
                    onChange={(e) =>
                      setFormData((prev) => ({
                        ...prev,
                        required: e.target.checked,
                      }))
                    }
                  />
                }
                label="Citizen must answer this (required)"
              />
              <FormControlLabel
                control={<Checkbox onChange={handleDistrictCheckboxChange} />}
                label="Fill options with the district list"
              />
            </>
          )}

          {formData.type === "select" && (
            <>
              <SectionTitle
                helpTitle="Dropdown options"
                helpText="The list of choices the citizen can pick. Options can be typed manually, or change based on another field's answer."
              >
                Dropdown options
              </SectionTitle>
              <FormControl fullWidth margin="dense">
                <InputLabel id="options-type-label">
                  How are the options decided?
                </InputLabel>
                <Select
                  labelId="options-type-label"
                  value={formData.optionsType || ""}
                  label="How are the options decided?"
                  onChange={(e) =>
                    setFormData((prev) => ({
                      ...prev,
                      optionsType: e.target.value,
                      dependentOn:
                        e.target.value === "dependent" ? dependentOn : "",
                      dependentOptions:
                        e.target.value === "dependent" ? {} : undefined,
                      options:
                        e.target.value === "independent" ? [] : prev.options,
                    }))
                  }
                >
                  <MenuItem value="">Please Select</MenuItem>
                  <MenuItem value="independent">Same options always</MenuItem>
                  {sections && (
                    <MenuItem value="dependent">
                      Options change by another field
                    </MenuItem>
                  )}
                </Select>
              </FormControl>
              {formData.optionsType === "independent" && (
                <TextField
                  fullWidth
                  label="Options (separate with ;)"
                  value={optionInputText}
                  onChange={(e) => setOptionInputText(e.target.value)}
                  onBlur={() => {
                    const newOptions = optionInputText
                      .split(";")
                      .map((optStr) => {
                        const cleaned = optStr.trim();
                        if (cleaned.toLowerCase().includes("withhold")) {
                          toast.error("Options cannot include 'withhold'.");
                          return null;
                        }
                        return cleaned
                          ? { value: cleaned, label: cleaned }
                          : null;
                      })
                      .filter((opt) => opt !== null);
                    setFormData((prev) => ({ ...prev, options: newOptions }));
                  }}
                  margin="dense"
                  placeholder="Example: General;OBC;SC;ST"
                  helperText="Use semicolons (;) to separate options."
                />
              )}
              {formData.optionsType === "dependent" && !isWorkflowContext && (
                <>
                  <FormControl fullWidth margin="dense">
                    <InputLabel id="dependent-on-label">
                      Options change based on
                    </InputLabel>
                    <Select
                      labelId="dependent-on-label"
                      value={dependentOn || ""}
                      label="Options change based on"
                      onChange={(e) => {
                        const newDependentOn = e.target.value;
                        setDependentOn(newDependentOn);
                        setFormData((prev) => ({
                          ...prev,
                          dependentOn: newDependentOn,
                          dependentOptions: newDependentOn
                            ? {}
                            : prev.dependentOptions,
                        }));
                      }}
                    >
                      <MenuItem value="">
                        <em>Select a field</em>
                      </MenuItem>
                      {filteredSelectableFields.map((field) => (
                        <MenuItem key={field.id} value={field.id}>
                          {field.label} ({field.type})
                        </MenuItem>
                      ))}
                    </Select>
                  </FormControl>
                  {dependentOn && (
                    <>
                      {(() => {
                        const depSource = selectableFields.find(
                          (f) => f.id === dependentOn,
                        );
                        if (depSource?.options?.length > 0) {
                          return depSource.options.map((option) => (
                            <TextField
                              key={option.value}
                              fullWidth
                              label={`Options when "${option.label}" (separate with ;)`}
                              value={
                                dependentOptionInputs[option.value] ??
                                (formData.dependentOptions?.[option.value]
                                  ? formData.dependentOptions[option.value]
                                      .map((opt) => opt.label)
                                      .join(";")
                                  : "")
                              }
                              onChange={(e) => {
                                const input = e.target.value;
                                setDependentOptionInputs((prev) => ({
                                  ...prev,
                                  [option.value]: input,
                                }));
                                const newOptions = input
                                  .split(";")
                                  .map((optStr) => {
                                    const cleaned = optStr.trim();
                                    if (
                                      cleaned.toLowerCase().includes("withhold")
                                    ) {
                                      toast.error(
                                        "Options cannot include 'withhold'.",
                                      );
                                      return null;
                                    }
                                    return cleaned
                                      ? { value: cleaned, label: cleaned }
                                      : null;
                                  })
                                  .filter(Boolean);
                                setFormData((prev) => ({
                                  ...prev,
                                  dependentOptions: {
                                    ...prev.dependentOptions,
                                    [option.value]: newOptions,
                                  },
                                }));
                              }}
                              margin="dense"
                              placeholder="Type options separated by semicolons..."
                            />
                          ));
                        }
                        return (
                          <TextField
                            fullWidth
                            label={`Options for "${depSource?.label || "Selected field"}" (separate with ;)`}
                            value={
                              formData.dependentOptions?.["default"]
                                ? formData.dependentOptions["default"]
                                    .map((opt) => opt.label)
                                    .join(";")
                                : ""
                            }
                            onChange={(e) => {
                              const newOptions = e.target.value
                                .split(";")
                                .map((optStr) => {
                                  const cleaned = optStr.trim();
                                  if (
                                    cleaned.toLowerCase().includes("withhold")
                                  ) {
                                    toast.error(
                                      "Options cannot include 'withhold'.",
                                    );
                                    return null;
                                  }
                                  return cleaned
                                    ? { value: cleaned, label: cleaned }
                                    : null;
                                })
                                .filter((opt) => opt !== null);
                              setFormData((prev) => ({
                                ...prev,
                                dependentOptions: {
                                  ...prev.dependentOptions,
                                  default: newOptions,
                                },
                              }));
                            }}
                            margin="dense"
                            placeholder="Type options separated by semicolons..."
                          />
                        );
                      })()}
                    </>
                  )}
                </>
              )}
              <FormControlLabel
                control={<Checkbox onChange={handleDistrictCheckboxChange} />}
                label="Fill options with the district list"
              />
              <FormControlLabel
                control={
                  <Checkbox
                    checked={formData.required}
                    onChange={(e) =>
                      setFormData((prev) => ({
                        ...prev,
                        required: e.target.checked,
                      }))
                    }
                  />
                }
                label="Citizen must answer this (required)"
              />
            </>
          )}

          {formData.type === "enclosure" && (
            <>
              <SectionTitle
                helpTitle="Attachment group"
                helpText="An attachment group lets the citizen upload several related documents together."
              >
                Attachment settings
              </SectionTitle>
              {!isWorkflowContext && (
                <FormControlLabel
                  control={
                    <Checkbox
                      checked={formData.isDependentEnclosure || false}
                      onChange={(e) =>
                        setFormData((prev) => ({
                          ...prev,
                          isDependentEnclosure: e.target.checked,
                          dependentField: e.target.checked ? "" : null,
                          dependentValues: e.target.checked ? [] : null,
                        }))
                      }
                    />
                  }
                  label="Only ask for these documents in certain cases"
                />
              )}
              {formData.isDependentEnclosure && !isWorkflowContext && (
                <>
                  <FormControl fullWidth margin="dense">
                    <InputLabel id="dependent-field-label">
                      Watch which field?
                    </InputLabel>
                    <Select
                      labelId="dependent-field-label"
                      value={formData.dependentField || ""}
                      onChange={(e) =>
                        setFormData((prev) => ({
                          ...prev,
                          dependentField: e.target.value,
                          dependentValues: [],
                        }))
                      }
                    >
                      <MenuItem value="">
                        <em>Select a field</em>
                      </MenuItem>
                      {filteredSelectableFields.map((field) => (
                        <MenuItem key={field.id} value={field.id}>
                          {field.label} ({field.type})
                        </MenuItem>
                      ))}
                    </Select>
                  </FormControl>
                  {formData.dependentField && (
                    <FormControl fullWidth margin="dense">
                      <InputLabel id="dependent-values-label">
                        Ask for documents when answer is
                      </InputLabel>
                      {(() => {
                        const depSource = selectableFields.find(
                          (f) => f.id === formData.dependentField,
                        );
                        if (depSource?.options?.length > 0) {
                          return (
                            <Select
                              labelId="dependent-values-label"
                              multiple
                              value={formData.dependentValues || []}
                              onChange={(e) =>
                                setFormData((prev) => ({
                                  ...prev,
                                  dependentValues: e.target.value,
                                }))
                              }
                              renderValue={(selected) =>
                                selected
                                  .map(
                                    (val) =>
                                      depSource.options.find(
                                        (opt) => opt.value === val,
                                      )?.label,
                                  )
                                  .filter((label) => label)
                                  .join(";")
                              }
                            >
                              {depSource.options.map((option) => (
                                <MenuItem key={option.value} value={option.value}>
                                  {option.label}
                                </MenuItem>
                              ))}
                            </Select>
                          );
                        }
                        return (
                          <TextField
                            fullWidth
                            label="Condition for the watched field"
                            value={formData.dependentValues?.[0] || ""}
                            onChange={(e) =>
                              setFormData((prev) => ({
                                ...prev,
                                dependentValues: [e.target.value],
                              }))
                            }
                            margin="dense"
                            placeholder="e.g., 'Not empty'"
                          />
                        );
                      })()}
                    </FormControl>
                  )}
                </>
              )}
              <TextField
                fullWidth
                label="Document names (separate with ;)"
                value={optionInputText}
                onChange={(e) => setOptionInputText(e.target.value)}
                onBlur={() => {
                  const newOptions = optionInputText
                    .split(";")
                    .map((optStr) => {
                      const cleaned = optStr.trim();
                      if (cleaned.toLowerCase().includes("withhold")) {
                        toast.error("Options cannot include 'withhold'.");
                        return null;
                      }
                      return cleaned ? { value: cleaned, label: cleaned } : null;
                    })
                    .filter((opt) => opt !== null);
                  setFormData((prev) => ({ ...prev, options: newOptions }));
                }}
                margin="dense"
                placeholder="Example: Aadhaar Copy;Income Certificate"
              />
              <TextField
                fullWidth
                label="Allowed file types"
                value={formData.accept}
                onChange={(e) =>
                  setFormData((prev) => ({ ...prev, accept: e.target.value }))
                }
                margin="dense"
                placeholder="e.g., image/*, .pdf"
              />
            </>
          )}

          {formData.type === "file" && (
            <TextField
              fullWidth
              label="Allowed file types"
              value={formData.accept}
              onChange={(e) =>
                setFormData((prev) => ({ ...prev, accept: e.target.value }))
              }
              margin="dense"
              placeholder="e.g., image/*, .pdf"
              helperText="Leave empty to allow any file type."
            />
          )}

          {/* 🔥 NEW: Follow-up fields integrated directly inside the field editor */}
          {(formData.type === "select" || formData.type === "enclosure") &&
            formData.options?.length > 0 && (
              <Accordion
                sx={{
                  mt: 2,
                  border: "1px solid #E2E8F0",
                  borderRadius: "8px !important",
                  "&:before": { display: "none" },
                }}
              >
                <AccordionSummary expandIcon={<ExpandMoreIcon />}>
                  <Box sx={{ display: "flex", alignItems: "center", gap: 1 }}>
                    <AccountTreeOutlinedIcon sx={{ color: "#8B5CF6" }} />
                    <Typography variant="subtitle2" sx={{ fontWeight: 700 }}>
                      🌳 Follow-up fields
                    </Typography>
                    <Chip
                      label={`${Object.values(formData.additionalFields || {}).reduce((acc, curr) => acc + (Array.isArray(curr) ? curr.length : 0), 0)} total`}
                      size="small"
                      sx={{
                        height: 20,
                        fontSize: "0.7rem",
                        bgcolor: "#F3E8FF",
                        color: "#7E22CE",
                      }}
                    />
                  </Box>
                </AccordionSummary>
                <AccordionDetails>
                  <Typography
                    variant="caption"
                    sx={{ color: "#64748B", display: "block", mb: 2 }}
                  >
                    Add extra fields that will <b>only appear</b> when the citizen
                    selects a specific option.
                  </Typography>
                  <FollowUpFieldsManager
                    fieldData={formData}
                    setFieldData={setFormData}
                    sections={sections}
                    serviceId={serviceId}
                    availableFormFields={availableFormFields}
                  />
                </AccordionDetails>
              </Accordion>
            )}

          <Button
            fullWidth
            variant="contained"
            onClick={saveChanges}
            sx={{
              marginTop: 3,
              textTransform: "none",
              fontWeight: 700,
              py: 1.25,
              bgcolor: "#2562E9",
              "&:hover": { bgcolor: "#1D4ED8" },
            }}
          >
            Apply to Form
          </Button>
          <Typography
            variant="caption"
            sx={{
              display: "block",
              textAlign: "center",
              mt: 1,
              color: "#64748B",
            }}
          >
            This updates the form canvas. Press "Save Service" at the bottom of
            the builder page to publish your changes.
          </Typography>
        </DialogContent>
      </Dialog>
    );
  };

  export default FieldEditModal;
