import React from "react";
import { useNavigate } from "react-router-dom";
import { Button, Container, Typography } from "@mui/material";
import HourglassEmptyIcon from "@mui/icons-material/HourglassEmpty";

export default function CscLoginComingSoon() {
  const navigate = useNavigate();

  return (
    <Container
      maxWidth={false}
      sx={{
        width: "100vw",
        height: "100vh",
        display: "flex",
        flexDirection: "column",
        justifyContent: "center",
        alignItems: "center",
        textAlign: "center",
        gap: 2,
        px: 3,
      }}
    >
      <HourglassEmptyIcon sx={{ fontSize: 96, color: "primary.main", mb: 1 }} />

      <Typography sx={{ fontSize: { xs: 32, sm: 48 }, fontWeight: "bold" }}>
        CSC Login Coming Soon
      </Typography>

      <Typography
        sx={{
          fontSize: { xs: 16, sm: 20 },
          color: "text.secondary",
          maxWidth: 640,
          lineHeight: 1.6,
        }}
      >
        The ability to log in via CSC / JanParichay is temporarily unavailable
        and will be enabled shortly. Please use the regular login for now.
      </Typography>

      <Button
        variant="contained"
        size="large"
        onClick={() => navigate("/")}
        sx={{ mt: 2, textTransform: "none", fontSize: 16, px: 4 }}
      >
        Back to Home
      </Button>

      <Typography sx={{ fontSize: 13, color: "text.disabled", mt: 1 }}>
        If you believe this is a mistake, please contact support.
      </Typography>
    </Container>
  );
}
