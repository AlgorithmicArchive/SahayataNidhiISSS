import React from "react";
import { Route } from "react-router-dom";
import TestSubmission from "./TestSubmission";
import TestForm from "./TestForm";
import TestApplications from "./TestApplications";
import TestUserDetails from "./TestUserDetails";
import TestGate from "./TestGate";

// Routes for the test sandbox. RoutesComponent only spreads these two arrays into the existing
// /user and /officer layouts, so the test screens inherit the same auth guard and layout.
export const citizenTestRoutes = [
  <Route key="user-sandbox" path="sandbox" element={<TestGate><TestSubmission /></TestGate>} />,
  <Route key="user-sandboxform" path="sandboxform" element={<TestGate><TestForm /></TestGate>} />,
];

export const officerTestRoutes = [
  <Route key="officer-sandbox" path="sandbox" element={<TestGate><TestApplications /></TestGate>} />,
  <Route key="officer-sandboxdetails" path="sandboxdetails" element={<TestGate><TestUserDetails /></TestGate>} />,
];
