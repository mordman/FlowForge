import React from 'react';
import { createRoot } from 'react-dom/client';
import App from './App';
import './app.css';

// FlowForge Admin Panel (M7, ADR-0008) — точка входа React-клиента.
createRoot(document.getElementById('root')!).render(
  <React.StrictMode>
    <App />
  </React.StrictMode>,
);
