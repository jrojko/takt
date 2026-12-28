import assert from "node:assert/strict";
import test from "node:test";
import { FRESH, ForecastSource, RETRY, USABLE, forecastItems, forecastUrl, weatherKind } from "./forecast.js";

const place = { latitude: 50.0755, longitude: 14.4378 };
const start = Date.parse("2026-12-22T21:20:00Z"); // 22:20 local time

function sample() {
  const hours = [], days = [];
  for (let i = 0; i < 8; i++) {
    const day = new Date(Date.parse("2026-12-22T00:00:00Z") + i * 864e5).toISOString().slice(0, 10);
    days.push(day);
    for (let h = 0; h < 24; h++) hours.push(day + "T" + String(h).padStart(2, "0") + ":00");
  }
  const hourly = value => hours.map((_, i) => value(i)), daily = value => days.map((_, i) => value(i));
  return {
    utc_offset_seconds: 3600,
    hourly: { time: hours, temperature_2m: hourly(i => i), weather_code: hourly(() => 3), precipitation: hourly(i => i === 23 ? 1.5 : i === 22 ? 9 : 0), wind_gusts_10m: hourly(i => i), is_day: hourly(() => 0) },
    daily: { time: days, weather_code: daily(() => 71), temperature_2m_max: daily(i => i), temperature_2m_min: daily(i => -i), precipitation_sum: daily(() => 0), precipitation_probability_max: daily(() => 10), wind_gusts_10m_max: daily(() => 40) }
  };
}

function setup({ stored } = {}) {
  const state = { now: start, calls: 0, online: true, body: sample(), stored };
  const make = () => new ForecastSource({
    now: () => state.now,
    storage: () => ({ getItem: () => state.stored ?? null, setItem: (_, value) => { state.stored = value; } }),
    fetcher: async () => {
      state.calls++;
      if (!state.online) throw new TypeError("offline");
      return { ok: true, json: async () => state.body };
    }
  });
  return { state, make, source: make() };
}

test("the request carries only the rounded place", () => {
  const query = new URL(forecastUrl(place)).searchParams;
  assert.deepEqual([query.get("latitude"), query.get("longitude")], ["50.08", "14.44"]);
});

test("hours start now in local time, days today", () => {
  const { hours, days } = forecastItems(sample(), start);
  assert.deepEqual(hours.map(h => h.label), ["now", "01:00", "04:00", "07:00", "10:00", "13:00", "16:00", "19:00"]);
  assert.equal(hours[0].temperature, 22);
  assert.equal(hours[0].rain, 1.5); // the hour before is over
  assert.equal(hours[0].gusts, 24);
  assert.deepEqual(days.map(d => d.label), ["today", "Wed 23/12", "Thu 24/12", "Fri 25/12", "Sat 26/12", "Sun 27/12", "Mon 28/12"]);
  assert.equal(forecastItems(sample(), start + 864e5, 3).days.length, 3);
  assert.deepEqual(forecastItems(sample(), start + 30 * 864e5), { hours: [], days: [] });
});

test("one download serves all, also after a reload, and is repeated when old", async () => {
  const { state, make, source } = setup();
  await Promise.all([source.update(place), source.update(place)]);
  await source.update(place);
  await make().update(place);
  assert.equal(state.calls, 1);
  state.now += FRESH;
  await source.update(place);
  assert.equal(state.calls, 2);
});

test("without the Internet the last forecast stays, for a day at most", async () => {
  const { state, source } = setup();
  await source.update(place);
  state.online = false;
  state.now += FRESH;
  await source.update(place);
  await source.update(place);
  assert.equal(state.calls, 2); // no retry before the pause
  assert.ok(source.read(place).data);
  assert.equal(source.read(place).failed, true);
  state.now += USABLE;
  assert.equal(source.read(place).data, null);
  state.online = true;
  await source.update(place);
  assert.ok(source.read(place).data);
  assert.equal(source.read(place).failed, false);
  assert.ok(RETRY < FRESH);
});

test("an incomplete answer or a damaged store is not used", async () => {
  const { state, source } = setup({ stored: "{\"url\":" });
  delete state.body.daily.weather_code;
  await source.update(place);
  assert.deepEqual([source.read(place).data, source.read(place).failed], [null, true]);
});

test("every WMO code of the service has a description", () => {
  for (const code of [0, 1, 2, 3, 45, 48, 51, 53, 55, 56, 57, 61, 63, 65, 66, 67, 71, 73, 75, 77, 80, 81, 82, 85, 86, 95, 96, 99])
    assert.notEqual(weatherKind(code).text, "neznámé počasí", String(code));
});
