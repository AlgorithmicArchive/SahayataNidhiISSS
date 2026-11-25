import React, { useEffect, useState } from "react";
import GovPageHeader from "../../components/gov/GovPageHeader";
import { Container, Row, Col } from "react-bootstrap";
import {
  TextField,
  Button,
  Box,
  Typography,
  CircularProgress,
  Card,
  CardContent,
  Dialog,
  DialogTitle,
  DialogContent,
  DialogContentText,
  DialogActions,
} from "@mui/material";
import ErrorOutlineIcon from "@mui/icons-material/ErrorOutline";
import CloudUploadIcon from "@mui/icons-material/CloudUpload";
import axiosInstance from "../../axiosConfig";
import CheckCircleIcon from "@mui/icons-material/CheckCircle";
import CustomButton from "../../components/CustomButton";
import { ToastContainer, toast } from "react-toastify";
import "react-toastify/dist/ReactToastify.css";

// ✅ Same normalizer used in UserDetails.handlePinSubmit so that the serial
//    stored here will match whichever representation the token returns later
//    (decimal / hex / int / packed-hex).
const normalizeSerial = (v) =>
  String(v ?? "")
    .replace(/\s+/g, "") // strip spaces
    .replace(/-/g, "") // strip dashes
    .toUpperCase();

export default function RegisterDSC() {
  const [pin, setPin] = useState("");
  const [govOrderFile, setGovOrderFile] = useState(null); // New state for Document
  const [loading, setLoading] = useState(false);
  const [isAlreadyRegistered, SetIsAlreadyRegistered] = useState(false);
  const [certificateId, setCertificateId] = useState(0);
  const [isCheckingRegistration, setIsCheckingRegistration] = useState(true);

  // State for Error Popup
  const [errorDialogOpen, setErrorDialogOpen] = useState(false);
  const [errorMessage, setErrorMessage] = useState("");

  // Helper to show error popup
  const showErrorPopup = (message) => {
    setErrorMessage(message);
    setErrorDialogOpen(true);
  };

  const checkDesktopApp = async () => {
    try {
      // NOTE: Using HTTP, not HTTPS, to avoid self-signed cert blocking
      const response = await fetch("http://localhost:8000/");
      if (!response.ok) {
        showErrorPopup(
          "Please start the USB Token PDF Signer desktop application before continuing.",
        );
        return false;
      }
      return true;
    } catch {
      showErrorPopup(
        "Cannot connect to the USB Token PDF Signer desktop application. Please ensure it is running.",
      );
      return false;
    }
  };

  useEffect(() => {
    const checkIfRegistered = async () => {
      try {
        const response = await axiosInstance.get("/Officer/AlreadyRegistered");
        SetIsAlreadyRegistered(response.data.isAlreadyRegistered);
        setCertificateId(response.data.certificate_id);

        if (!response.data.isAlreadyRegistered) {
          await checkDesktopApp();
        }
      } catch (err) {
        const message = err.message.includes("USB Token PDF Signer")
          ? err.message
          : "Error checking registration status. Please try again later.";
        showErrorPopup(message);
      } finally {
        setIsCheckingRegistration(false);
      }
    };
    checkIfRegistered();
  }, []);

  const fetchCertificates = async (pin) => {
    const formData = new FormData();
    formData.append("pin", pin);

    try {
      // NOTE: Using HTTP, not HTTPS
      const response = await fetch("http://localhost:8000/certificates", {
        method: "POST",
        mode: "cors",
        body: formData,
      });

      if (!response.ok) {
        const errorText = await response.text();
        throw new Error(
          `Desktop App responded with ${response.status}: ${errorText}`,
        );
      }

      return response.json();
    } catch (error) {
      console.error("=== DSC FETCH ERROR DETAILS ===", error);
      throw new Error(
        "Failed to connect to Desktop App. Is it running and is the correct PIN entered?",
      );
    }
  };

  // ✅ Send every serial representation the token exposes so the backend can
  //    store all of them. UserDetails will then match whichever one the token
  //    returns during a later signing call, exactly like it does today.
  const registerDSC = async (certificate) => {
    const formdata = new FormData();

    // Primary (decimal) form — normalized
    formdata.append(
      "serial_number",
      normalizeSerial(certificate.serial_number),
    );

    // ✅ Extra representations used by UserDetails' multi-format matcher
    if (certificate.serial_number_hex != null) {
      formdata.append(
        "serial_number_hex",
        normalizeSerial(certificate.serial_number_hex),
      );
    }
    if (certificate.serial_number_int != null) {
      formdata.append(
        "serial_number_int",
        String(certificate.serial_number_int),
      );
    }

    formdata.append("certifying_authority", certificate.certifying_authority);
    formdata.append("expiration_date", certificate.expiration_date);
    formdata.append("cert_subject_name", certificate.common_name);

    // ✅ Append the Government Order Document
    if (govOrderFile) {
      formdata.append("govOrderDocument", govOrderFile);
    }

    const response = await axiosInstance.post("/Officer/RegisterDSC", formdata);
    console.log("=== DSC REGISTER RESPONSE ===", response.data);

    if (!response.data.success) {
      // This catches the detailed "Name mismatch" error from the C# backend
      throw new Error(
        response.data.message || "Failed to register DSC with the server.",
      );
    }

    SetIsAlreadyRegistered(true);
    return response.data;
  };

  const handleSubmit = async (event) => {
    event.preventDefault();
    setLoading(true);

    // ✅ Frontend validation for the document
    if (!govOrderFile) {
      showErrorPopup(
        "Please upload the Government Order document stating your designation.",
      );
      setLoading(false);
      return;
    }

    // Check file size (e.g., max 5MB)
    if (govOrderFile.size > 5 * 1024 * 1024) {
      showErrorPopup("The Government Order document must be less than 5MB.");
      setLoading(false);
      return;
    }

    try {
      const certificates = await fetchCertificates(pin);
      if (!certificates || certificates.length === 0) {
        throw new Error(
          "No certificates found on the USB token. Please check if it is plugged in correctly.",
        );
      }

      const selectedCertificate = certificates[0];

      // ✅ Fail fast — mirrors the guard in UserDetails.handlePinSubmit so a
      //    bad read from the token never gets persisted.
      const normalized = normalizeSerial(selectedCertificate.serial_number);
      if (!normalized) {
        throw new Error(
          "The token did not return a valid serial number. Re-insert the token and try again.",
        );
      }

      await registerDSC(selectedCertificate);

      toast.success("DSC registered successfully! Pending Admin Approval.");
    } catch (err) {
      // Show the error in the prominent popup instead of a fleeting toast
      showErrorPopup(
        err.message || "An unexpected error occurred during registration.",
      );
    } finally {
      setLoading(false);
    }
  };

  const handleUnregister = async () => {
    setLoading(true);
    try {
      const formdata = new FormData();
      formdata.append("certificateId", certificateId);
      const response = await axiosInstance.post(
        "/Officer/UnRegisteredDSC",
        formdata,
      );

      if (response.data.status) {
        SetIsAlreadyRegistered(false);
        toast.success("DSC unregistered successfully.");
      } else {
        showErrorPopup(response.data.message || "Failed to unregister DSC.");
      }
    } catch (err) {
      showErrorPopup("An error occurred while trying to unregister.");
    } finally {
      setLoading(false);
    }
  };

  if (isCheckingRegistration) {
    return (
      <>
        <Box
          sx={{
            display: "flex",
            justifyContent: "center",
            alignItems: "center",
            height: "100vh",
          }}
        >
          <CircularProgress />
        </Box>
        <ToastContainer />
      </>
    );
  }

  return (
    <Container style={{ height: "100vh" }}>
      <ToastContainer />

      {/* ERROR POPUP DIALOG */}
      <Dialog
        open={errorDialogOpen}
        onClose={() => setErrorDialogOpen(false)}
        aria-labelledby="error-dialog-title"
        aria-describedby="error-dialog-description"
        PaperProps={{
          sx: { borderRadius: 3, border: "2px solid #f44336" },
        }}
      >
        <DialogTitle
          id="error-dialog-title"
          sx={{
            display: "flex",
            alignItems: "center",
            gap: 1,
            color: "#d32f2f",
            fontWeight: "bold",
          }}
        >
          <ErrorOutlineIcon fontSize="large" />
          Registration Error
        </DialogTitle>
        <DialogContent>
          <DialogContentText
            id="error-dialog-description"
            sx={{
              fontSize: "1.1rem",
              color: "text.primary",
              whiteSpace: "pre-line",
            }}
          >
            {errorMessage}
          </DialogContentText>
        </DialogContent>
        <DialogActions sx={{ p: 2 }}>
          <Button
            onClick={() => setErrorDialogOpen(false)}
            variant="contained"
            color="error"
            fullWidth
            sx={{ borderRadius: 2, py: 1 }}
          >
            Understood
          </Button>
        </DialogActions>
      </Dialog>

      <Row>
        <Col md={{ span: 6, offset: 3 }}>
          {!isAlreadyRegistered ? (
            <Box
              component="form"
              onSubmit={handleSubmit}
              sx={{
                display: "flex",
                flexDirection: "column",
                gap: 3,
                mt: 4,
                p: 3,
                backgroundColor: "#fafafa",
                borderRadius: 3,
                boxShadow: 1,
                pb: 5,
              }}
            >
              <GovPageHeader
                title="Register DSC"
                hindiTitle="डीएससी पंजीकरण"
                crumbs={[
                  { label: "Officer", path: "/officer/home" },
                  { label: "Register DSC", path: "" },
                ]}
              />

              <Typography variant="body2" color="text.secondary">
                Ensure the USB Token is plugged in and the Desktop Signer App is
                running.
              </Typography>

              {/* ✅ Document Upload Field */}
              <Box>
                <Typography variant="subtitle2" sx={{ mb: 1, fontWeight: 600 }}>
                  Upload Government Order (GO) *
                </Typography>
                <Typography
                  variant="caption"
                  color="text.secondary"
                  display="block"
                  sx={{ mb: 2 }}
                >
                  Please upload a PDF of the Government Order stating your place
                  of posting. (Max 5MB)
                </Typography>

                <Button
                  component="label"
                  variant="outlined"
                  startIcon={<CloudUploadIcon />}
                  fullWidth
                  sx={{ py: 1.5, borderStyle: "dashed" }}
                  disabled={loading}
                >
                  {govOrderFile ? govOrderFile.name : "Choose File (PDF)"}
                  <input
                    type="file"
                    hidden
                    accept=".pdf"
                    onChange={(e) => {
                      if (e.target.files && e.target.files[0]) {
                        setGovOrderFile(e.target.files[0]);
                      }
                    }}
                  />
                </Button>
              </Box>

              <TextField
                label="USB Token PIN"
                type="password"
                value={pin}
                onChange={(e) => setPin(e.target.value)}
                required
                disabled={loading}
                fullWidth
              />

              <Button
                type="submit"
                variant="contained"
                disabled={loading || !govOrderFile}
                size="large"
                sx={{ py: 1.5, fontWeight: "bold", fontSize: "1rem" }}
              >
                {loading ? (
                  <CircularProgress size={24} color="inherit" />
                ) : (
                  "Register DSC"
                )}
              </Button>
            </Box>
          ) : (
            <Box
              sx={{
                display: "flex",
                justifyContent: "center",
                alignItems: "center",
                minHeight: "90vh",
              }}
            >
              <Card
                elevation={3}
                sx={{
                  padding: 4,
                  maxWidth: 500,
                  width: "90%",
                  textAlign: "center",
                  borderRadius: 3,
                }}
              >
                <CardContent>
                  <CheckCircleIcon
                    sx={{ fontSize: 60, color: "success.main", mb: 2 }}
                  />
                  <Typography variant="h6" sx={{ fontWeight: "bold", mb: 1 }}>
                    Digital Signature Already Registered
                  </Typography>
                  <Typography
                    variant="body1"
                    sx={{ color: "text.secondary", mb: 3 }}
                  >
                    Please unregister your current token before registering a
                    new one.
                  </Typography>
                  <CustomButton
                    text={loading ? "Unregistering..." : "Unregister"}
                    onClick={handleUnregister}
                    disabled={loading}
                  />
                </CardContent>
              </Card>
            </Box>
          )}
        </Col>
      </Row>
    </Container>
  );
}
