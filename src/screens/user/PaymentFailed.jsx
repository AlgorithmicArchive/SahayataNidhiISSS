import React, { useState } from "react";
import { useSearchParams, useNavigate } from "react-router-dom";
import {
  Box,
  Typography,
  Button,
  Paper,
  CircularProgress,
} from "@mui/material";
import ErrorOutlineIcon from "@mui/icons-material/ErrorOutline";
import GovPageHeader from "../../components/gov/GovPageHeader";
import axiosInstance from "../../axiosConfig"; // Adjust path if needed
import { toast } from "react-toastify";

export default function PaymentFailed() {
  const [searchParams] = useSearchParams();
  const navigate = useNavigate();
  const ref = searchParams.get("ref");
  const [isRetrying, setIsRetrying] = useState(false);

  const handleRetry = async () => {
    // 1. Try to get the saved payload from sessionStorage
    const savedPayloadStr = sessionStorage.getItem("csc_payment_payload");

    if (!savedPayloadStr) {
      toast.error(
        "Payment session expired. Please select the application from your list to retry.",
      );
      navigate("/user/incomplete");
      return;
    }

    setIsRetrying(true);
    try {
      const payload = JSON.parse(savedPayloadStr);

      // 2. Call the initiate endpoint again with the exact same parameters
      const res = await axiosInstance.post("/api/payment/initiate", payload);

      if (res.data.status) {
        // 3. Dynamically create and submit form to CSC Gateway (same as form submission)
        const form = document.createElement("form");
        form.method = "POST";
        form.action = res.data.url;
        form.style.display = "none";

        const input = document.createElement("input");
        input.type = "hidden";
        input.name = "message";
        input.value = res.data.message;

        form.appendChild(input);
        document.body.appendChild(form);
        form.submit(); // 🚀 Redirects to CSC Gateway
      } else {
        toast.error(res.data.message || "Failed to initiate payment retry.");
        setIsRetrying(false);
      }
    } catch (error) {
      console.error("Payment retry error:", error);
      toast.error("An error occurred while retrying payment.");
      setIsRetrying(false);
    }
  };

  return (
    <Box
      sx={{
        display: "flex",
        flexDirection: "column",
        alignItems: "center",
        padding: 3,
        marginTop: "100px",
        width: "100%",
      }}
    >
      <GovPageHeader
        title="Payment Failed"
        hindiTitle="भुगतान विफल"
        crumbs={[{ label: "Payment Failed", path: "" }]}
      />

      <Paper
        elevation={3}
        sx={{
          p: 4,
          mt: 4,
          maxWidth: 500,
          textAlign: "center",
          borderRadius: 3,
        }}
      >
        <ErrorOutlineIcon sx={{ fontSize: 64, color: "#d32f2f", mb: 2 }} />

        <Typography variant="h5" fontWeight="bold" gutterBottom>
          Payment Was Not Successful
        </Typography>

        {ref && (
          <Typography variant="body1" color="text.secondary" sx={{ mb: 3 }}>
            Reference Number: <strong>{ref}</strong>
          </Typography>
        )}

        <Typography variant="body2" color="text.secondary" sx={{ mb: 4 }}>
          The transaction could not be completed. Please check your CSC wallet
          balance and try again.
        </Typography>

        <Box sx={{ display: "flex", gap: 2, justifyContent: "center" }}>
          <Button
            variant="outlined"
            color="inherit"
            onClick={() => navigate("/user/home")}
            disabled={isRetrying}
          >
            Go to Home
          </Button>
          <Button
            variant="contained"
            color="primary"
            onClick={handleRetry}
            disabled={isRetrying}
            sx={{ px: 4 }}
            startIcon={
              isRetrying ? <CircularProgress size={20} color="inherit" /> : null
            }
          >
            {isRetrying ? "Retrying..." : "Retry Payment"}
          </Button>
        </Box>
      </Paper>
    </Box>
  );
}
