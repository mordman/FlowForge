// Инициализация локализации (§6 RU/EN): свой словарь + DevExtreme locale.
import { locale as dxLocale } from 'devextreme/localization';
import { getLang, setLang } from './i18n';
import { loadSettings } from './state/settings';

const settings = typeof window !== 'undefined' ? loadSettings() : null;
if (settings?.lang) setLang(settings.lang);
if (typeof window !== 'undefined') {
  dxLocale(getLang());
}
