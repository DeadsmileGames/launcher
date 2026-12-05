import React from "react";
import ReactDOM from "react-dom/client";
import "@epicgames/epic-typeface-inter";
import "@epicgames/eds-tokens/low-density/tokens.scoped.css";
import "@epicgames/eds-tokens/high-density/tokens.scoped.css";
import App from "./App";
import "./styles.css";

ReactDOM.createRoot(document.getElementById("root")!).render(
  <React.StrictMode>
    <App />
  </React.StrictMode>,
);