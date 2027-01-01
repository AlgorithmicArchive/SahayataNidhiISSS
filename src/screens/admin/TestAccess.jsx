import React, { useCallback, useEffect, useState } from "react";
import {
  Alert,
  Box,
  Button,
  Chip,
  Paper,
  Stack,
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableRow,
  TextField,
  Typography,
} from "@mui/material";
import { toast } from "react-toastify";
import axiosInstance from "../../axiosConfig";

const MIN_LENGTH = 3;

/**
 * Admin: who may use the test section.
 * Nobody can by default. Access is stored as "IsTestUser": true inside users.additionaldetails and
 * only changes when an admin presses Allow / Remove here.
 */
export default function TestAccess() {
  const [query, setQuery] = useState("");
  const [results, setResults] = useState(null); // null = nothing searched yet
  const [truncated, setTruncated] = useState(false);
  const [testers, setTesters] = useState([]);
  const [busyId, setBusyId] = useState(null);
  const [searching, setSearching] = useState(false);

  const loadTesters = useCallback(async () => {
    const { data } = await axiosInstance.get("/api/allowedusers");
    if (data.status) setTesters(data.users);
  }, []);

  useEffect(() => {
    loadTesters().catch(() => toast.error("Could not load test users"));
  }, [loadTesters]);

  const search = async (e) => {
    e?.preventDefault();
    const q = query.trim();
    if (q.length < MIN_LENGTH) {
      toast.warn(`Type at least ${MIN_LENGTH} characters`);
      return;
    }
    setSearching(true);
    try {
      const { data } = await axiosInstance.get("/api/searchusers", {
        params: { q },
      });
      if (!data.status) {
        toast.warn(data.message);
        return;
      }
      setResults(data.users);
      setTruncated(!!data.truncated);
    } catch {
      toast.error("Search failed");
    } finally {
      setSearching(false);
    }
  };

  const setAccess = async (user, allow) => {
    setBusyId(user.userId);
    try {
      const { data } = await axiosInstance.post("/api/updateaccess", {
        userId: user.userId,
        allow,
      });
      if (!data.status) {
        toast.error(data.message);
        return;
      }
      toast.success(data.message);
      // Reflect the change in both tables without another round trip.
      setResults((prev) =>
        prev?.map((u) =>
          u.userId === user.userId ? { ...u, isTestUser: allow } : u,
        ),
      );
      await loadTesters();
    } catch {
      toast.error("Could not change access");
    } finally {
      setBusyId(null);
    }
  };

  const renderTable = (rows) => (
    <Table size="small">
      <TableHead>
        <TableRow>
          <TableCell>Username</TableCell>
          <TableCell>Name</TableCell>
          <TableCell>Type</TableCell>
          <TableCell>Email</TableCell>
          <TableCell>Mobile</TableCell>
          <TableCell>Test access</TableCell>
          <TableCell align="right">Action</TableCell>
        </TableRow>
      </TableHead>
      <TableBody>
        {rows.map((u) => (
          <TableRow key={u.userId} hover>
            <TableCell>{u.username}</TableCell>
            <TableCell>{u.name}</TableCell>
            <TableCell>{u.userType}</TableCell>
            <TableCell>{u.email}</TableCell>
            <TableCell>{u.mobileNumber}</TableCell>
            <TableCell>
              {u.isTestUser ? (
                <Chip size="small" color="success" label="Allowed" />
              ) : (
                <Chip size="small" label="Not allowed" />
              )}
            </TableCell>
            <TableCell align="right">
              {u.isTestUser ? (
                <Button
                  size="small"
                  color="error"
                  variant="outlined"
                  disabled={busyId === u.userId}
                  onClick={() => setAccess(u, false)}
                >
                  Remove access
                </Button>
              ) : (
                <Button
                  size="small"
                  variant="contained"
                  disabled={busyId === u.userId}
                  onClick={() => setAccess(u, true)}
                >
                  Allow access
                </Button>
              )}
            </TableCell>
          </TableRow>
        ))}
      </TableBody>
    </Table>
  );

  return (
    <Box sx={{ p: { xs: 1, md: 3 }, maxWidth: 1200, mx: "auto" }}>
      <Alert severity="info" sx={{ mb: 2 }}>
        Test section access — no one can open the test pages unless you allow
        them here. A user who is allowed sees the test submission / test officer
        pages; everybody else gets "not found".
      </Alert>

      <Paper sx={{ p: 3, mb: 3 }}>
        <Typography variant="h6" gutterBottom>
          Find a user
        </Typography>
        <form onSubmit={search}>
          <Stack direction={{ xs: "column", sm: "row" }} spacing={2}>
            <TextField
              fullWidth
              size="small"
              label="Username, email or mobile number"
              value={query}
              onChange={(e) => setQuery(e.target.value)}
            />
            <Button type="submit" variant="contained" disabled={searching}>
              Search
            </Button>
          </Stack>
        </form>

        {results && (
          <Box sx={{ mt: 2, overflowX: "auto" }}>
            {results.length === 0 ? (
              <Typography color="text.secondary">No users found.</Typography>
            ) : (
              renderTable(results)
            )}
            {truncated && (
              <Typography variant="caption" color="text.secondary">
                Showing the first 25 matches — type more to narrow it down.
              </Typography>
            )}
          </Box>
        )}
      </Paper>

      <Paper sx={{ p: 3 }}>
        <Typography variant="h6" gutterBottom>
          Users with test access ({testers.length})
        </Typography>
        {testers.length === 0 ? (
          <Typography color="text.secondary">
            Nobody has been allowed yet.
          </Typography>
        ) : (
          <Box sx={{ overflowX: "auto" }}>{renderTable(testers)}</Box>
        )}
      </Paper>
    </Box>
  );
}
