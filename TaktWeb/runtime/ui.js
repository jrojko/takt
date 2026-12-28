import { language, locale } from "./i18n.js";

const svgNamespace = "http://www.w3.org/2000/svg";
const paths = {
  overview: "M3 3h7v7H3z M14 3h7v7h-7z M3 14h7v7H3z M14 14h7v7h-7z",
  plan: "M3 3h18v18H3z M11 3v9h10 M3 15h8v6 M11 12v3",
  light: "M9 18h6 M10 22h4 M8 14a6 6 0 1 1 8 0c-.6.6-1 1.3-1 2H9c0-.7-.4-1.4-1-2Z",
  blind: "M4 4h16v16H4z M4 8h16 M4 12h16 M4 16h16",
  drop: "M12 2C9 7 5 10 5 15a7 7 0 0 0 14 0c0-5-4-8-7-13Z",
  rain: "M5 13a3 3 0 0 1 0-6 5 5 0 0 1 9-2 4 4 0 0 1 4 8H5z M8 16l-1 3 M13 16l-1 3 M18 16l-1 3",
  activity: "M2 12h4l3-7 5 14 3-7h5",
  solar: "M12 3v2 M12 19v2 M3 12h2 M19 12h2 M5.6 5.6 7 7 M17 17l1.4 1.4 M5.6 18.4 7 17 M17 7l1.4-1.4 M16 12a4 4 0 1 1-8 0 4 4 0 0 1 8 0Z",
  battery: "M3 6h16v12H3z M22 10v4 M7 9v6 M11 9v6 M15 9v6",
  temperature: "M14 14.8V5a2 2 0 0 0-4 0v9.8a4 4 0 1 0 4 0Z M12 9v7",
  wind: "M3 8h11a3 3 0 1 0-3-3 M3 12h16a3 3 0 1 1-3 3 M3 16h7",
  gauge: "M4.9 18a9 9 0 1 1 14.2 0 M12 13l4-5 M12 13a1 1 0 1 0 0 .01",
  alarm: "M12 3l8 3v6c0 4.5-3.4 8-8 9-4.6-1-8-4.5-8-9V6z M9 12l2 2 4-4",
  garden: "M12 21v-7 M12 14c-4 0-7-3-7-7 4 0 7 3 7 7Z M12 14c0-4 3-7 7-7 0 4-3 7-7 7Z M7 21h10",
  heat: "M12 2c1 5 6 7 6 13a6 6 0 0 1-12 0c0-3 2-4 2-7 2 1 3 2 3 4 2-2 2-6 1-10Z",
  home: "M3 11l9-8 9 8 M5 10v11h14V10 M10 21v-6h4v6",
  grid: "M8 21l4-18 4 18 M5 8h14 M6 13h12 M9.5 14l5 7 M14.5 14l-5 7",
  arrow: "M5 12h14 M13 6l6 6-6 6",
  menu: "M4 6h16 M4 12h16 M4 18h16",
  search: "M15 15l5 5 M17 10a7 7 0 1 1-14 0 7 7 0 0 1 14 0Z",
  sun: "M12 2v2 M12 20v2 M2 12h2 M20 12h2 M4.9 4.9l1.4 1.4 M17.7 17.7l1.4 1.4 M4.9 19.1l1.4-1.4 M17.7 6.3l1.4-1.4 M16 12a4 4 0 1 1-8 0 4 4 0 0 1 8 0Z",
  moon: "M20 14.5A8 8 0 1 1 9.5 4a6.5 6.5 0 0 0 10.5 10.5Z",
  monitor: "M3 4h18v12H3z M8 20h8 M12 16v4"
};

export function el(tag, className = "", ...children) {
  const element = document.createElement(tag);
  if (className) element.className = className;
  element.append(...children);
  return element;
}

export function icon(name) {
  const element = document.createElementNS(svgNamespace, "svg");
  element.setAttribute("class", "icon");
  element.setAttribute("viewBox", "0 0 24 24");
  element.setAttribute("aria-hidden", "true");
  const path = document.createElementNS(svgNamespace, "path");
  path.setAttribute("d", paths[name] ?? paths.activity);
  element.append(path);
  return element;
}

export function button(label, className = "button") {
  const element = el("button", className, label);
  element.type = "button";
  return element;
}

const formats = new Map();
function numberFormat(decimals) {
  const key = locale() + decimals;
  if (!formats.has(key)) formats.set(key, new Intl.NumberFormat(locale(), { minimumFractionDigits: decimals ?? 0, maximumFractionDigits: decimals ?? 2 }));
  return formats.get(key);
}
// A number with a fixed count of decimals when given ("21,5" for 1).
export const format = (value, decimals) => {
  if (typeof value !== "number") return String(value ?? "—");
  return numberFormat(decimals).format(value);
};
const months = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];
const pad = number => String(number).padStart(2, "0");
// Dates, times and durations as on the original PLC pages: "21.12.2026",
// "21.12.2026 06:30" (English "21 Dec 2026"), "06:30" and "12:05" (minutes and seconds; hours when
// longer). The PLC zero date (1970-01-01, never) reads "—". Other values
// fall back to format().
export const formatAs = (value, kind) => {
  if (kind === "duration") {
    if (typeof value !== "number" || !Number.isFinite(value)) return format(value);
    const seconds = Math.max(0, Math.floor(value / 1000));
    const h = Math.floor(seconds / 3600), m = Math.floor(seconds / 60) % 60, s = seconds % 60;
    return (h ? h + ":" + pad(m) : pad(m)) + ":" + pad(s);
  }
  const text = typeof value === "string" ? value : "";
  if (kind === "time") {
    const match = /^(\d\d):(\d\d)/.exec(text);
    return match ? match[1] + ":" + match[2] : format(value);
  }
  const match = /^(\d{4})-(\d\d)-(\d\d)(?:T(\d\d):(\d\d))?/.exec(text);
  if (!kind || !match) return format(value);
  if (text.startsWith("1970-01-01")) return "—";
  const date = language() === "en" ? Number(match[3]) + " " + months[match[2] - 1] + " " + match[1] : match[3] + "." + match[2] + "." + match[1];
  return kind === "datetime" && match[4] ? date + " " + match[4] + ":" + match[5] : date;
};
export const searchKey = value => value.normalize("NFD").replace(/\p{Diacritic}/gu, "").toLowerCase();
