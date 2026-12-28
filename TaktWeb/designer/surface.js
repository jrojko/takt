// Runs inside the surface iframe: the production Runtime renders the
// Designer's in-memory model. The Runtime reports every rendered node; the
// Designer uses these records to map pointer positions to source nodes.

import { Runtime } from "../runtime/app.js";
import { CatalogProvider } from "../runtime/catalog-provider.js";
import { setLanguage, tr, webLanguage } from "../runtime/i18n.js";
import { currentScheme, setScheme } from "../runtime/theme.js";

let runtime = null;
let provider = null;
let providerKey = null;
const root = document.querySelector("#app");

window.taktSurface = {
  mount({ project, devices, components, design, frame, page, simulation }) {
    runtime?.dispose();
    setLanguage(webLanguage(project.site));
    const key = JSON.stringify(devices.map(device => device.id)) + JSON.stringify(components ?? {});
    if (!provider || key !== providerKey || design) {
      provider = new CatalogProvider(devices, components);
      providerKey = key;
    }
    if (simulation && provider.simulation !== simulation) provider.setSimulation(simulation);
    document.documentElement.classList.toggle("design", design);
    const records = [];
    runtime = new Runtime(root, project, provider, {
      page,
      design,
      frame,
      onNode: (node, element, context) => records.push({ node, element, context })
    });
    if (design) {
      // While editing, one broken node must not hide the rest of the page:
      // it is drawn as an error box the Designer can still select.
      const render = runtime.render.bind(runtime);
      runtime.render = (node, context, scope) => {
        try {
          return render(node, context, scope);
        } catch (error) {
          const element = document.createElement("div");
          element.className = "designer-error";
          element.textContent = (node?.type ?? tr("node")) + ": " + error.message;
          if (context.canvas && typeof node?.x === "number") {
            Object.assign(element.style, { position: "absolute", zIndex: 5, left: (node.x - (context.canvas.originX ?? 0)) / context.canvas.width * 100 + "%", top: (node.y - (context.canvas.originY ?? 0)) / context.canvas.height * 100 + "%", transform: "translate(-50%, -50%)", maxWidth: "40%" });
          }
          runtime.onNode?.(node, element, context);
          return element;
        }
      };
    }
    if (!design && page) history.replaceState(null, "", "#" + page);
    runtime.mount();
    return { records, root };
  },
  setSimulation(mode) {
    provider?.setSimulation(mode);
  },
  read(device, property) {
    try {
      return provider?.read(device, property);
    } catch {
      return undefined;
    }
  },
  // The Designer keeps the page's colour scheme in its own settings.
  setScheme(scheme) {
    setScheme(scheme, false);
  },
  scheme() {
    return currentScheme();
  },
  currentPage() {
    return runtime?.currentPage;
  },
  // The frame of the design surface is as high as the page, so styles take the
  // display height from here. Touch displays draw scroll bars over the page.
  setDisplay({ height, touch }) {
    document.documentElement.style.setProperty("--display-height", height + "px");
    document.documentElement.classList.toggle("touch", touch);
  },
  // Height of the page itself, even when it is lower than the display.
  // `shown` leaves out hidden elements, which the design keeps faintly visible.
  height(shown = false) {
    const main = root.querySelector("main");
    if (!main) return root.scrollHeight;
    document.documentElement.classList.toggle("measure", shown);
    const height = Math.round(main.getBoundingClientRect().bottom + scrollY);
    document.documentElement.classList.remove("measure");
    return height;
  }
};
window.dispatchEvent(new Event("takt-surface-ready"));
