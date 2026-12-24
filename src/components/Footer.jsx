import { Box, Grid, Typography, Link, Container } from "@mui/material";
import React, { useContext } from "react";
import { useNavigate } from "react-router-dom";
import { toast } from "react-toastify";

// ⚠️ IMPORTANT: Adjust this import path to match your project's folder structure
import { UserContext } from "../UserContext";

// Icons
import EmailIcon from "@mui/icons-material/Email";
import LocationOnIcon from "@mui/icons-material/LocationOn";
import TwitterIcon from "@mui/icons-material/Twitter";
import FacebookIcon from "@mui/icons-material/Facebook";
import YouTubeIcon from "@mui/icons-material/YouTube";
import InstagramIcon from "@mui/icons-material/Instagram";

export default function Footer() {
  const navigate = useNavigate();

  // Consume context to check if user is already authenticated
  const { userType, verified } = useContext(UserContext);

  // Standard navigation for non-protected links (like Home)
  const handleNav = (path) => (e) => {
    e.preventDefault();
    navigate(path);
    // Automatically scroll to the top of the page
    window.scrollTo({ top: 0, behavior: "smooth" });
  };

  // SSO Navigation logic matching your MyNavbar component
  const handleSSONavigate = (targetPath) => async (e) => {
    e.preventDefault();

    // If already logged in, just navigate normally without triggering SSO
    if (userType && verified) {
      navigate(targetPath);
      window.scrollTo({ top: 0, behavior: "smooth" }); // Also scroll to top here
      return;
    }

    try {
      // Store intended destination so the app can redirect there after successful SSO login
      if (targetPath) {
        sessionStorage.setItem("post_sso_redirect", targetPath);
      }

      const API_BASE = window.__CONFIG__?.API_URL || "";
      const SSO_TIMEOUT = 5000;

      const ssoPromise = fetch(`${API_BASE}/Home/InitiateSSO`, {
        method: "GET",
      });
      const timeoutPromise = new Promise((_, reject) =>
        setTimeout(() => reject(new Error("SSO timeout")), SSO_TIMEOUT),
      );

      const response = await Promise.race([ssoPromise, timeoutPromise]);
      const d = await response.json();

      if (d.redirectUrl) {
        toast.success("Redirecting to SSO provider...");
        setTimeout(() => (window.location.href = d.redirectUrl), 300);
      } else {
        toast.warning(d.message || "SSO failed");
        navigate("/");
      }
    } catch (error) {
      let errorMessage = "Login error";
      if (error.message === "SSO timeout") {
        errorMessage = "SSO service timeout ";
      } else if (error.name === "TypeError") {
        errorMessage = "Network error ";
      }
      toast.warning(errorMessage);
      navigate("/");
    }
  };

  const linkStyle = {
    color: "rgba(255, 255, 255, 0.7)",
    textDecoration: "none",
    fontSize: "0.9rem",
    fontWeight: 400,
    display: "block",
    mb: 1.5,
    transition: "all 0.2s ease",
    "&:hover": {
      color: "#F9A825", // Brand orange/gold on hover
      transform: "translateX(4px)",
    },
  };

  const buttonLinkStyle = {
    ...linkStyle,
    cursor: "pointer",
    background: "transparent",
    border: "none",
    padding: 0,
    font: "inherit",
    textAlign: "left",
    width: "100%",
  };

  const sectionTitleStyle = {
    color: "#F9A825",
    fontWeight: 700,
    fontSize: "1.1rem",
    mb: 2.5,
    textTransform: "uppercase",
    letterSpacing: "0.5px",
    position: "relative",
    pb: 1,
    "&::after": {
      content: '""',
      position: "absolute",
      bottom: 0,
      left: 0,
      width: "40px",
      height: "3px",
      bgcolor: "#2563EB",
      borderRadius: "2px",
    },
  };

  return (
    <Box
      component="footer"
      sx={{
        background: "linear-gradient(180deg, #0F172A 0%, #1E293B 100%)",
        color: "white",
        position: "relative",
        pt: 8,
        pb: 0,
        mt: 8,
        borderTop: "4px solid",
        borderImage: "linear-gradient(to right, #2563EB, #F9A825) 1",
      }}
    >
      <Container maxWidth="lg">
        <Grid container spacing={4}>
          {/* Column 1: Branding & About */}
          <Grid item xs={12} md={4}>
            <Box sx={{ display: "flex", alignItems: "center", mb: 3 }}>
              <Box>
                <Typography
                  variant="h5"
                  sx={{ fontWeight: 800, color: "white", lineHeight: 1.2 }}
                >
                  Citizen eServices
                </Typography>
                <Typography
                  variant="body2"
                  sx={{ color: "rgba(255,255,255,0.6)" }}
                >
                  Social Welfare Department Portal
                </Typography>
              </Box>
            </Box>

            <Typography
              variant="body2"
              sx={{ color: "rgba(255,255,255,0.7)", mb: 2, lineHeight: 1.7 }}
            >
              Facilitating transparent and structured financial assistance to
              eligible citizens of Jammu & Kashmir through a digital-first
              approach.
            </Typography>
          </Grid>

          {/* Column 2: Portal Links */}
          <Grid item xs={6} sm={4} md={2}>
            <Typography sx={sectionTitleStyle}>Portal</Typography>
            <Box sx={{ display: "flex", flexDirection: "column" }}>
              {/* Standard Link for Home with smooth scroll to top */}
              <Link href="/" onClick={handleNav("/")} sx={linkStyle}>
                Home
              </Link>

              {/* Button-styled Links for SSO-protected routes */}
              <Link
                component="button"
                onClick={handleSSONavigate("/user/services")}
                sx={buttonLinkStyle}
              >
                Apply for Service
              </Link>
              <Link
                component="button"
                onClick={handleSSONavigate("/user/initiated")}
                sx={buttonLinkStyle}
              >
                Track Status
              </Link>
              <Link
                component="button"
                onClick={handleSSONavigate("/")}
                sx={buttonLinkStyle}
              >
                Register / Login
              </Link>
            </Box>
          </Grid>

          {/* Column 3: Government Info */}
          <Grid item xs={6} sm={4} md={2}>
            <Typography sx={sectionTitleStyle}>Information</Typography>
            <Box sx={{ display: "flex", flexDirection: "column" }}>
              <Link
                href="https://rtionline.jk.gov.in/"
                target="_blank"
                sx={linkStyle}
              >
                RTI
              </Link>
              <Link
                href="https://samadhan.jk.gov.in/login"
                target="_blank"
                sx={linkStyle}
              >
                Grievance
              </Link>
            </Box>
          </Grid>

          {/* Column 4: Contact Info — plain text only */}
          <Grid item xs={12} sm={4} md={4}>
            <Typography sx={sectionTitleStyle}>Reach Us</Typography>
            <Box sx={{ display: "flex", flexDirection: "column", gap: 2 }}>
              {/* Director Jammu */}
              <Box sx={{ display: "flex", alignItems: "flex-start", gap: 1.5 }}>
                <EmailIcon sx={{ color: "#F9A825", mt: 0.3 }} />
                <Typography
                  variant="body2"
                  sx={{ color: "rgba(255,255,255,0.8)", lineHeight: 1.6 }}
                >
                  Directorate of Social Welfare, Jammu
                  <br />
                  (director[dot]swj[at]jk[dt]gov[dot]in)
                </Typography>
              </Box>

              {/* Director Kashmir */}
              <Box sx={{ display: "flex", alignItems: "flex-start", gap: 1.5 }}>
                <EmailIcon sx={{ color: "#F9A825", mt: 0.3 }} />
                <Typography
                  variant="body2"
                  sx={{ color: "rgba(255,255,255,0.8)", lineHeight: 1.6 }}
                >
                  Directorate of Social Welfare, Kashmir
                  <br />
                  (dirswkmr-jk[at]nic[dot]in)
                </Typography>
              </Box>
            </Box>
          </Grid>
        </Grid>

        {/* Government Initiatives Strip */}
        <Box
          sx={{
            mt: 6,
            py: 3,
            borderTop: "1px solid rgba(255,255,255,0.1)",
            borderBottom: "1px solid rgba(255,255,255,0.1)",
            display: "flex",
            justifyContent: "center",
            alignItems: "center",
            flexWrap: "wrap",
            gap: { xs: 3, md: 6 },
            opacity: 0.6,
            "&:hover": { opacity: 0.9 },
            transition: "opacity 0.3s ease",
          }}
        >
          {[
            { name: "Digital India", url: "https://www.digitalindia.gov.in/" },
            { name: "NIC", url: "https://www.nic.in/" },
            { name: "MeitY", url: "https://www.meity.gov.in/" },
            { name: "MyGov", url: "https://www.mygov.in/" },
            { name: "J&K Govt", url: "https://jkgad.nic.in/" },
          ].map((initiative) => (
            <Link
              key={initiative.name}
              href={initiative.url}
              target="_blank"
              rel="noopener noreferrer"
              variant="caption"
              sx={{
                fontWeight: 700,
                letterSpacing: "1px",
                color: "rgba(255,255,255,0.8)",
                textTransform: "uppercase",
                textDecoration: "none",
                transition: "color 0.2s ease",
                "&:hover": {
                  color: "#F9A825",
                  textDecoration: "underline",
                },
              }}
            >
              {initiative.name}
            </Link>
          ))}
        </Box>

        {/* Bottom Bar — copyright only */}
        <Box
          sx={{
            mt: 4,
            py: 3,
            bgcolor: "#0B1120",
            mx: { xs: -2, sm: -3, md: -4 },
            px: { xs: 2, sm: 3, md: 4 },
          }}
        >
          <Typography
            variant="body2"
            sx={{
              color: "rgba(255,255,255,0.6)",
              fontSize: "0.85rem",
              textAlign: "center",
            }}
          >
            © {new Date().getFullYear()} Department of Social Welfare, J&K. All
            rights reserved.
          </Typography>
        </Box>
      </Container>
    </Box>
  );
}
