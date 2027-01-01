import React, { useCallback, useEffect, useState } from "react";
import {
  Alert,
  Box,
  Button,
  Chip,
  Divider,
  MenuItem,
  Paper,
  Stack,
  TextField,
  Typography,
} from "@mui/material";
import { useNavigate } from "react-router-dom";
import { toast } from "react-toastify";
import axiosInstance from "../axiosConfig";

/**
 * Test sandbox – citizen side. Everything here reads/writes the
 * citizen_applications_test table only (no SMS / email / payment).
 */
export default function TestSubmission() {
  const navigate = useNavigate();
  const [services, setServices] = useState([]);
  const [serviceId, setServiceId] = useState("");
  const [apps, setApps] = useState([]);

  const loadApps = useCallback(async () => {
    const { data } = await axiosInstance.get("/Sandbox/MyApplications");
    if (data.status) setApps(data.applications);
  }, []);

  useEffect(() => {
    (async () => {
      const s = await axiosInstance.get("/Sandbox/GetServices");
      setServices(s.data.services || []);
      loadApps();
    })().catch(() => toast.error("Could not load test data"));
  }, [loadApps]);

  // Opens the REAL application form (DynamicScrollableForm) in test mode.
  const startForm = () => {
    if (!serviceId) return toast.warn("Choose a service");
    navigate("/user/sandboxform", { state: { ServiceId: serviceId } });
  };

  const resubmit = async (referenceNumber) => {
    const { data } = await axiosInstance.post("/Sandbox/Resubmit", {
      referenceNumber,
    });
    data.status ? toast.success(data.message) : toast.error(data.message);
    loadApps();
  };

  const clearMine = async () => {
    const { data } = await axiosInstance.post("/Sandbox/DeleteMine");
    toast.info(`Deleted ${data.deleted} test application(s)`);
    loadApps();
  };

  return (
    <Box sx={{ p: { xs: 1, md: 3 }, maxWidth: 1100, mx: "auto" }}>
      <Alert severity="warning" sx={{ mb: 2 }}>
        TEST MODE — applications created here go to the test table and are
        never sent to real officers' live queues, SMS, email or payment.
      </Alert>

      <Paper sx={{ p: 3, mb: 3 }}>
        <Typography variant="h6" gutterBottom>
          Submit a test application
        </Typography>
        <Typography variant="body2" color="text.secondary" mb={2}>
          Opens the full application form for the chosen service — same
          fields, documents and layout as a real application.
        </Typography>
        <Stack direction={{ xs: "column", sm: "row" }} spacing={2}>
          <TextField
            select
            fullWidth
            label="Service"
            value={serviceId}
            onChange={(e) => setServiceId(e.target.value)}
          >
            {services.map((s) => (
              <MenuItem key={s.serviceId} value={s.serviceId}>
                {s.serviceName}
              </MenuItem>
            ))}
          </TextField>
          <Button variant="contained" sx={{ minWidth: 200 }} onClick={startForm}>
            Open application form
          </Button>
        </Stack>
      </Paper>

      <Paper sx={{ p: 3 }}>
        <Stack direction="row" justifyContent="space-between" mb={1}>
          <Typography variant="h6">My test applications</Typography>
          <Stack direction="row" spacing={1}>
            <Button size="small" onClick={loadApps}>
              Refresh
            </Button>
            <Button size="small" color="error" onClick={clearMine}>
              Delete all mine
            </Button>
          </Stack>
        </Stack>
        {apps.length === 0 && (
          <Typography color="text.secondary">No test applications.</Typography>
        )}
        {apps.map((a) => (
          <Box key={a.referenceNumber} sx={{ py: 1.5 }}>
            <Divider sx={{ mb: 1.5 }} />
            <Stack
              direction="row"
              spacing={1}
              alignItems="center"
              flexWrap="wrap"
            >
              <Typography fontWeight={600}>{a.referenceNumber}</Typography>
              <Chip size="small" label={a.status} />
              <Typography variant="body2" color="text.secondary">
                {a.serviceName} · with {a.currentlyWith || "—"}
              </Typography>
              {a.canResubmit && (
                <Button
                  size="small"
                  variant="outlined"
                  onClick={() => resubmit(a.referenceNumber)}
                >
                  Resubmit
                </Button>
              )}
            </Stack>
            {a.history.map((h, i) => (
              <Typography key={i} variant="body2" sx={{ ml: 2 }}>
                {h.designation}: <b>{h.status}</b>
                {h.completedAt ? ` (${h.completedAt})` : ""}
                {h.remarks ? ` — ${h.remarks}` : ""}
              </Typography>
            ))}
          </Box>
        ))}
      </Paper>
    </Box>
  );
}
