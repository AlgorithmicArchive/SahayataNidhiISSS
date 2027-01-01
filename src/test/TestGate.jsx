import React, { useEffect, useState } from "react";
import { Box, CircularProgress, Typography } from "@mui/material";
import axiosInstance from "../axiosConfig";

/**
 * Wraps every test page. Asks the server whether this account may use the test section and renders
 * nothing of the page unless the answer is yes — anyone else just sees a plain "page not found".
 * (The /Sandbox/... endpoints enforce the same rule on the server; this only hides the screens.)
 */
export default function TestGate({ children }) {
  const [state, setState] = useState("checking"); // checking | allowed | denied

  useEffect(() => {
    let cancelled = false;
    axiosInstance
      .get("/Sandbox/CanAccess")
      .then(({ data }) => !cancelled && setState(data?.allowed === true ? "allowed" : "denied"))
      .catch(() => !cancelled && setState("denied"));
    return () => {
      cancelled = true;
    };
  }, []);

  if (state === "checking") {
    return (
      <Box sx={{ display: "flex", justifyContent: "center", mt: 10 }}>
        <CircularProgress />
      </Box>
    );
  }

  if (state === "denied") {
    return (
      <Box sx={{ textAlign: "center", mt: 10 }}>
        <Typography variant="h4" gutterBottom>
          404
        </Typography>
        <Typography color="text.secondary">Page not found.</Typography>
      </Box>
    );
  }

  return children;
}
