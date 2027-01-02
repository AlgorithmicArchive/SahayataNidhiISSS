import React, { useRef, useState } from "react";
import {
  Alert,
  Box,
  Button,
  Chip,
  IconButton,
  Stack,
  TextField,
  Tooltip,
  Typography,
} from "@mui/material";
import AddIcon from "@mui/icons-material/Add";
import DeleteOutlineIcon from "@mui/icons-material/DeleteOutline";
import ArrowUpwardIcon from "@mui/icons-material/ArrowUpward";
import ArrowDownwardIcon from "@mui/icons-material/ArrowDownward";
import LockOutlinedIcon from "@mui/icons-material/LockOutlined";
import { newOptionId, parseBulkOptions, validateOptions } from "./optionUtils";

/**
 * Edits a list of { id, value, label } options.
 *
 * - An option that already existed keeps its stored `value` when its label is
 *   edited, so saved applications, conditions and follow-up fields keep
 *   matching. Its value can only be changed deliberately, with a warning.
 * - An option added in this editor uses its label as its value until saved.
 * - Options can be reordered and removed without affecting the others.
 */
const OptionsEditor = ({
  options,
  onChange,
  label = "Options",
  bulkLabel = "Add several at once (separate with ;)",
  bulkPlaceholder = "Example: General;OBC;SC;ST",
}) => {
  // ids of options created during this editing session (value follows label)
  const freshIds = useRef(new Set());
  const [unlocked, setUnlocked] = useState({});
  const [bulkText, setBulkText] = useState("");
  const [bulkNote, setBulkNote] = useState("");

  const list = Array.isArray(options) ? options : [];
  const error = validateOptions(list);

  const update = (id, patch) =>
    onChange(list.map((o) => (o.id === id ? { ...o, ...patch } : o)));

  const onLabelChange = (opt, text) => {
    if (freshIds.current.has(opt.id)) {
      update(opt.id, { label: text, value: text });
    } else {
      update(opt.id, { label: text });
    }
  };

  const move = (index, delta) => {
    const target = index + delta;
    if (target < 0 || target >= list.length) return;
    const next = [...list];
    [next[index], next[target]] = [next[target], next[index]];
    onChange(next);
  };

  const remove = (id) => onChange(list.filter((o) => o.id !== id));

  const addBlank = () => {
    const id = newOptionId();
    freshIds.current.add(id);
    onChange([...list, { id, value: "", label: "" }]);
  };

  const addBulk = () => {
    const { added, skipped } = parseBulkOptions(bulkText, list);
    added.forEach((o) => freshIds.current.add(o.id));
    if (added.length > 0) onChange([...list, ...added]);
    setBulkText("");
    setBulkNote(
      skipped.length > 0
        ? `Skipped (already in the list): ${skipped.join(", ")}`
        : "",
    );
  };

  return (
    <Box sx={{ mt: 1 }}>
      <Typography variant="subtitle2" sx={{ mb: 0.5 }}>
        {label}
      </Typography>
      <Typography
        variant="caption"
        color="text.secondary"
        sx={{ display: "block", mb: 1 }}
      >
        Renaming an existing option changes only what people see. The saved
        value stays the same, so existing applications and conditions keep
        working.
      </Typography>

      <Stack spacing={1}>
        {list.map((opt, index) => {
          const isFresh = freshIds.current.has(opt.id);
          const isUnlocked = !!unlocked[opt.id];
          const valueDiffers =
            !isFresh && String(opt.value) !== String(opt.label);
          return (
            <Box
              key={opt.id || index}
              sx={{
                border: "1px solid #e2e8f0",
                borderRadius: 1,
                p: 1,
                background: "#fff",
              }}
            >
              <Stack direction="row" spacing={1} alignItems="center">
                <TextField
                  size="small"
                  fullWidth
                  label={`Option ${index + 1}`}
                  value={opt.label ?? ""}
                  onChange={(e) => onLabelChange(opt, e.target.value)}
                />
                <Tooltip title="Move up">
                  <span>
                    <IconButton
                      size="small"
                      disabled={index === 0}
                      onClick={() => move(index, -1)}
                    >
                      <ArrowUpwardIcon fontSize="small" />
                    </IconButton>
                  </span>
                </Tooltip>
                <Tooltip title="Move down">
                  <span>
                    <IconButton
                      size="small"
                      disabled={index === list.length - 1}
                      onClick={() => move(index, 1)}
                    >
                      <ArrowDownwardIcon fontSize="small" />
                    </IconButton>
                  </span>
                </Tooltip>
                <Tooltip title="Remove option">
                  <IconButton
                    size="small"
                    color="error"
                    onClick={() => remove(opt.id)}
                  >
                    <DeleteOutlineIcon fontSize="small" />
                  </IconButton>
                </Tooltip>
              </Stack>

              {!isFresh && (
                <Box sx={{ mt: 0.75 }}>
                  {isUnlocked ? (
                    <>
                      <TextField
                        size="small"
                        fullWidth
                        label="Saved value"
                        value={opt.value ?? ""}
                        onChange={(e) =>
                          update(opt.id, { value: e.target.value })
                        }
                        helperText="Changing this updates follow-up fields and conditions in this form, but not applications already submitted or rules set elsewhere (eligibility criteria, dashboard)."
                      />
                    </>
                  ) : (
                    <Stack direction="row" spacing={1} alignItems="center">
                      <Chip
                        size="small"
                        icon={<LockOutlinedIcon />}
                        label={`Saved as: ${opt.value}`}
                        variant={valueDiffers ? "filled" : "outlined"}
                      />
                      <Button
                        size="small"
                        onClick={() =>
                          setUnlocked((p) => ({ ...p, [opt.id]: true }))
                        }
                      >
                        Change saved value
                      </Button>
                    </Stack>
                  )}
                </Box>
              )}
            </Box>
          );
        })}
      </Stack>

      {error && (
        <Alert severity="error" sx={{ mt: 1 }}>
          {error}
        </Alert>
      )}

      <Stack direction="row" spacing={1} sx={{ mt: 1.5 }} alignItems="flex-start">
        <TextField
          size="small"
          fullWidth
          label={bulkLabel}
          value={bulkText}
          placeholder={bulkPlaceholder}
          onChange={(e) => setBulkText(e.target.value)}
          onKeyDown={(e) => {
            if (e.key === "Enter") {
              e.preventDefault();
              addBulk();
            }
          }}
        />
        <Button
          variant="outlined"
          onClick={addBulk}
          disabled={!bulkText.trim()}
          sx={{ whiteSpace: "nowrap" }}
        >
          Add
        </Button>
        <Button startIcon={<AddIcon />} onClick={addBlank} sx={{ whiteSpace: "nowrap" }}>
          Blank row
        </Button>
      </Stack>
      {bulkNote && (
        <Typography variant="caption" color="warning.main" sx={{ display: "block", mt: 0.5 }}>
          {bulkNote}
        </Typography>
      )}
    </Box>
  );
};

export default OptionsEditor;
