import React, { useEffect, useRef, useState } from "react";
import {
  Box,
  FormControl,
  FormHelperText,
  Button,
  Autocomplete,
  TextField,
  Typography,
  InputAdornment,
  CircularProgress,
} from "@mui/material";
import { useForm, Controller } from "react-hook-form";
import MiscellaneousServicesIcon from "@mui/icons-material/MiscellaneousServices";
import SearchIcon from "@mui/icons-material/Search";
import ArrowForwardIcon from "@mui/icons-material/ArrowForward";

const ServiceSelectionForm = ({ services, errors, onServiceSelect, value }) => {
  const { control, handleSubmit, setValue } = useForm();
  const [selectedValue, setSelectedValue] = useState(null);

  // Prevents firing onServiceSelect twice for the same service
  // (e.g. selecting the already-selected item, or single-service auto-select
  // firing on every re-render).
  const lastTriggeredRef = useRef(null);

  const triggerSelect = (serviceObj) => {
    if (!serviceObj) return;
    const v = serviceObj.value;
    if (lastTriggeredRef.current === v) return;
    lastTriggeredRef.current = v;
    onServiceSelect(v);
  };

  // Kept only for keyboard users who land on the (now-optional) button
  // and press Enter. Selection itself triggers the action.
  const onSubmit = (data) => {
    if (data.Service) {
      triggerSelect(data.Service);
    }
  };

  useEffect(() => {
    if (services.length === 1) {
      const defaultService = services[0];
      setSelectedValue(defaultService);
      setValue("Service", defaultService);
      triggerSelect(defaultService); // <- auto-fire, no button needed
    } else if (selectedValue === null) {
      const match =
        value != null
          ? services.find((s) => String(s.value) === String(value))
          : undefined;
      if (match) {
        setSelectedValue(match);
        setValue("Service", match);
        // NOTE: intentionally do NOT call triggerSelect here — this is a
        // parent-driven preselection, not a user action. Auto-firing here
        // would create a feedback loop with the parent's `value` prop.
      } else {
        setSelectedValue(null);
        setValue("Service", null);
      }
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [services]);

  const hasError = Boolean(errors?.Service);

  return (
    <Box
      component="form"
      onSubmit={handleSubmit(onSubmit)}
      sx={{
        margin: "0 auto",
        width: "100%",
        display: "flex",
        flexDirection: "column",
        justifyContent: "center",
      }}
    >
      {/* Header (unchanged) */}
      <Box sx={{ display: "flex", alignItems: "center", gap: 1.5, mb: 2.5 }}>
        <Box
          sx={{
            width: 46,
            height: 46,
            borderRadius: 2,
            bgcolor: "#EFF6FF",
            border: "1px solid #D9E2EC",
            display: "flex",
            alignItems: "center",
            justifyContent: "center",
            flexShrink: 0,
          }}
        >
          <MiscellaneousServicesIcon sx={{ fontSize: 28, color: "#17418F" }} />
        </Box>
        <Box>
          <Typography variant="h6" sx={{ fontWeight: 700, color: "#0F172A" }}>
            Select Service
          </Typography>
          <Typography variant="body2" sx={{ color: "#4A5568" }}>
            Choose a service to view its applications and actions
          </Typography>
        </Box>
      </Box>

      <FormControl fullWidth margin="normal" error={hasError}>
        <Controller
          name="Service"
          control={control}
          rules={{
            required: "Please select a service",
            validate: (val) => val !== null || "Please select a service",
          }}
          render={({
            field: { onChange, ...field },
            fieldState: { error },
          }) => (
            <Autocomplete
              {...field}
              value={selectedValue}
              onChange={(event, newValue) => {
                setSelectedValue(newValue);
                onChange(newValue);
                triggerSelect(newValue); // <- auto-fire on dropdown pick
              }}
              options={services}
              getOptionLabel={(option) => option.label || ""}
              isOptionEqualToValue={(option, optVal) =>
                option.value === optVal?.value
              }
              loading={services.length === 0}
              noOptionsText="No services available"
              clearText="Clear"
              openText="Open"
              closeText="Close"
              loadingText={
                <Box sx={{ display: "flex", alignItems: "center", gap: 1 }}>
                  <CircularProgress size={18} color="primary" />
                  <span>Loading services...</span>
                </Box>
              }
              renderInput={(params) => (
                <TextField
                  {...params}
                  label="Service"
                  placeholder="Search or select a service"
                  error={Boolean(error || hasError)}
                  helperText={error?.message || errors?.Service?.message}
                  variant="outlined"
                  InputProps={{
                    ...params.InputProps,
                    startAdornment: (
                      <>
                        <InputAdornment position="start">
                          <SearchIcon sx={{ color: "#17418F" }} />
                        </InputAdornment>
                        {params.InputProps.startAdornment}
                      </>
                    ),
                  }}
                  sx={{
                    "& .MuiOutlinedInput-root": {
                      borderRadius: "10px",
                      backgroundColor: "#FFFFFF",
                      "& fieldset": { borderColor: "#D9E2EC" },
                      "&:hover fieldset": { borderColor: "#3D63B0" },
                      "&.Mui-focused fieldset": {
                        borderColor: "#17418F",
                        boxShadow: "0 0 0 3px rgba(23, 65, 143, 0.15)",
                      },
                      "&.Mui-error fieldset": { borderColor: "#B3261E" },
                    },
                    "& .MuiInputLabel-root": {
                      "&.Mui-focused": { color: "#17418F" },
                    },
                  }}
                />
              )}
            />
          )}
        />
        {hasError && !errors.Service?.message && (
          <FormHelperText sx={{ ml: 1.75 }}>
            This field is required
          </FormHelperText>
        )}
      </FormControl>
    </Box>
  );
};

export default ServiceSelectionForm;
