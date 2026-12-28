// Floor plan graphics in the style of the hand-written ZALUZIE.HTM page:
// symbols drawn around the centre of a 26 × 26 box (canvas pixels of the
// floor image), filled rectangles for windows and LED strips, a blind as
// slats in the window glass and the front view of a window with a blind.

const ns = "http://www.w3.org/2000/svg";

export function svg(tag, attributes = {}, parent) {
  const element = document.createElementNS(ns, tag);
  for (const [key, value] of Object.entries(attributes)) element.setAttribute(key, String(value));
  parent?.append(element);
  return element;
}

// Symbols that fill their box instead of being drawn around its centre.
export const filled = new Set(["window", "door", "led", "garage", "bench", "stove"]);

// Radius of the outline of a selected symbol, where the default is too small.
const reach = { shower: 19 };

const drawers = {
  bulb(g) {
    for (let k = 0; k < 8; k++) {
      const a = k * Math.PI / 4, c = Math.cos(a), s = Math.sin(a);
      svg("line", { class: "ray", x1: 9 * c, y1: 9 * s, x2: 12 * c, y2: 12 * s }, g);
    }
    svg("circle", { class: "bulb", cx: 0, cy: 0, r: 6.5 }, g);
  },
  // Wall light: base at the wall, light towards the top; place.rotate turns it.
  wall(g) {
    for (let k = 0; k < 5; k++) {
      const a = (-160 + k * 35) * Math.PI / 180, c = Math.cos(a), s = Math.sin(a);
      svg("line", { class: "ray", x1: 8 * c, y1: 4 + 8 * s, x2: 11.5 * c, y2: 4 + 11.5 * s }, g);
    }
    svg("path", { class: "bulb", d: "M-6 4 A6 6 0 0 1 6 4 Z" }, g);
    svg("line", { class: "base", x1: -8, y1: 5, x2: 8, y2: 5 }, g);
  },
  shower(g) {
    for (const [x, y] of [[-10, -10], [10, -10], [-10, 10], [10, 10]]) svg("circle", { class: "bulb", cx: x, cy: y, r: 3.2 }, g);
  },
  // Motion sensor: dot and three arcs towards +x; place.rotate aims it.
  pir(g) {
    svg("circle", { class: "dot", cx: -3, cy: 0, r: 2 }, g);
    const a = Math.PI / 4;
    for (const r of [4, 7, 10]) {
      svg("path", { class: "arc", d: `M${-3 + r * Math.cos(-a)} ${r * Math.sin(-a)} A${r} ${r} 0 0 1 ${-3 + r * Math.cos(a)} ${r * Math.sin(a)}` }, g);
    }
  },
  // Active means unlocked: the open shackle replaces the closed one.
  lock(g) {
    svg("path", { class: "shackle shackle-closed", d: "M-3.5 -1.5 V-4 A3.5 3.5 0 0 1 3.5 -4 V-1.5" }, g);
    svg("path", { class: "shackle shackle-open", d: "M3.5 -1.5 V-5 A3.5 3.5 0 0 0 -3.5 -5 V-4" }, g);
    svg("rect", { class: "body", x: -5.5, y: -1.5, width: 11, height: 8.5, rx: 1.5 }, g);
  },
  ladder(g) {
    svg("line", { class: "part", x1: -6, y1: -10, x2: -6, y2: 10 }, g);
    svg("line", { class: "part", x1: 6, y1: -10, x2: 6, y2: 10 }, g);
    for (const y of [-7, -3.5, 0, 3.5, 7]) svg("line", { class: "part", x1: -6, y1: y, x2: 6, y2: y }, g);
  },
  ladderNarrow(g) {
    for (const x of [-4, 0, 4]) svg("line", { class: "part", x1: x, y1: -9, x2: x, y2: 9 }, g);
    for (const y of [-9, 9]) svg("line", { class: "part", x1: -5, y1: y, x2: 5, y2: y }, g);
  },
  fan(g) {
    const rotor = svg("g", { class: "rotor" }, g);
    for (const a of [0, 90, 180, 270]) svg("ellipse", { class: "blade", cx: 0, cy: -5, rx: 3, ry: 5, transform: `rotate(${a + 20})` }, rotor);
    svg("circle", { class: "blade", cx: 0, cy: 0, r: 2 }, rotor);
  },
  // Circulation pump: ring with an impeller arrow.
  pump(g) {
    svg("circle", { class: "part", cx: 0, cy: 0, r: 9 }, g);
    svg("path", { class: "blade", d: "M-4 -5 L6 0 L-4 5 Z" }, g);
  },
  // Hot water heating: a flame.
  heat(g) {
    svg("path", { class: "blade", d: "M0 -9 C5 -3 6 1 6 3 A6 6 0 0 1 -6 3 C-6 0 -3 -2 -2 -5 C-1 -2 0 -1 1 0 C2 -3 1 -6 0 -9 Z" }, g);
  },
  // Gate: two posts and the leaf with bars.
  gate(g) {
    svg("line", { class: "part", x1: -10, y1: -8, x2: -10, y2: 9 }, g);
    svg("line", { class: "part", x1: 10, y1: -8, x2: 10, y2: 9 }, g);
    svg("rect", { class: "leaf", x: -8, y: -4, width: 16, height: 11, rx: 1 }, g);
    for (const x of [-4, 0, 4]) svg("line", { class: "part", x1: x, y1: -4, x2: x, y2: 7 }, g);
  },
  // Garage door: a frame under a roof with the panels of the door.
  shutter(g) {
    svg("path", { class: "part", d: "M-11 -3 L0 -10 L11 -3" }, g);
    svg("rect", { class: "leaf", x: -8, y: -3, width: 16, height: 12 }, g);
    for (const y of [1, 5]) svg("line", { class: "part", x1: -8, y1: y, x2: 8, y2: y }, g);
  }
};

// Drawings that fill a box w × h, other than one plain rectangle.
const boxDrawers = {
  // Bench from above: boards along its longer side.
  bench(g, { w, h }) {
    const across = Math.min(w, h), count = Math.max(2, Math.round(across / 8)), size = (across - (count - 1)) / count;
    for (let i = 0; i < count; i++) {
      const at = i * (size + 1);
      svg("rect", { class: "board", rx: 1, ...(w >= h ? { x: 0, y: at, width: w, height: size } : { x: at, y: 0, width: size, height: h }) }, g);
    }
  },
  // Sauna stove from above: a case full of stones.
  stove(g, { w, h }) {
    svg("rect", { class: "case", x: 1, y: 1, width: w - 2, height: h - 2, rx: 2 }, g);
    const columns = Math.max(1, Math.floor((w - 5) / 5)), rows = Math.max(1, Math.floor((h - 5) / 5));
    const dx = (w - 5) / columns, dy = (h - 5) / rows, r = Math.min(dx, dy) * 0.42;
    for (let row = 0; row < rows; row++) for (let column = 0; column < columns; column++) {
      svg("circle", { class: "stone", cx: 2.5 + dx * (column + 0.5), cy: 2.5 + dy * (row + 0.5), r }, g);
    }
  }
};

export const symbolNames = [...Object.keys(drawers), ...filled];

// Draw a symbol into the svg element of a box w × h (canvas units).
export function drawSymbol(graphic, name, box) {
  graphic.replaceChildren();
  if (filled.has(name)) {
    graphic.setAttribute("viewBox", `0 0 ${box.w} ${box.h}`);
    graphic.setAttribute("preserveAspectRatio", "none");
    svg("rect", { class: "halo", x: -2.5, y: -2.5, width: box.w + 5, height: box.h + 5, rx: 3 }, graphic);
    if (boxDrawers[name]) {
      boxDrawers[name](svg("g", {}, graphic), box);
      // Room for a finger around a small drawing.
      svg("rect", { class: "hit", x: -7, y: -7, width: box.w + 14, height: box.h + 14 }, graphic);
      return;
    }
    svg("rect", { class: "fill", x: 0, y: 0, width: box.w, height: box.h, rx: name === "led" ? Math.min(box.w, box.h) / 2 : 1 }, graphic);
    return;
  }
  graphic.setAttribute("viewBox", "-13 -13 26 26");
  graphic.setAttribute("preserveAspectRatio", "xMidYMid meet");
  svg("circle", { class: "halo", cx: 0, cy: 0, r: reach[name] ?? 12.5 }, graphic);
  const g = svg("g", {}, graphic);
  (drawers[name] ?? drawers.bulb)(g);
  svg("circle", { class: "hit", cx: 0, cy: 0, r: reach[name] ?? 13 }, graphic);
}

// Slats of a blind in the plan: plain stripes across the window over the
// closed part from the top or left edge, thicker when they are closed
// (tilt 0). They are spread so that a closed blind ends with a slat at both
// edges. Returns the open part of the window, or null when there is none.
export function drawPlanSlats(target, box, position, tilt) {
  target.replaceChildren();
  if (typeof position !== "number") return { x: 0, y: 0, ...box };
  const vertical = box.h >= box.w;
  const closed = 1 - clamp(position) / 100;
  const thick = 1 + 2.2 * (1 - clamp(tilt ?? 100) / 100);
  const total = vertical ? box.h : box.w;
  const length = total * closed;
  const pitch = Math.max(1, total - thick) / Math.max(1, Math.round((total - thick) / 3.5));
  for (let t = 0; t + 0.5 < length; t += pitch) {
    const size = Math.min(thick, length - t);
    if (vertical) svg("rect", { class: "slat", x: 0, y: t, width: box.w, height: size }, target);
    else svg("rect", { class: "slat", x: t, y: 0, width: size, height: box.h }, target);
  }
  if (total - length < 1) return null;
  return vertical ? { x: 0, y: length, w: box.w, h: total - length } : { x: length, y: 0, w: total - length, h: box.h };
}

// Where the arrows of a moving blind go: beside a vertical window, above or
// below a horizontal one, never on the wall at its end. A horizontal window
// reads "left" as above and "right" as below. The base lines of the arrows.
export function blindArrows(box, side) {
  if (box.h >= box.w) {
    const y = box.h / 2;
    return { x: side === "left" ? -14 : box.w + 6, up: y - 2, down: y + 2 };
  }
  const top = side === "top" || side === "left" ? -12 : box.h + 4;
  return { x: box.w / 2 - 5, up: top + 8, down: top };
}

let gradients = 0;

// Clip path of a rectangle; returns the value of the clip-path attribute.
function clip(target, box) {
  const id = "takt-clip-" + ++gradients;
  svg("rect", box, svg("clipPath", { id }, svg("defs", {}, target)));
  return `url(#${id})`;
}

// Plain front views, 120 × 60 units: an opening and the leaf that closes it.
// `position` is 0 closed, 100 open. The leaf is one group, so a change only
// shifts it; it disappears behind the edge of the opening.
function opening(graphic, box) {
  svg("rect", { class: "inside", ...box }, graphic);
  const leaf = svg("g", {}, svg("g", { "clip-path": clip(graphic, box) }, graphic));
  svg("rect", { class: "leaf", ...box }, leaf);
  return leaf;
}

export const coverKinds = {
  // Sectional door of six smooth panels under a straight lintel, goes up.
  garage(graphic) {
    const leaf = opening(graphic, { x: 10, y: 8, width: 100, height: 50 });
    for (let i = 1; i < 6; i++) svg("line", { class: "seam", x1: 10, y1: 8 + i * 50 / 6, x2: 110, y2: 8 + i * 50 / 6 }, leaf);
    svg("path", { class: "wall", d: "M2 58 V2 H118 V58 H110 V8 H10 V58 Z" }, graphic);
    svg("path", { class: "arrow opening", d: "M60 26 l9 12 h-18 z" }, graphic);
    svg("path", { class: "arrow closing", d: "M60 42 l9 -12 h-18 z" }, graphic);
    return position => leaf.setAttribute("transform", `translate(0 ${-50 * position / 100})`);
  },
  // Sliding gate: two fields of horizontal slats in a light frame, goes aside.
  gate(graphic) {
    const leaf = opening(graphic, { x: 9, y: 10, width: 102, height: 46 });
    for (let y = 16; y < 54; y += 4) svg("line", { class: "seam", x1: 9, y1: y, x2: 111, y2: y }, leaf);
    svg("path", { class: "frame", d: "M10 11.5 H110 V54.5 H10 Z M60 11.5 V54.5" }, leaf);
    for (const x of [2, 111]) svg("rect", { class: "wall", x, y: 4, width: 7, height: 54 }, graphic);
    svg("path", { class: "arrow opening", d: "M68 33 l-12 9 v-18 z" }, graphic);
    svg("path", { class: "arrow closing", d: "M52 33 l12 9 v-18 z" }, graphic);
    return position => leaf.setAttribute("transform", `translate(${102 * position / 100} 0)`);
  },
  // Blinds of the whole house as one window.
  blind(graphic) {
    const leaf = opening(graphic, { x: 30, y: 6, width: 60, height: 50 });
    for (let y = 11; y < 56; y += 5) svg("line", { class: "seam", x1: 30, y1: y, x2: 90, y2: y }, leaf);
    svg("rect", { class: "edge", x: 30, y: 6, width: 60, height: 50 }, graphic);
    svg("path", { class: "arrow opening", d: "M60 25 l9 12 h-18 z" }, graphic);
    svg("path", { class: "arrow closing", d: "M60 41 l9 -12 h-18 z" }, graphic);
    return position => leaf.setAttribute("transform", `translate(0 ${-50 * position / 100})`);
  }
};

// Water in a tank or in a narrow well, 60 × 60 units. Returns a function that
// sets the filling in percent.
export function drawTank(graphic, shape) {
  const box = shape === "well" ? { x: 21, y: 2, width: 18, height: 56 } : { x: 8, y: 2, width: 44, height: 56 };
  svg("rect", { class: "inside", ...box, rx: 3 }, graphic);
  const water = svg("g", {}, svg("g", { "clip-path": clip(graphic, { ...box, rx: 3 }) }, graphic));
  svg("rect", { class: "water", ...box }, water);
  svg("rect", { class: "edge", ...box, rx: 3 }, graphic);
  return percent => water.setAttribute("transform", `translate(0 ${box.height * (1 - percent / 100)})`);
}

// Sauna from the front, 120 × 60 units: two benches and the stove. The state
// is set by classes of the owner.
export function drawSauna(graphic) {
  svg("rect", { class: "inside edge", x: 6, y: 2, width: 108, height: 56, rx: 3 }, graphic);
  svg("path", { class: "bench", d: "M12 32 H50 V45 H74" }, graphic);
  svg("rect", { class: "stove", x: 86, y: 36, width: 20, height: 18, rx: 2 }, graphic);
  for (const x of [91, 96, 101]) svg("path", { class: "steam", d: `M${x} 30 q-3 -4 0 -8 t0 -8` }, graphic);
}

// Front view of the window with the blind (box, glass with sky, slats,
// bottom rail), 130 × 170 units.
export function drawFront(graphic, position, tilt) {
  graphic.replaceChildren();
  if (typeof position !== "number") return;
  const X = 15, Y = 12, W = 100, H = 146;
  const id = "takt-sky-" + ++gradients;
  const gradient = svg("linearGradient", { id, x1: 0, y1: 0, x2: 0, y2: 1 }, svg("defs", {}, graphic));
  svg("stop", { offset: 0, class: "sky1" }, gradient);
  svg("stop", { offset: 1, class: "sky2" }, gradient);
  svg("rect", { class: "frame", x: X - 6, y: Y - 8, width: W + 12, height: H + 14, rx: 4 }, graphic);
  svg("rect", { x: X, y: Y, width: W, height: H, fill: `url(#${id})` }, graphic);
  svg("rect", { class: "slat", x: X - 8, y: Y - 10, width: W + 16, height: 8, rx: 2 }, graphic);
  const length = H * (1 - clamp(position) / 100);
  const open = clamp(tilt ?? 100) / 100;
  const pitch = 7, th = 1.5 + 4.8 * (1 - open);
  for (let t = 0; t < length; t += pitch) {
    svg("rect", { class: "slat", x: X, y: Y + t, width: W, height: Math.min(th, length - t), rx: 0.6 }, graphic);
  }
  if (length > 2) {
    svg("rect", { class: "slat", x: X - 1, y: Y + length - 2.5, width: W + 2, height: 3, rx: 1 }, graphic);
    svg("line", { class: "cord", x1: X + 8, y1: Y, x2: X + 8, y2: Y + length }, graphic);
    svg("line", { class: "cord", x1: X + W - 8, y1: Y, x2: X + W - 8, y2: Y + length }, graphic);
  }
}

export function clamp(value) {
  return Math.max(0, Math.min(100, Math.round(Number(value) || 0)));
}
