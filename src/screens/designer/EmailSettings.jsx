import GovPageHeader from "../../components/gov/GovPageHeader";
import {
  Box,
  TextField,
  Typography,
  Button,
  Paper,
  Tabs,
  Tab,
  FormControl,
  InputLabel,
  Select,
  MenuItem,
  RadioGroup,
  Radio,
  FormControlLabel,
  Checkbox,
  FormGroup,
  FormHelperText,
  Switch,
  Alert,
  IconButton,
} from "@mui/material";
import AddIcon from "@mui/icons-material/Add";
import DeleteIcon from "@mui/icons-material/Delete";
import { Row, Col } from "react-bootstrap";
import React, { useState, useEffect } from "react";
import { useForm, Controller } from "react-hook-form";
import { toast, ToastContainer } from "react-toastify";
import axiosInstance from "../../axiosConfig";
import ReactQuill from "react-quill";
import "react-quill/dist/quill.snow.css";

export default function EmailManager() {
  const [tabValue, setTabValue] = useState(0);
  const handleTabChange = (event, newValue) => setTabValue(newValue);

  // =========================================================================
  // 1. Dynamic Notification Rules (Auto-loads global SMS template as default)
  // =========================================================================
  const ACTIONS = [
    "Submission",
    "Resubmission",
    "Sanction",
    "Reject",
    "Forward",
    "ReturnToCitizen",
    "ReturnToPlayer",
    "OfficerAction",
  ];

  const NotificationRules = () => {
    const [services, setServices] = useState([]);
    const [steps, setSteps] = useState([]);
    const [formFields, setFormFields] = useState([]);
    const [config, setConfig] = useState({});
    const [globalSmsTemplates, setGlobalSmsTemplates] = useState([]);
    const [selectedServiceId, setSelectedServiceId] = useState("");
    const [selectedAction, setSelectedAction] = useState("");
    const [channel, setChannel] = useState("Email");
    const [recipients, setRecipients] = useState([]);
    const [emailSubject, setEmailSubject] = useState("");
    const [emailTemplate, setEmailTemplate] = useState("");
    const [smsTemplate, setSmsTemplate] = useState("");
    const [smsTemplateId, setSmsTemplateId] = useState("");

    useEffect(() => {
      axiosInstance
        .get("/Base/GetServices")
        .then((r) => {
          if (r.data.status && r.data.services) setServices(r.data.services);
        })
        .catch(console.error);

      axiosInstance
        .get("/Designer/GetSmsSettings")
        .then((r) => {
          if (r.data.status && r.data.settings && r.data.settings.templates) {
            const parsed =
              typeof r.data.settings.templates === "string"
                ? JSON.parse(r.data.settings.templates)
                : r.data.settings.templates;
            setGlobalSmsTemplates(parsed);
          }
        })
        .catch(console.error);
    }, []);

    useEffect(() => {
      if (!selectedServiceId) {
        setSteps([]);
        setConfig({});
        setRecipients([]);
        setEmailTemplate("");
        setSmsTemplate("");
        setSmsTemplateId("");
        return;
      }
      axiosInstance
        .get("/Designer/GetServiceWorkflowSteps", {
          params: { serviceId: selectedServiceId },
        })
        .then((r) => setSteps(r.data.steps || []))
        .catch(console.error);
      axiosInstance
        .get("/Designer/GetFormElementsForEmail", {
          params: { serviceId: selectedServiceId },
        })
        .then((r) => setFormFields(r.data.names || []))
        .catch(console.error);
      axiosInstance
        .get("/Designer/GetNotificationConfig", {
          params: { serviceId: selectedServiceId },
        })
        .then((r) => setConfig(r.data.config || {}))
        .catch(console.error);
    }, [selectedServiceId]);

    useEffect(() => {
      if (!selectedAction) return;
      const rule = config[selectedAction] || {};

      setChannel(rule.channel || "Email");
      setEmailSubject(rule.emailSubject || "");
      setEmailTemplate(rule.emailTemplate || "");

      // AUTO-LOAD: Use saved rule, otherwise fallback to global DB array
      const globalMatch = globalSmsTemplates.find(
        (t) => t.action?.toLowerCase() === selectedAction.toLowerCase(),
      );
      setSmsTemplate(rule.smsTemplate || globalMatch?.template || "");
      setSmsTemplateId(rule.smsTemplateId || globalMatch?.templateId || "");

      setRecipients(
        (rule.recipients || []).map((r) =>
          r.type === "WorkflowStep" ? `${r.type}:${r.step}` : r.type,
        ),
      );
    }, [selectedAction, config, globalSmsTemplates]);

    const recipientOptions = [
      { value: "Citizen", label: "Citizen (Applicant)" },
      { value: "ActingOfficer", label: "Acting Officer" },
      ...steps.map((s) => ({
        value: `WorkflowStep:${s.step}`,
        label: `${s.designation}${s.accessLevel ? ` (${s.accessLevel})` : ""}`,
      })),
    ];

    const toggleRecipient = (value) =>
      setRecipients((prev) =>
        prev.includes(value)
          ? prev.filter((v) => v !== value)
          : [...prev, value],
      );

    const buildRule = () => ({
      channel,
      emailSubject,
      emailTemplate,
      smsTemplate,
      smsTemplateId,
      recipients: recipients
        .map((r) =>
          r.startsWith("WorkflowStep:")
            ? { type: "WorkflowStep", step: Number(r.split(":")[1]) }
            : { type: r },
        )
        .filter((r) =>
          r.type === "WorkflowStep" ? !Number.isNaN(r.step) : true,
        ),
    });

    const handleSave = async () => {
      if (!selectedServiceId || !selectedAction) {
        toast.error("Please select a service and an action.");
        return;
      }
      try {
        const formData = new FormData();
        formData.append("serviceId", selectedServiceId);
        formData.append("action", selectedAction);
        formData.append("rule", JSON.stringify(buildRule()));
        const response = await axiosInstance.post(
          "/Designer/SaveNotificationConfig",
          formData,
        );
        if (response.data.status) {
          toast.success("Notification rule saved.");
          const res = await axiosInstance.get(
            "/Designer/GetNotificationConfig",
            { params: { serviceId: selectedServiceId } },
          );
          setConfig(res.data.config || {});
        } else toast.error(response.data.message || "Failed to save.");
      } catch (error) {
        toast.error("An error occurred while saving.");
      }
    };

    const variables = [
      ...new Set([
        ...formFields,
        "ApplicantName",
        "ServiceName",
        "ReferenceNumber",
        "OfficerRole",
        "OfficerArea",
        "ActionTaken",
        "Date",
      ]),
    ];

    return (
      <Box sx={{ maxWidth: 1200, mx: "auto", p: 2 }}>
        <Row>
          <Col md={6}>
            <FormControl fullWidth sx={{ mb: 2 }}>
              <InputLabel>Select Service</InputLabel>
              <Select
                value={selectedServiceId}
                label="Select Service"
                onChange={(e) => {
                  setSelectedServiceId(e.target.value);
                  setSelectedAction("");
                }}
              >
                <MenuItem value="" disabled>
                  Select a Service
                </MenuItem>
                {services.map((s) => (
                  <MenuItem key={s.serviceId} value={s.serviceId}>
                    {s.serviceName}
                  </MenuItem>
                ))}
              </Select>
            </FormControl>
            <FormControl fullWidth sx={{ mb: 2 }}>
              <InputLabel>Select Action</InputLabel>
              <Select
                value={selectedAction}
                label="Select Action"
                disabled={!selectedServiceId}
                onChange={(e) => setSelectedAction(e.target.value)}
              >
                <MenuItem value="" disabled>
                  Select an Action
                </MenuItem>
                {ACTIONS.map((a) => (
                  <MenuItem key={a} value={a}>
                    {a}
                  </MenuItem>
                ))}
              </Select>
            </FormControl>
            <Typography variant="subtitle1" sx={{ mb: 1, fontWeight: 600 }}>
              Channel
            </Typography>
            <RadioGroup
              row
              value={channel}
              onChange={(e) => setChannel(e.target.value)}
            >
              <FormControlLabel
                value="Email"
                control={<Radio />}
                label="Email only"
              />
              <FormControlLabel
                value="Sms"
                control={<Radio />}
                label="SMS only"
              />
              <FormControlLabel
                value="Both"
                control={<Radio />}
                label="Email + SMS"
              />
              <FormControlLabel value="None" control={<Radio />} label="None" />
            </RadioGroup>
            <Typography
              variant="subtitle1"
              sx={{ mb: 1, fontWeight: 600, mt: 2 }}
            >
              Send To
            </Typography>
            <FormGroup>
              {recipientOptions.map((opt) => (
                <FormControlLabel
                  key={opt.value}
                  control={
                    <Checkbox
                      checked={recipients.includes(opt.value)}
                      onChange={() => toggleRecipient(opt.value)}
                    />
                  }
                  label={opt.label}
                />
              ))}
            </FormGroup>
            {steps.length === 0 && (
              <FormHelperText>
                No officer steps found yet for this service.
              </FormHelperText>
            )}
            <TextField
              label="Email Subject"
              fullWidth
              sx={{ my: 2 }}
              value={emailSubject}
              onChange={(e) => setEmailSubject(e.target.value)}
            />
          </Col>

          <Col md={6}>
            <Typography variant="subtitle1" sx={{ mb: 1, fontWeight: 600 }}>
              Email Template
            </Typography>
            <ReactQuill
              value={emailTemplate}
              onChange={setEmailTemplate}
              style={{
                height: "220px",
                marginBottom: "12px",
                backgroundColor: "#f5f5f5",
              }}
            />
            <Box sx={{ mb: 3 }}>
              <FormControl size="small" sx={{ minWidth: 220 }}>
                <InputLabel>Insert into Email</InputLabel>
                <Select
                  value=""
                  onChange={(e) => {
                    if (e.target.value)
                      setEmailTemplate((t) => t + `{${e.target.value}}`);
                  }}
                >
                  <MenuItem value="" disabled>
                    Select variable
                  </MenuItem>
                  {variables.map((f) => (
                    <MenuItem key={f} value={f}>
                      {f}
                    </MenuItem>
                  ))}
                </Select>
              </FormControl>
            </Box>

            <Typography
              variant="subtitle1"
              sx={{ mb: 1, fontWeight: 600, mt: 3 }}
            >
              SMS Template (Plain Text)
            </Typography>
            <TextField
              multiline
              minRows={3}
              fullWidth
              value={smsTemplate}
              onChange={(e) => setSmsTemplate(e.target.value)}
              placeholder="Auto-loaded from global settings..."
              sx={{ mb: 1, backgroundColor: "#f5f5f5" }}
            />
            <Box
              sx={{ mb: 3, display: "flex", gap: 2, alignItems: "flex-start" }}
            >
              <FormControl size="small" sx={{ minWidth: 220 }}>
                <InputLabel>Insert into SMS</InputLabel>
                <Select
                  value=""
                  onChange={(e) => {
                    if (e.target.value)
                      setSmsTemplate((t) => t + `{${e.target.value}}`);
                  }}
                >
                  <MenuItem value="" disabled>
                    Select variable
                  </MenuItem>
                  {variables.map((f) => (
                    <MenuItem key={f} value={f}>
                      {f}
                    </MenuItem>
                  ))}
                </Select>
              </FormControl>
              <TextField
                size="small"
                label="DLT Template ID"
                value={smsTemplateId}
                onChange={(e) => setSmsTemplateId(e.target.value)}
                placeholder="Auto-loaded from global settings..."
                sx={{ flexGrow: 1 }}
                helperText="19-digit DLT ID registered for this pattern."
              />
            </Box>

            <Button
              variant="contained"
              color="success"
              onClick={handleSave}
              disabled={!selectedServiceId || !selectedAction}
            >
              Save Notification Rule
            </Button>
          </Col>
        </Row>
      </Box>
    );
  };

  // =========================================================================
  // 2. SMS Settings (Manages the global templates array)
  // =========================================================================
  const SmsSettings = () => {
    const { control, handleSubmit, reset } = useForm({
      defaultValues: {
        providername: "",
        providertype: "",
        apiurl: "",
        httpmethod: "POST",
        username: "",
        password: "",
        apikey: "",
        keylocation: "body",
        keyname: "",
        senderid: "",
        successindicator: "",
        enabled: false,
      },
      mode: "onChange",
    });

    const [templates, setTemplates] = useState([]);

    useEffect(() => {
      axiosInstance
        .get("/Designer/GetSmsSettings")
        .then((r) => {
          if (r.data.status && r.data.settings) {
            reset({
              providername: r.data.settings.providername || "",
              providertype: r.data.settings.providertype || "",
              apiurl: r.data.settings.apiurl || "",
              httpmethod: r.data.settings.httpmethod || "POST",
              username: r.data.settings.username || "",
              password: "",
              apikey: "",
              keylocation: r.data.settings.keylocation || "body",
              keyname: r.data.settings.keyname || "",
              senderid: r.data.settings.senderid || "",
              successindicator: r.data.settings.successindicator || "",
              enabled: !!r.data.settings.enabled,
            });
            if (r.data.settings.templates) {
              const parsed =
                typeof r.data.settings.templates === "string"
                  ? JSON.parse(r.data.settings.templates)
                  : r.data.settings.templates;
              setTemplates(parsed);
            } else {
              setTemplates([]);
            }
          }
        })
        .catch(console.error);
    }, [reset]);

    const handleTemplateChange = (index, field, value) => {
      const updated = [...templates];
      updated[index][field] = value;
      setTemplates(updated);
    };
    const addNewTemplate = () =>
      setTemplates([
        ...templates,
        { action: "", template: "", templateId: "" },
      ]);
    const removeTemplate = (index) => {
      const updated = [...templates];
      updated.splice(index, 1);
      setTemplates(updated);
    };

    const onSubmit = async (data) => {
      try {
        const formData = new FormData();
        formData.append("providername", data.providername);
        formData.append("providertype", data.providertype);
        formData.append("apiurl", data.apiurl);
        formData.append("httpmethod", data.httpmethod);
        if (data.username) formData.append("username", data.username);
        if (data.password) formData.append("password", data.password);
        if (data.apikey) formData.append("apikey", data.apikey);
        formData.append("keylocation", data.keylocation);
        formData.append("keyname", data.keyname);
        formData.append("senderid", data.senderid);
        formData.append("successindicator", data.successindicator);
        formData.append("enabled", String(data.enabled));
        formData.append("templates", JSON.stringify(templates));

        const response = await axiosInstance.post(
          "/Designer/SaveSmsSettings",
          formData,
        );
        if (response.data.status)
          toast.success("SMS settings and templates saved successfully!");
        else toast.error(response.data.message || "Failed to save settings.");
      } catch (error) {
        toast.error("An error occurred while saving SMS settings.");
      }
    };

    return (
      <Box sx={{ maxWidth: 900, mx: "auto", p: 2 }}>
        <Alert severity="info" sx={{ mb: 3 }}>
          Configure your SMS Gateway credentials below. All values are loaded
          directly from the database. Manage DLT Templates dynamically in the
          array below.
        </Alert>
        <Box
          component="form"
          onSubmit={handleSubmit(onSubmit)}
          sx={{ display: "flex", flexDirection: "column", gap: 3 }}
        >
          <Row>
            <Col md={6}>
              <Controller
                name="providername"
                control={control}
                render={({ field }) => (
                  <TextField
                    {...field}
                    label="Provider Name"
                    variant="outlined"
                    fullWidth
                  />
                )}
              />
            </Col>
            <Col md={6}>
              <FormControl fullWidth>
                <InputLabel>Provider Type</InputLabel>
                <Controller
                  name="providertype"
                  control={control}
                  render={({ field }) => (
                    <Select {...field} label="Provider Type">
                      <MenuItem value="">
                        <em>None</em>
                      </MenuItem>
                      <MenuItem value="Generic">Generic REST API</MenuItem>
                      <MenuItem value="MobileSeva">Mobile Seva (DLT)</MenuItem>
                    </Select>
                  )}
                />
              </FormControl>
            </Col>
          </Row>
          <Controller
            name="apiurl"
            control={control}
            render={({ field }) => (
              <TextField
                {...field}
                label="API URL / Endpoint"
                variant="outlined"
                fullWidth
              />
            )}
          />
          <Row>
            <Col md={6}>
              <Controller
                name="username"
                control={control}
                render={({ field }) => (
                  <TextField
                    {...field}
                    label="Username"
                    variant="outlined"
                    fullWidth
                  />
                )}
              />
            </Col>
            <Col md={6}>
              <Controller
                name="password"
                control={control}
                render={({ field }) => (
                  <TextField
                    {...field}
                    label="Password (Leave blank to keep existing)"
                    type="password"
                    variant="outlined"
                    fullWidth
                  />
                )}
              />
            </Col>
          </Row>
          <Row>
            <Col md={6}>
              <Controller
                name="apikey"
                control={control}
                render={({ field }) => (
                  <TextField
                    {...field}
                    label="Secure Key / API Key (Leave blank to keep existing)"
                    type="password"
                    variant="outlined"
                    fullWidth
                  />
                )}
              />
            </Col>
            <Col md={6}>
              <Controller
                name="senderid"
                control={control}
                render={({ field }) => (
                  <TextField
                    {...field}
                    label="Approved DLT Sender ID"
                    variant="outlined"
                    fullWidth
                  />
                )}
              />
            </Col>
          </Row>
          <Row>
            <Col md={6}>
              <Controller
                name="successindicator"
                control={control}
                render={({ field }) => (
                  <TextField
                    {...field}
                    label="Success Indicator"
                    variant="outlined"
                    fullWidth
                  />
                )}
              />
            </Col>
            <Col md={6} className="d-flex align-items-end">
              <Controller
                name="enabled"
                control={control}
                render={({ field }) => (
                  <FormControlLabel
                    control={
                      <Switch
                        checked={!!field.value}
                        onChange={(e) => field.onChange(e.target.checked)}
                        color="primary"
                      />
                    }
                    label={
                      <Typography fontWeight="bold">
                        Enable SMS Sending
                      </Typography>
                    }
                  />
                )}
              />
            </Col>
          </Row>

          <Box
            sx={{
              mt: 4,
              p: 3,
              bgcolor: "#f8f9fa",
              borderRadius: 2,
              border: "1px solid #e0e0e0",
            }}
          >
            <Box
              sx={{
                display: "flex",
                justifyContent: "space-between",
                alignItems: "center",
                mb: 3,
              }}
            >
              <Typography
                variant="h6"
                sx={{ fontWeight: "bold", color: "primary.main" }}
              >
                DLT SMS Templates (Action-Mapped Array)
              </Typography>
              <Button
                variant="outlined"
                startIcon={<AddIcon />}
                onClick={addNewTemplate}
                size="small"
              >
                Add Template
              </Button>
            </Box>

            {templates.length === 0 && (
              <Typography
                variant="body2"
                sx={{ color: "text.secondary", mb: 2, fontStyle: "italic" }}
              >
                No templates configured in the database yet. Click "Add
                Template" to create one.
              </Typography>
            )}

            {templates.map((tpl, index) => (
              <Paper
                key={index}
                elevation={0}
                sx={{
                  p: 2,
                  mb: 2,
                  border: "1px solid #dee2e6",
                  bgcolor: "white",
                  position: "relative",
                }}
              >
                <IconButton
                  size="small"
                  color="error"
                  onClick={() => removeTemplate(index)}
                  sx={{ position: "absolute", top: 8, right: 8 }}
                >
                  <DeleteIcon fontSize="small" />
                </IconButton>
                <Row>
                  <Col md={4}>
                    <TextField
                      size="small"
                      label="Action Name (e.g., Submission, Forward)"
                      value={tpl.action || ""}
                      onChange={(e) =>
                        handleTemplateChange(index, "action", e.target.value)
                      }
                      fullWidth
                      sx={{ mb: 2 }}
                      helperText="Must exactly match the workflow action name."
                    />
                  </Col>
                  <Col md={4}>
                    <TextField
                      size="small"
                      label="DLT Template ID"
                      value={tpl.templateId || ""}
                      onChange={(e) =>
                        handleTemplateChange(
                          index,
                          "templateId",
                          e.target.value,
                        )
                      }
                      fullWidth
                      sx={{ mb: 2 }}
                      placeholder="e.g., 1077439460003612455"
                    />
                  </Col>
                </Row>
                <TextField
                  multiline
                  minRows={2}
                  variant="outlined"
                  size="small"
                  label="Template Content"
                  value={tpl.template || ""}
                  onChange={(e) =>
                    handleTemplateChange(index, "template", e.target.value)
                  }
                  fullWidth
                  helperText="Use variables like {ServiceName}, {ReferenceNumber}, {ApplicantName}, {OfficerArea}, {ActionTaken}, {OfficerRole}"
                />
              </Paper>
            ))}
          </Box>

          <Button
            type="submit"
            variant="contained"
            color="primary"
            size="large"
            sx={{ mt: 2, py: 1.5, fontWeight: "bold" }}
          >
            Save SMS Settings & Templates
          </Button>
        </Box>
      </Box>
    );
  };

  // =========================================================================
  // 3. Email Settings (Unchanged)
  // =========================================================================
  const EmailSettings = () => {
    const {
      control,
      handleSubmit,
      formState: { errors },
    } = useForm({
      defaultValues: {
        SenderName: "Social Welfare Department",
        SenderEmail: "websiterandom24@gmail.com",
        SmtpServer: "smtp.gmail.com",
        SmtpPort: 587,
        Password: "uuku vmsm auwi livn",
      },
      mode: "onChange",
    });
    const onSubmit = (data) => {
      try {
        sessionStorage.setItem("emailSettings", JSON.stringify(data));
        toast.success("Settings saved successfully!");
      } catch (error) {
        toast.error("An error occurred while saving settings.");
      }
    };
    return (
      <Box sx={{ p: 4, maxWidth: 500, mx: "auto" }}>
        <Typography
          variant="h4"
          align="center"
          sx={{ fontWeight: "bold", color: "primary.main", mb: 3 }}
        >
          Email Settings
        </Typography>
        <Box
          component="form"
          onSubmit={handleSubmit(onSubmit)}
          sx={{ display: "flex", flexDirection: "column", gap: 2 }}
        >
          <Controller
            name="SenderName"
            control={control}
            rules={{ required: "Sender Name is required" }}
            render={({ field }) => (
              <TextField
                {...field}
                label="Sender Name"
                variant="outlined"
                fullWidth
                error={!!errors.SenderName}
                helperText={errors.SenderName?.message}
              />
            )}
          />
          <Controller
            name="SenderEmail"
            control={control}
            rules={{
              required: "Sender Email is required",
              pattern: {
                value: /^[a-zA-Z0-9._%+-]+@[a-zA-Z0-9.-]+\.[a-zA-Z]{2,}$/,
                message: "Invalid email address",
              },
            }}
            render={({ field }) => (
              <TextField
                {...field}
                label="Sender Email"
                type="email"
                variant="outlined"
                fullWidth
                error={!!errors.SenderEmail}
                helperText={errors.SenderEmail?.message}
              />
            )}
          />
          <Controller
            name="SmtpServer"
            control={control}
            rules={{ required: "SMTP Server is required" }}
            render={({ field }) => (
              <TextField
                {...field}
                label="SMTP Server"
                variant="outlined"
                fullWidth
                error={!!errors.SmtpServer}
                helperText={errors.SmtpServer?.message}
              />
            )}
          />
          <Controller
            name="SmtpPort"
            control={control}
            rules={{
              required: "SMTP Port is required",
              min: { value: 1, message: "Port must be greater than 0" },
              max: { value: 65535, message: "Port must be less than 65536" },
            }}
            render={({ field }) => (
              <TextField
                {...field}
                label="SMTP Port"
                type="number"
                variant="outlined"
                fullWidth
                error={!!errors.SmtpPort}
                helperText={errors.SmtpPort?.message}
              />
            )}
          />
          <Controller
            name="Password"
            control={control}
            rules={{ required: "Password is required" }}
            render={({ field }) => (
              <TextField
                {...field}
                label="Password"
                type="password"
                variant="outlined"
                fullWidth
                error={!!errors.Password}
                helperText={errors.Password?.message}
              />
            )}
          />
          <Button
            type="submit"
            variant="contained"
            color="primary"
            size="large"
            sx={{ mt: 2, py: 1.5, fontWeight: "medium" }}
          >
            Save Settings
          </Button>
        </Box>
      </Box>
    );
  };

  // =========================================================================
  // Main Render
  // =========================================================================
  return (
    <Box sx={{ width: "100%", minHeight: "100vh", bgcolor: "grey.100", p: 2 }}>
      <GovPageHeader
        title="Notification Settings"
        hindiTitle="सूचना सेटिंग्स"
        crumbs={[
          { label: "Designer", path: "/designer/dashboard" },
          { label: "Notification Settings", path: "" },
        ]}
      />
      <Tabs value={tabValue} onChange={handleTabChange} centered sx={{ mb: 2 }}>
        <Tab label="Notification Rules" />
        <Tab label="SMS Settings" />
        <Tab label="Email Settings" />
      </Tabs>
      {tabValue === 0 && <NotificationRules />}
      {tabValue === 1 && <SmsSettings />}
      {tabValue === 2 && <EmailSettings />}
      <ToastContainer position="top-right" autoClose={3000} />
    </Box>
  );
}
