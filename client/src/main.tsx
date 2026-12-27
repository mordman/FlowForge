import React from 'react';
import { createRoot } from 'react-dom/client';
import { loadMessages, locale } from 'devextreme/localization';
import ruDxMessages from 'devextreme/esm/localization/messages/ru.json';
import enDxMessages from 'devextreme/esm/localization/messages/en.json';

// DevExtreme стили + лицензия + локализация
import 'devextreme/dist/css/dx.common.css';
import 'devextreme/dist/css/dx.light.css';
import './devexpress-license';
import './i18n-init';

import App from './components/App';

// Локализация виджетов DevExtreme (§6 RU/EN): messages + locale
loadMessages(ruDxMessages);
loadMessages(enDxMessages);

const rootEl = document.getElementById('root');
if (rootEl) {
  createRoot(rootEl).render(<App />);
}
