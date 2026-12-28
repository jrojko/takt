// Weather forecast from Open-Meteo (https://open-meteo.com, CC BY 4.0). The
// browser fetches it itself: the service needs no key and allows requests from
// any page; the PLC takes no part. The only data sent is the place, rounded to
// two decimals (about 1 km).

import { el, format } from "./ui.js";
import { svg } from "./symbols.js";
import { locale, tr } from "./i18n.js";

const HOUR = 3600e3;
export const FRESH = HOUR / 2;    // a newer download is not repeated
export const RETRY = 5 * 60e3;    // pause after a failed one
export const USABLE = 24 * HOUR;  // an older forecast is not shown
const TIMEOUT = 15e3;
const HOURLY = ["temperature_2m", "weather_code", "precipitation", "wind_gusts_10m", "is_day"];
const DAILY = ["weather_code", "temperature_2m_max", "temperature_2m_min", "precipitation_sum", "precipitation_probability_max", "wind_gusts_10m_max"];

export function forecastUrl({ latitude, longitude }) {
  return "https://api.open-meteo.com/v1/forecast?" + new URLSearchParams({
    latitude: latitude.toFixed(2), longitude: longitude.toFixed(2), timezone: "auto", forecast_days: "8",
    hourly: HOURLY.join(), daily: DAILY.join()
  });
}

const complete = (table, names) => Array.isArray(table?.time) && table.time.length > 0 &&
  names.every(name => Array.isArray(table[name]) && table[name].length === table.time.length);

// One download for all forecasts of a place, also across page changes and
// reloads. Without the Internet the last one stays in use.
export class ForecastSource {
  constructor({ fetcher = (...args) => fetch(...args), storage = () => globalThis.localStorage, now = Date.now } = {}) {
    Object.assign(this, { fetcher, storage, now });
    this.places = new Map();
  }

  #place(url) {
    if (!this.places.has(url)) {
      const place = { data: null, at: 0, failed: false, tried: -Infinity, pending: null };
      try {
        const stored = JSON.parse(this.storage().getItem("takt-forecast"));
        if (stored?.url === url && stored.at <= this.now() && complete(stored.data?.hourly, HOURLY) && complete(stored.data?.daily, DAILY))
          Object.assign(place, { data: stored.data, at: stored.at });
      } catch { /* no storage: only this page remembers */ }
      this.places.set(url, place);
    }
    return this.places.get(url);
  }

  // { data, at, failed }; data is null when there is no usable forecast.
  read(node) {
    const { data, at, failed } = this.#place(forecastUrl(node));
    return { data: data && this.now() - at < USABLE ? data : null, at, failed };
  }

  update(node) {
    const url = forecastUrl(node), place = this.#place(url);
    if (place.pending) return place.pending;
    if (place.data && this.now() - place.at < FRESH || this.now() - place.tried < RETRY) return Promise.resolve();
    place.tried = this.now();
    place.pending = this.#download(url).then(data => {
      Object.assign(place, { data, at: this.now(), failed: false, tried: -Infinity });
      try {
        this.storage().setItem("takt-forecast", JSON.stringify({ url, at: place.at, data }));
      } catch { /* full or forbidden storage */ }
    }, () => { place.failed = true; }).finally(() => { place.pending = null; });
    return place.pending;
  }

  async #download(url) {
    const abort = new AbortController();
    const timer = setTimeout(() => abort.abort(), TIMEOUT);
    try {
      const response = await this.fetcher(url, { signal: abort.signal, credentials: "omit", referrerPolicy: "no-referrer" });
      if (!response.ok) throw new Error("HTTP " + response.status);
      const data = await response.json();
      if (!complete(data.hourly, HOURLY) || !complete(data.daily, DAILY)) throw new Error(tr("Incomplete forecast"));
      return data;
    } finally {
      clearTimeout(timer);
    }
  }
}

// WMO weather codes: picture and description.
const KINDS = [
  [[0], "clear", "clear"], [[1], "clear", "mostly clear"], [[2], "partly", "partly cloudy"], [[3], "cloud", "overcast"],
  [[45, 48], "fog", "fog"], [[51, 53, 55], "drizzle", "drizzle"], [[56, 57], "sleet", "freezing drizzle"],
  [[61], "rain", "light rain"], [[63], "rain", "rain"], [[65], "rain", "heavy rain"], [[66, 67], "sleet", "freezing rain"],
  [[71], "snow", "light snow"], [[73, 77], "snow", "snow"], [[75], "snow", "heavy snow"],
  [[80, 81], "showers", "showers"], [[82], "showers", "heavy showers"], [[85, 86], "snow", "snow showers"],
  [[95], "storm", "thunderstorm"], [[96, 99], "storm", "thunderstorm with hail"]
];
export function weatherKind(code) {
  const kind = KINDS.find(([codes]) => codes.includes(code));
  return kind ? { picture: kind[1], text: tr(kind[2]) } : { picture: "cloud", text: tr("unknown weather") };
}

const DAYS = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];
const sum = values => values.reduce((total, value) => total + (value ?? 0), 0);

// The nearest hours in steps of three and the days from today. Times are local
// times of the place, compared as text.
export function forecastItems(data, now, days = 7) {
  const local = new Date(now + data.utc_offset_seconds * 1000).toISOString();
  const { hourly, daily } = data, hours = [], list = [];
  const first = hourly.time.findIndex(time => time.slice(0, 13) >= local.slice(0, 13));
  for (let i = first; first >= 0 && hours.length < 8 && i + 3 < hourly.time.length; i += 3) {
    hours.push({
      label: i === first ? tr("now") : hourly.time[i].slice(11, 16), code: hourly.weather_code[i], day: hourly.is_day[i] !== 0,
      temperature: hourly.temperature_2m[i],
      // Precipitation of an hour is the sum of the preceding one.
      rain: sum(hourly.precipitation.slice(i + 1, i + 4)), gusts: Math.max(...hourly.wind_gusts_10m.slice(i, i + 3))
    });
  }
  const today = daily.time.indexOf(local.slice(0, 10));
  for (let i = today; today >= 0 && list.length < days && i < daily.time.length; i++) {
    const date = new Date(daily.time[i] + "T12:00:00Z");
    list.push({
      label: i === today ? tr("today") : tr("{0} {1}/{2}", tr(DAYS[date.getUTCDay()]), date.getUTCDate(), date.getUTCMonth() + 1),
      code: daily.weather_code[i], day: true, temperature: daily.temperature_2m_max[i], low: daily.temperature_2m_min[i],
      rain: daily.precipitation_sum[i], chance: daily.precipitation_probability_max[i], gusts: daily.wind_gusts_10m_max[i]
    });
  }
  return { hours, days: list };
}

// Weather picture, 48 × 40 units.
function drawWeather(picture, day) {
  const graphic = svg("svg", { class: "weather", viewBox: "0 0 48 40", "aria-hidden": "true" });
  const light = (x, y, r) => {
    if (!day) return svg("path", { class: "moon", d: `M${x + r * .35} ${y - r} a${r} ${r} 0 1 0 ${r * .65} ${r * 1.35} a${r * .85} ${r * .85} 0 0 1 ${-r * .65} ${-r * 1.35} z` }, graphic);
    svg("circle", { class: "sun", cx: x, cy: y, r }, graphic);
    for (let i = 0; i < 8; i++) {
      const a = i * Math.PI / 4, at = d => (x + Math.cos(a) * d).toFixed(1) + " " + (y + Math.sin(a) * d).toFixed(1);
      svg("path", { class: "ray", d: `M${at(r + 3)} L${at(r + 6)}` }, graphic);
    }
  };
  const cloud = (y = 0) => svg("path", { class: "cloud", transform: `translate(0 ${y})`, d: "M14 28 a7 7 0 0 1 0 -14 a10 10 0 0 1 19 -2 a8 8 0 0 1 2 16 z" }, graphic);
  if (picture === "clear") return light(24, 20, 9), graphic;
  if (picture === "partly" || picture === "showers") light(34, 12, 6);
  cloud(picture === "cloud" || picture === "partly" ? 5 : 0);
  const drops = (kind, xs) => xs.forEach(x => kind === "flake" ? svg("circle", { class: "flake", cx: x, cy: x % 2 ? 36 : 33, r: 1.9 }, graphic)
    : svg("path", { class: "drop", d: `M${x} 31 l-2 ${kind === "small" ? 3 : 6}` }, graphic));
  if (picture === "fog") for (const y of [32, 36]) svg("path", { class: "mist", d: `M10 ${y} h28` }, graphic);
  if (picture === "drizzle") drops("small", [18, 25, 32]);
  if (picture === "rain" || picture === "showers") drops("large", [17, 25, 33]);
  if (picture === "snow") drops("flake", [16, 21, 26, 31]);
  if (picture === "sleet") { drops("large", [17, 31]); drops("flake", [24]); }
  if (picture === "storm") svg("path", { class: "bolt", d: "M26 24 l-6 8 h5 l-3 7 l9 -10 h-5 l3 -5 z" }, graphic);
  return graphic;
}

const degrees = value => typeof value === "number" ? format(Math.round(value) || 0) + "°" : "—";
function tile(item) {
  const { picture, text } = weatherKind(item.code);
  const rain = format(item.rain ?? undefined, item.rain >= 10 ? 0 : 1) + " mm", gusts = format(Math.round(item.gusts)) + " km/h";
  const element = el("li", "forecast-item", el("span", "forecast-time", item.label), drawWeather(picture, item.day),
    el("span", "forecast-temperature", el("strong", "", degrees(item.temperature)), ...(item.low === undefined ? [] : [" " + degrees(item.low)])),
    el("span", "forecast-rain" + (item.rain >= 0.1 ? " wet" : ""), rain), el("span", "forecast-wind", gusts));
  element.title = tr("{0}\nprecipitation {1}{2}\nwind gusts {3}", text, rain, typeof item.chance === "number" ? tr(", probability {0}%", item.chance) : "", gusts);
  element.setAttribute("aria-label", tr("{0}: {1}, {2}{3}, precipitation {4}, wind gusts {5}", item.label, text, degrees(item.temperature), item.low === undefined ? "" : tr(", low {0}", degrees(item.low)), rain, gusts));
  return element;
}

const shared = new ForecastSource();
export function forecastView(node, scope, source = shared) {
  const element = el("div", "forecast");
  const show = () => {
    const { data, at, failed } = source.read(node);
    const { hours, days } = data ? forecastItems(data, source.now(), node.days) : { hours: [], days: [] };
    if (!days.length) {
      element.replaceChildren(el("p", "muted", failed ? tr("The forecast could not be downloaded; the internet or the Open-Meteo service is not available.") : tr("Loading the forecast…")));
      return;
    }
    const time = new Date(at), old = source.now() - at > 2 * HOUR;
    const note = el("p", "forecast-source" + (old ? " old" : ""), tr("{0}{1}{2} · mm precipitation, km/h wind gusts", old ? tr("The forecast cannot be refreshed, downloaded ") : tr("Open-Meteo.com, downloaded "), time.toLocaleString(locale(), old ? { day: "numeric", month: "numeric", hour: "2-digit", minute: "2-digit" } : { hour: "2-digit", minute: "2-digit" }), old ? " (Open-Meteo.com)" : ""));
    element.replaceChildren(...(node.daysOnly || !hours.length ? [] : [el("ul", "forecast-row", ...hours.map(tile))]),
      el("ul", "forecast-row", ...days.map(tile)), note);
  };
  let disposed = false;
  const update = () => {
    show();
    source.update(node).then(() => { if (!disposed) show(); });
  };
  // A tablet that was asleep updates as soon as it wakes.
  const wake = () => { if (!document.hidden) update(); };
  const timer = setInterval(wake, 60e3);
  document.addEventListener("visibilitychange", wake);
  addEventListener("online", wake);
  scope.push(() => {
    disposed = true;
    clearInterval(timer);
    document.removeEventListener("visibilitychange", wake);
    removeEventListener("online", wake);
  });
  update();
  return element;
}
