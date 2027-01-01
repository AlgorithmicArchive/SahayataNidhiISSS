import { Alert, Box } from "@mui/material";
import React from "react";
import TestDynamicScrollableForm from "./TestDynamicScrollableForm";

// Same application form as real submissions, posting into the test sandbox table.
export default function TestForm() {
  return (
    <Box
      sx={{
        width: "100%",
        minHeight: "90vh",
        boxSizing: "border-box",
        background: "linear-gradient(to bottom right, #f4f9ff 0%, #f9f3ec 100%)",
      }}
    >
      <Alert severity="warning" sx={{ m: 2 }}>
        TEST MODE — this application is saved to the test table only. Aadhaar
        OTP, eligibility checks, payments and notifications are skipped.
      </Alert>
      <TestDynamicScrollableForm />
    </Box>
  );
}
