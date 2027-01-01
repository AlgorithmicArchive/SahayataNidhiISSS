import React from "react";
import { Modal, Box, Typography, Button } from "@mui/material";
import CancelIcon from "@mui/icons-material/Cancel";
import CustomButton from "../components/CustomButton";
import TestPdfViewer from "./TestPdfViewer";

const style = {
  position: "absolute",
  top: "50%",
  left: "50%",
  transform: "translate(-50%, -50%)",
  bgcolor: "background.paper",
  boxShadow: 24,
  p: 4,
};

// TEST: copy of components/BasicModal.jsx (the pdf + action-button + additionalContent parts the
// sanction-letter dialog uses) that shows the PDF through TestPdfViewer (/Sandbox/DisplayFile).
const TestBasicModal = ({
  open,
  handleClose,
  Title,
  pdf,
  handleActionButton,
  buttonText = "",
  additionalContent = null,
  sx = {},
}) => {
  return (
    <Modal open={open} onClose={handleClose}>
      <Box
        sx={[
          style,
          {
            maxHeight: "650px",
            overflowY: "scroll",
            width: { xs: "100%", md: "90%" },
          },
          ...(Array.isArray(sx) ? sx : [sx]),
        ]}
      >
        <Box sx={{ display: "flex", justifyContent: "space-between" }}>
          <Typography variant="h6" component="h2" sx={{ textAlign: "center" }}>
            {Title}
          </Typography>
          <CancelIcon
            color="primary.main"
            onClick={handleClose}
            sx={{ cursor: "pointer", fontSize: "18px" }}
          />
        </Box>
        <Box sx={{ mt: 2, width: "100%" }}>
          {pdf != null && (
            <TestPdfViewer
              pdfUrl={pdf}
              path={pdf}
              exportButton={true}
              width={"50%"}
            />
          )}
        </Box>
        {additionalContent && (
          <Box sx={{ mt: 2, mb: 2 }}>{additionalContent}</Box>
        )}
        <Box
          sx={{
            display: "flex",
            justifyContent: "center",
            alignItems: "center",
            gap: 5,
          }}
        >
          <Box
            sx={{
              display: "flex",
              flexDirection: "column",
              justifyContent: "center",
              alignItems: "center",
              gap: 2,
            }}
          >
            {handleActionButton && buttonText && (
              <CustomButton text={buttonText} onClick={handleActionButton} />
            )}
            <Button variant="outlined" onClick={handleClose} sx={{ mt: 2 }}>
              Close
            </Button>
          </Box>
        </Box>
      </Box>
    </Modal>
  );
};

export default TestBasicModal;
