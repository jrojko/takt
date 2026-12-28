import { button, el, format, formatAs, icon, searchKey } from "./ui.js";
import { detailVariant } from "./model.js";
import { forecastView } from "./forecast.js";
import { blindArrows, clamp, coverKinds, drawFront, drawPlanSlats, drawSauna, drawSymbol, drawTank, filled, svg } from "./symbols.js";
import { locale, tr } from "./i18n.js";

// Canvas coordinates: the canvas covers originX … originX + width (and the
// same for y); the background image starts at 0, 0.
function frame(canvas) {
  return { x0: canvas.originX ?? 0, y0: canvas.originY ?? 0, w: canvas.width, h: canvas.height };
}

function position(element, node, canvas) {
  const f = frame(canvas);
  element.style.left = ((node.x - f.x0) / f.w * 100) + "%";
  element.style.top = ((node.y - f.y0) / f.h * 100) + "%";
  if (node.w !== undefined) element.style.width = (node.w / f.w * 100) + "%";
  if (node.h !== undefined) element.style.height = (node.h / f.h * 100) + "%";
}

// Text of a value on a plan fills its box: two values stand below each other,
// in a wide box next to each other. The size is in canvas units.
export function readingFit(box, count) {
  const wide = count > 1 && box.w > 3 * box.h;
  const lines = wide ? 1 : count, columns = wide ? count : 1;
  return { wide, size: Math.min(box.h / lines / 1.2, box.w / columns / 4.1) };
}

// Dark or white text, whichever is readable on the colour (#rrggbb).
export function inkOn(color) {
  const [r, g, b] = [1, 3, 5].map(at => parseInt(color.slice(at, at + 2), 16));
  return (r * 299 + g * 587 + b * 114) / 1000 > 140 ? "#1f2937" : "#ffffff";
}

export function createRenderers(runtime) {
  function children(node, ctx, scope) {
    return node.children.map(child => runtime.render(child, ctx, scope));
  }

  function container(node, ctx, scope) {
    return el("div", node.type + (node.layout ? " " + node.layout : ""), ...children(node, ctx, scope));
  }

  function boundText(tag, className, value, ctx, scope, kind) {
    const element = el(tag, className);
    runtime.watch(value, ctx, scope, result => { element.textContent = kind ? formatAs(result, kind) : format(result); });
    return element;
  }

  // Pressed while the state the action selects holds its value. An event of
  // a widget whose caller selects with it counts as that selection.
  // Returns whether the control's component is selected now.
  function selectionControl(element, action, ctx, scope) {
    let value;
    while (action?.kind === "emit") {
      value = runtime.evaluate(action.value, { ...ctx, event: value });
      const handler = ctx.events?.actions[action.event];
      ctx = ctx.events?.context;
      action = handler;
    }
    if (action?.kind !== "select") return () => false;
    value = runtime.evaluate(action.value, { ...ctx, event: value });
    let current = false;
    runtime.watch({ ref: "state", key: action.key }, ctx, scope, selected => {
      current = value === selected;
      element.setAttribute("aria-pressed", String(current));
    });
    return () => current;
  }

  function field(node, ctx, scope) {
    const input = el(node.kind === "select" ? "select" : "input");
    const stringKind = ["time", "date", "datetime-local", "text", "select"].includes(node.kind);
    const action = node.action;
    const contract = action.kind === "write"
      ? runtime.provider.component(runtime.evaluate(action.device, ctx))?.contract?.properties?.[action.property]
      : null;
    if (node.kind === "select") {
      for (const entry of contract?.options ?? []) {
        const option = el("option", "", entry.code);
        option.value = entry.code;
        input.append(option);
      }
    } else {
      input.type = node.kind === "boolean" ? "checkbox" : node.kind;
    }
    if (node.min !== undefined) input.min = node.min;
    if (node.max !== undefined) input.max = node.max;
    if (node.step !== undefined) input.step = node.step;
    else if (node.kind === "number" && contract?.logicalType === "number") input.step = "any";
    input.required = node.kind !== "boolean" && node.kind !== "text";
    const tag = ctx.item?.name ?? ctx.inputs?.name;
    input.setAttribute("aria-label", tag ? node.label + " · " + tag : node.label);
    const wrap = el("label", "field field-" + node.kind);
    const readout = el("output", "readout");
    if (node.showLabel) wrap.append(el("span", "field-label", node.label));
    wrap.append(input);
    if (node.kind === "range") wrap.append(readout);
    if (node.unit) wrap.append(el("span", "field-unit", node.unit));
    // A number shown in other units than the property holds (minutes for a
    // duration in ms): shown = value / scale, written = input · scale.
    const scale = node.kind === "number" ? node.scale ?? 1 : 1;

    let observed;
    function reflect() {
      if (node.kind === "boolean") input.checked = observed;
      else input.value = typeof observed === "number" && scale !== 1 ? String(observed / scale) : observed ?? "";
    }
    runtime.watch(node.value, ctx, scope, value => {
      observed = value;
      if (node.kind === "range") readout.textContent = format(value) + " %";
      if (document.activeElement !== input || node.kind === "boolean" || node.kind === "range") reflect();
    });

    input.addEventListener("blur", () => { if (!input.hasAttribute("aria-busy")) reflect(); });
    input.addEventListener("change", async () => {
      if (!input.reportValidity()) {
        reflect();
        return;
      }
      let value = node.kind === "boolean" ? input.checked : stringKind ? input.value : input.valueAsNumber * scale;
      if (scale !== 1) value = Math.round(value * 1e6) / 1e6;
      if ((contract?.logicalType === "time" || contract?.logicalType === "datetime") && /(?:^|T)\d\d:\d\d$/.test(value)) value += ":00";
      if ((contract?.logicalType === "time" || contract?.logicalType === "datetime") && /\.\d{1,2}$/.test(value))
        value = value.replace(/\.(\d{1,2})$/, (_, digits) => "." + digits.padEnd(3, "0"));
      const request = runtime.execute(node.action, ctx, input, value);
      reflect();
      await request;
      reflect();
    });
    return wrap;
  }

  return {
    column: container,
    row: container,
    grid: container,
    panel(node, ctx, scope) {
      return el("section", "panel", boundText("h2", "", node.title, ctx, scope), ...children(node, ctx, scope));
    },
    text(node, ctx, scope) {
      return boundText(node.style === "muted" ? "p" : "span", node.style || "", node.text, ctx, scope, node.format);
    },
    value(node, ctx, scope) {
      const reading = el("span", "reading");
      const values = node.second === undefined ? [node.value] : [node.value, node.second];
      const texts = [];
      values.forEach((expr, i) => {
        const line = values.length > 1 ? el("span") : reading;
        if (line !== reading) reading.append(line);
        // On a plan the name of the component tells which value it is.
        const name = ctx.box && expr?.ref === "property" ? runtime.provider.component(runtime.evaluate(expr.device, ctx))?.name : null;
        runtime.watch(expr, ctx, scope, value => {
          line.textContent = format(value, node.decimals) + " " + node.unit;
          texts[i] = (name ? name + ": " : "") + line.textContent;
          if (name) reading.title = texts.filter(Boolean).join("\n");
        });
      });
      if (ctx.box && ctx.canvas) {
        const fit = readingFit(ctx.box, values.length);
        reading.classList.toggle("wide", fit.wide);
        reading.style.setProperty("--reading-size", fit.size / ctx.canvas.width * 100 + "cqw");
      }
      const transparency = node.transparency ?? 12;
      reading.style.setProperty("--reading-opacity", String(1 - transparency / 100));
      if (node.background) {
        reading.style.setProperty("--reading", node.background);
        if (transparency < 50) reading.style.color = inkOn(node.background);
      }
      // Without a solid background a glow keeps the digits readable over lines.
      reading.classList.toggle("glow", transparency > 30);
      return reading;
    },
    badge(node, ctx, scope) {
      const badge = el("span", "badge");
      runtime.watch(node.text, ctx, scope, value => { badge.textContent = format(value); });
      runtime.watch(node.tone ?? "neutral", ctx, scope, tone => { badge.dataset.tone = tone ?? "neutral"; });
      return badge;
    },
    indicator(node, ctx, scope) {
      const label = el("span");
      const element = el("span", "indicator", el("span", "dot"), label);
      runtime.watch(node.value, ctx, scope, on => {
        element.classList.toggle("on", Boolean(on));
        label.textContent = on ? node.on : node.off;
      });
      return element;
    },
    stat(node, ctx, scope) {
      const valueElement = el("strong", "stat-number");
      runtime.watch(node.value, ctx, scope, value => { valueElement.textContent = format(value, node.decimals); });
      const unit = el("small", "", node.unit ?? "");
      const element = el("div", "stat", el("span", "stat-icon", icon(node.icon)), el("div", "stat-content",
        el("span", "stat-label", node.label), el("div", "stat-value", valueElement, unit)));
      if (node.total !== undefined) {
        runtime.watch(node.total, ctx, scope, total => { unit.textContent = "z " + format(total); });
      }
      if (node.meter) {
        const meter = el("meter", "meter");
        meter.max = 100;
        meter.setAttribute("aria-label", node.label);
        runtime.watch(node.value, ctx, scope, value => { meter.value = value; });
        element.append(meter);
      }
      return element;
    },
    button(node, ctx, scope) {
      if (node.action.kind === "navigate") {
        const link = el("a", "button primary", node.label, icon("arrow"));
        link.href = "#" + node.action.page;
        return link;
      }
      const element = button(node.label, "button" + (node.style ? " " + node.style : ""));
      if (node.tooltip) element.title = node.tooltip;
      if (node.pressed !== undefined) {
        runtime.watch(node.pressed, ctx, scope, pressed => element.setAttribute("aria-pressed", String(pressed === true)));
      } else {
        selectionControl(element, node.action, ctx, scope);
      }
      element.addEventListener("click", () => runtime.execute(node.action, ctx, element));
      return element;
    },
    link(node) {
      const link = el("a", "quick-link", el("span", "stat-icon", icon(node.icon)),
        el("span", "", el("strong", "", node.label), el("small", "", node.description)), icon("arrow"));
      link.href = "#" + node.page;
      return link;
    },
    image(node) {
      const image = el("img", "plan-thumbnail");
      image.src = runtime.asset(node.asset);
      image.alt = node.alt;
      return image;
    },
    canvas(node, ctx, scope) {
      const plan = el("div", "canvas");
      plan.setAttribute("role", "group");
      plan.setAttribute("aria-label", node.label);
      plan.style.aspectRatio = node.width + " / " + node.height;
      plan.style.setProperty("--canvas-aspect", String(node.width / node.height));
      const image = el("img", "plan-background");
      image.src = runtime.asset(node.asset);
      image.alt = "";
      const f = frame(node);
      if (f.x0 || f.y0 || node.imageWidth !== undefined || node.imageHeight !== undefined) {
        Object.assign(image.style, {
          inset: "auto", left: (-f.x0 / f.w * 100) + "%", top: (-f.y0 / f.h * 100) + "%",
          width: ((node.imageWidth ?? f.w + f.x0) / f.w * 100) + "%", height: ((node.imageHeight ?? f.h + f.y0) / f.h * 100) + "%"
        });
      }
      plan.append(image, ...children(node, { ...ctx, canvas: node }, scope));
      return plan;
    },
    marker(node, ctx, scope) {
      // Without a position the marker fills its placed element (a marker
      // inside a widget placed on the canvas by the widget instance).
      const placed = node.x === undefined;
      const element = button("", "marker marker-" + node.kind + (placed ? " in-place" : ""));
      const reading = el("span", "marker-value");
      element.append(icon(node.kind), reading);
      if (!placed) position(element, node, ctx.canvas);
      runtime.watch(node.value, ctx, scope, value => {
        const status = node.kind === "light" ? (value ? tr("on") : tr("off")) : format(value) + " %";
        element.setAttribute("aria-label", node.label + " · " + status);
        element.title = node.label + " · " + status;
        element.classList.toggle("lit", node.kind === "light" && value);
        if (node.kind === "blind") reading.textContent = status;
      });
      if (node.z !== undefined) element.style.zIndex = String(1 + node.z);
      selectionControl(element, node.action, ctx, scope);
      element.addEventListener("click", () => runtime.execute(node.action, ctx, element));
      return element;
    },
    place(node, ctx, scope) {
      const box = el("div", "place");
      position(box, node, ctx.canvas);
      const transforms = [];
      if ((node.anchor ?? "center") === "center") transforms.push("translate(-50%, -50%)");
      if (node.rotate) transforms.push("rotate(" + node.rotate + "deg)");
      box.style.transform = transforms.join(" ");
      box.style.zIndex = String(1 + (node.z ?? 0));
      // Graphics inside draw in the canvas units of this box.
      const size = { w: node.w ?? 26, h: node.h ?? 26 };
      box.append(runtime.render(node.child, { ...ctx, box: size }, scope));
      return box;
    },
    legend(node) {
      return el("div", "legend", ...node.items.map(item => el("span", "", icon(item.icon), item.label)));
    },
    detail(node, ctx, scope) {
      const target = el("div", "detail");
      runtime.subtree(target, node.selection, ctx, scope, (selected, childScope) => {
        const device = runtime.provider.component(selected);
        const widget = device && detailVariant(node.variants, device);
        if (!widget) return [el("p", "muted", node.empty)];
        return [runtime.widget(widget, { device: device.id, name: device.name }, ctx, childScope)];
      });
      return target;
    },
    coverView(node, ctx, scope) {
      const graphic = svg("svg", { viewBox: "0 0 120 60", "aria-hidden": "true" });
      const move = coverKinds[node.kind](graphic);
      const caption = el("small", "scene-note");
      const element = el("figure", "scene cover-view cover-" + node.kind + " nodata", graphic, el("figcaption", "", node.label ? boundText("span", "strong", node.label, ctx, scope) : "", caption));
      const state = {};
      const update = () => {
        const known = typeof state.position === "number";
        element.classList.toggle("nodata", !known);
        element.classList.toggle("up", state.opening === true);
        element.classList.toggle("down", state.closing === true);
        element.classList.toggle("open", known && state.position > 0);
        if (known) move(clamp(state.position));
        caption.textContent = !known ? tr("no data") : state.note !== undefined && state.note !== null ? format(state.note) : state.opening ? tr("opening") : state.closing ? tr("closing")
          : state.position <= 0 ? tr("closed") : state.position >= 100 ? tr("open") : tr("{0}% open", format(clamp(state.position)));
      };
      for (const key of ["position", "opening", "closing", "note"]) {
        if (node[key] !== undefined) runtime.watch(node[key], ctx, scope, value => { state[key] = value; update(); });
      }
      update();
      return element;
    },
    tank(node, ctx, scope) {
      const graphic = svg("svg", { viewBox: "0 0 60 60", "aria-hidden": "true" });
      const fill = drawTank(graphic, node.shape);
      const reading = el("strong", "tank-value"), note = el("small", "scene-note");
      const element = el("figure", "scene tank nodata", graphic, el("figcaption", "", el("span", "strong", node.label), reading, note));
      runtime.watch(node.value, ctx, scope, value => {
        const known = typeof value === "number";
        const percent = known ? clamp(value / node.max * 100) : 0;
        element.classList.toggle("nodata", !known);
        element.classList.toggle("low", known && node.low !== undefined && value < node.low);
        fill(percent);
        reading.textContent = known ? format(value, node.decimals) + " " + node.unit : "—";
        note.textContent = known ? percent + " %" : tr("no data");
      });
      return element;
    },
    forecast(node, ctx, scope) {
      return forecastView(node, scope);
    },
    saunaView(node, ctx, scope) {
      const graphic = svg("svg", { viewBox: "0 0 120 60", role: "img", "aria-label": "Sauna" });
      drawSauna(graphic);
      const element = el("div", "scene sauna-view", graphic);
      runtime.watch(node.active, ctx, scope, on => {
        element.classList.toggle("on", on === true);
        element.classList.toggle("nodata", typeof on !== "boolean");
      });
      if (node.heating !== undefined) runtime.watch(node.heating, ctx, scope, on => element.classList.toggle("heating", on === true));
      return element;
    },
    blindPreview(node, ctx, scope) {
      if (node.variant === "window") {
        const graphic = svg("svg", { class: "blind-front", viewBox: "0 0 130 170", role: "img", "aria-label": tr("View of a window with a blind") });
        let value, tilt;
        const draw = () => drawFront(graphic, value, tilt);
        runtime.watch(node.value, ctx, scope, next => { value = next; draw(); });
        runtime.watch(node.tilt, ctx, scope, next => { tilt = next; draw(); });
        return el("div", "blind-preview window", graphic);
      }
      const shade = el("div", "shade");
      const assembly = el("div", "blind-glass", shade);
      const opening = el("span");
      const tilt = el("span");
      const preview = el("div", "blind-preview", assembly, el("div", "blind-caption", opening, tilt));
      runtime.watch(node.value, ctx, scope, value => {
        shade.style.height = (100 - value) + "%";
        opening.textContent = tr("Opening {0}%", format(value));
      });
      runtime.watch(node.tilt, ctx, scope, value => {
        shade.style.setProperty("--slat-size", (3 + value / 25) + "px");
        tilt.textContent = tr("Slats {0}%", format(value));
      });
      return preview;
    },
    symbol(node, ctx, scope) {
      const box = ctx.box ?? { w: 26, h: 26 };
      const element = node.action ? button("", "symbol") : el("div", "symbol");
      const graphic = svg("svg", { class: "symbol-graphic", "aria-hidden": "true" });
      element.append(graphic);
      let kind = "", on;
      runtime.watch(node.symbol, ctx, scope, name => {
        element.classList.remove("symbol-" + kind);
        kind = String(name);
        element.classList.add("symbol-" + kind);
        element.classList.toggle("filled", filled.has(kind));
        drawSymbol(graphic, kind, box);
      });
      runtime.watch(node.active, ctx, scope, active => {
        on = active;
        element.classList.toggle("on", active === true);
        element.classList.toggle("nodata", active === undefined || active === null);
      });
      if (node.label !== undefined) runtime.watch(node.label, ctx, scope, label => {
        element.title = format(label);
        element.setAttribute("aria-label", format(label));
      });
      if (node.action) {
        const selected = selectionControl(element, node.action, ctx, scope);
        // The first click selects. A click on the selected symbol switches it,
        // but only when its state is known.
        element.addEventListener("click", () => {
          const change = on === true ? node.turnOff : on === false ? node.turnOn : undefined;
          runtime.execute(selected() && change ? change : node.action, ctx, element);
        });
      }
      return element;
    },
    blindPlan(node, ctx, scope) {
      const box = ctx.box ?? { w: 54, h: 14 };
      const element = node.action ? button("", "blind-plan") : el("div", "blind-plan");
      const graphic = svg("svg", { class: "blind-plan-graphic", viewBox: `0 0 ${box.w} ${box.h}`, preserveAspectRatio: "none", "aria-hidden": "true" });
      svg("rect", { class: "halo", x: -3, y: -3, width: box.w + 6, height: box.h + 6, rx: 3 }, graphic);
      const track = svg("rect", { class: "track" }, graphic);
      const slats = svg("g", {}, graphic);
      const up = svg("path", { class: "arrow arrow-up" }, graphic);
      const down = svg("path", { class: "arrow arrow-down" }, graphic);
      // Room for a finger across the window; along it neighbours are close.
      svg("rect", { class: "hit", ...(box.h >= box.w ? { x: -10, y: -6, width: box.w + 30, height: box.h + 12 } : { x: -6, y: -10, width: box.w + 12, height: box.h + 20 }) }, graphic);
      element.append(graphic);
      const state = {};
      const update = () => {
        // Only the open part of the window has an outline.
        const open = drawPlanSlats(slats, box, state.position, node.tilt === undefined ? 0 : state.tilt);
        track.style.display = open ? "" : "none";
        if (open) {
          const rect = { x: open.x + 0.5, y: open.y + 0.5, width: Math.max(0, open.w - 1), height: Math.max(0, open.h - 1) };
          for (const [key, value] of Object.entries(rect)) track.setAttribute(key, String(value));
        }
        element.classList.toggle("nodata", typeof state.position !== "number");
        element.classList.toggle("up", state.opening === true);
        element.classList.toggle("down", state.closing === true);
        const arrows = blindArrows(box, state.side);
        up.setAttribute("d", `M${arrows.x} ${arrows.up} l5 -8 l5 8 z`);
        down.setAttribute("d", `M${arrows.x} ${arrows.down} l5 8 l5 -8 z`);
        const reading = typeof state.position === "number"
          ? tr("{0}% closed{1}{2}", 100 - clamp(state.position), node.tilt === undefined ? "" : tr(", slats {0}°", Math.round(clamp(state.tilt) * 0.9)), state.note ? ", " + state.note : "")
          : tr("no data");
        const label = state.label ? format(state.label) : "";
        element.title = label ? label + "\n" + reading : reading;
        element.setAttribute("aria-label", label ? label + " · " + reading : reading);
      };
      for (const key of ["position", "tilt", "opening", "closing", "side", "label", "note"]) {
        if (node[key] === undefined) continue;
        runtime.watch(node[key], ctx, scope, value => { state[key] = value; update(); });
      }
      update();
      if (node.action) {
        selectionControl(element, node.action, ctx, scope);
        element.addEventListener("click", () => runtime.execute(node.action, ctx, element));
      }
      return element;
    },
    search(node, ctx, scope) {
      const entry = el("input");
      entry.type = "search";
      entry.placeholder = node.label;
      entry.setAttribute("aria-label", node.label);
      entry.addEventListener("input", () => runtime.setState(ctx, node.state, entry.value));
      runtime.watch({ ref: "state", key: node.state }, ctx, scope, value => {
        if (entry.value !== value) entry.value = value;
      });
      return el("div", "search", icon("search"), entry);
    },
    repeat(node, ctx, scope) {
      const target = el("div", "repeat");
      runtime.subtree(target, node.filter ?? "", ctx, scope, (filter, childScope) => {
        const term = searchKey(filter.trim());
        const items = runtime.provider.query(node.query).filter(item =>
          !term || searchKey(item.name + " " + (item.group ?? "")).includes(term));
        if (node.sortBy) items.sort((a, b) => String(a[node.sortBy] ?? "").localeCompare(String(b[node.sortBy] ?? ""), locale(), { numeric: true }));
        if (!items.length) return [el("p", "muted empty", tr("No items"))];
        const renderItem = item => runtime.render(node.template, { ...ctx, item }, childScope);
        if (!node.groupBy) return items.map(renderItem);
        const groups = Map.groupBy ? Map.groupBy(items, item => item[node.groupBy]) : groupItems(items, node.groupBy);
        return [...groups].map(([label, group]) => el("section", "device-group", el("h3", "", label ?? tr("No group")), ...group.map(renderItem)));
      });
      return target;
    },
    table(node, ctx, scope) {
      // Column widths are shares of the table; a column without one counts as 1.
      const total = node.columns.reduce((sum, { width = 1 }) => sum + width, 0);
      const header = node.columns.map(({ label, width = 1 }) => {
        const cell = el("th", "", label);
        cell.scope = "col";
        cell.style.width = width / total * 100 + "%";
        return cell;
      });
      const rows = runtime.provider.query(node.query).map(item =>
        el("tr", "", ...node.columns.map(({ label, cell }) => {
          const caption = el("span", "cell-caption", label);
          caption.setAttribute("aria-hidden", "true");
          return el("td", "", caption, runtime.render(cell, { ...ctx, item }, scope));
        })));
      const viewport = el("div", "table-viewport",
        el("table", "", el("thead", "", el("tr", "", ...header)), el("tbody", "", ...rows)));
      viewport.tabIndex = 0;
      viewport.setAttribute("role", "region");
      viewport.setAttribute("aria-label", tr("Editable table"));
      return viewport;
    },
    field,
    widget(node, ctx, scope) {
      const inputs = Object.fromEntries(Object.entries(node.inputs).map(([key, value]) => [key, runtime.evaluate(value, ctx)]));
      return runtime.widget(node.widget, inputs, ctx, scope, node.on);
    }
  };
}

function groupItems(items, key) {
  const groups = new Map();
  for (const item of items) {
    const label = item[key];
    if (!groups.has(label)) groups.set(label, []);
    groups.get(label).push(item);
  }
  return groups;
}
