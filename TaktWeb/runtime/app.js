import { bindWidget, evaluate, initialState, localFile } from "./model.js";
import { createRenderers } from "./renderers.js";
import { SCHEMES, SCHEME_LABELS, currentScheme, setScheme } from "./theme.js";
import { button, el, icon } from "./ui.js";
import { language, setLanguage, tr, webLanguage } from "./i18n.js";

const WAITING_DELAY = 1000;

export class Runtime {
  constructor(root, project, provider, { page, design = false, frame = true, onNode } = {}) {
    setLanguage(webLanguage(project.site));
    this.root = root;
    this.project = project;
    this.provider = provider;
    this.global = initialState(project.site.state);
    this.watchers = new Set();
    this.scope = [];
    this.renderers = createRenderers(this);
    this.initialPage = page;
    this.design = design;
    this.frame = frame; // navigation and top bar around the page; a widget being edited has none
    this.onNode = onNode;
    this.unsubscribe = provider.subscribe(() => this.refresh());
    this.onHash = () => this.openPage(true);
  }

  mount() {
    const { site } = this.project;
    this.root.ownerDocument.documentElement.lang = language();
    // The site's colours apply to the light scheme; the dark one keeps only the accent.
    const documentStyle = this.root.ownerDocument.documentElement.style;
    for (const key of ["accent", "canvas", "ink", "surface", "sidebar"]) {
      if (site.theme[key]) documentStyle.setProperty("--theme-" + key, site.theme[key]);
      else documentStyle.removeProperty("--theme-" + key);
    }
    this.root.classList.toggle("runtime-compact", (site.theme.density ?? "compact") === "compact");
    this.root.classList.toggle("runtime-frameless", !this.frame);
    const brand = el("a", "brand", el("span", "brand-icon", icon("plan")),
      el("span", "", el("strong", "", site.frame.brand), el("small", "", site.frame.caption)));
    brand.href = "#" + site.defaultPage;
    const nav = el("nav", "navigation");
    nav.id = "navigation";
    nav.setAttribute("aria-label", tr("Site navigation"));
    this.navLinks = site.navigation.map(item => {
      const link = el("a", "nav-link", icon(item.icon), item.label);
      link.href = "#" + item.page;
      nav.append(link);
      return [item.page, link];
    });
    this.menu = button("", "menu-button");
    this.menu.append(icon("menu"));
    this.menu.setAttribute("aria-label", tr("Toggle navigation"));
    this.menu.setAttribute("aria-controls", nav.id);
    this.menu.setAttribute("aria-expanded", "false");
    this.menu.addEventListener("click", () => {
      const open = nav.classList.toggle("open");
      this.menu.setAttribute("aria-expanded", String(open));
    });
    this.nav = nav;
    this.scheme = button("", "scheme-button");
    this.scheme.addEventListener("click", () => setScheme(SCHEMES[(SCHEMES.indexOf(currentScheme()) + 1) % SCHEMES.length]));
    this.onScheme = () => this.showScheme();
    window.addEventListener("takt-scheme", this.onScheme);
    this.showScheme();
    const sidebar = !this.frame ? null : el("aside", "sidebar", el("div", "sidebar-top", brand, el("span", "sidebar-tools", this.scheme, this.menu)), nav);
    this.modeLabel = el("span", "", this.provider.live ? this.provider.connection : site.frame.providerBadge);
    if (this.provider.live) this.modeLabel.setAttribute("role", "status");
    this.topbar = el("header", "topbar", el("span", "breadcrumb", site.title),
      el("span", "mode top-mode", el("span", "dot"), this.modeLabel));
    this.content = el("main", "content");
    this.content.id = "content";
    this.result = el("p", "toast");
    this.result.setAttribute("role", "status");
    const skip = el("a", "skip", tr("Skip to content"));
    skip.href = "#content";
    skip.addEventListener("click", event => {
      event.preventDefault();
      this.content.querySelector("h1")?.focus();
    });
    const workspace = el("div", "workspace", this.topbar, this.content, this.result);
    this.root.replaceChildren(...(sidebar ? [skip, sidebar, workspace] : [workspace]));
    if (!this.design) window.addEventListener("hashchange", this.onHash);
    this.openPage(false, this.initialPage);
  }

  // One button cycles light, dark and the system's scheme.
  showScheme() {
    const scheme = currentScheme();
    const label = tr("Color scheme: {0}", tr(SCHEME_LABELS[scheme]));
    this.scheme.replaceChildren(icon({ light: "sun", dark: "moon", system: "monitor" }[scheme]));
    this.scheme.dataset.scheme = scheme;
    this.scheme.setAttribute("aria-label", label);
    this.scheme.title = label;
  }

  dispose() {
    window.removeEventListener("hashchange", this.onHash);
    window.removeEventListener("takt-scheme", this.onScheme);
    this.unsubscribe();
    this.clear(this.scope);
  }

  openPage(focus, requested) {
    const { pages, site } = this.project;
    const key = requested ?? location.hash.slice(1);
    const page = pages.get(key) ?? pages.get(site.defaultPage);
    if (!this.design && location.hash !== "#" + page.id) history.replaceState(null, "", "#" + page.id);
    this.nav.classList.remove("open");
    this.menu.setAttribute("aria-expanded", "false");
    if (this.currentPage === page.id) return;
    this.currentPage = page.id;
    this.clear(this.scope);
    for (const [id, link] of this.navLinks) {
      if (id === page.id) link.setAttribute("aria-current", "page");
      else link.removeAttribute("aria-current");
    }
    const heading = el("h1", "", page.title);
    heading.tabIndex = -1;
    const header = page.header ?? site.theme.header ?? "none";
    this.topbar.hidden = !this.frame || header !== "full";
    const pageTitle = el("header", "page-title page-title-" + header, heading);
    if (header === "full" && page.description) pageTitle.append(el("p", "", page.description));
    this.content.replaceChildren(pageTitle);
    document.title = page.title + " · " + site.title;
    this.result.textContent = "";
    try {
      const context = { global: this.global, local: initialState(page.state), parents: [] };
      this.content.append(this.render(page.body, context, this.scope));
    } catch (error) {
      this.clear(this.scope);
      this.warn(error);
    }
    if (focus) {
      heading.focus({ preventScroll: true });
      window.scrollTo(0, 0);
    }
  }

  warn(error) {
    this.result.className = "toast error";
    this.result.textContent = error.message;
  }

  refresh() {
    if (this.provider.live && this.modeLabel && this.modeLabel.textContent !== this.provider.connection)
      this.modeLabel.textContent = this.provider.connection;
    for (const watcher of [...this.watchers]) {
      if (!this.watchers.has(watcher)) continue;
      try {
        watcher();
      } catch (error) {
        this.warn(error);
      }
    }
  }

  clear(scope) {
    for (const dispose of scope.splice(0)) dispose();
  }

  evaluate(expr, context) {
    return evaluate(expr, context, this.provider);
  }

  watch(expr, context, scope, apply) {
    let previous = Symbol();
    const update = () => {
      const value = this.evaluate(expr, context);
      if (Object.is(value, previous)) return;
      previous = value;
      apply(value);
    };
    update();
    if (expr && typeof expr === "object") {
      this.watchers.add(update);
      scope.push(() => this.watchers.delete(update));
    }
  }

  subtree(target, expr, context, scope, build) {
    const children = [];
    scope.push(() => this.clear(children));
    this.watch(expr, context, scope, value => {
      this.clear(children);
      target.replaceChildren(...build(value, children));
    });
  }

  asset(id) {
    return localFile(this.project.site.assets[id], this.project.base).href;
  }

  setState(context, key, value) {
    if (Object.hasOwn(context.local, key)) context.local[key] = value;
    else if (Object.hasOwn(context.global, key)) context.global[key] = value;
    else throw new Error(tr("Undeclared state {0}", key));
    this.refresh();
  }

  render(node, context, scope) {
    const renderer = this.renderers[node.type];
    if (!renderer) throw new Error(tr("Unsupported node {0}", node.type));
    const element = renderer(node, context, scope);
    // Conditional visibility. The Designer keeps hidden nodes faintly
    // visible so they can still be selected and moved.
    if (node.visible !== undefined) {
      this.watch(node.visible, context, scope, shown => {
        if (this.design) element.classList.toggle("design-hidden", shown !== true);
        else element.hidden = shown !== true;
      });
    }
    this.onNode?.(node, element, context);
    return element;
  }

  widget(name, inputs, context, scope, handlers) {
    if (context.parents.includes(name)) throw new Error(tr("Circular reference to widget {0}", name));
    const node = bindWidget(name, this.project.widgets.get(name), inputs, this.provider);
    // Events raised inside the widget run the caller's handlers in the
    // caller's context, so a library widget never touches page state itself.
    const events = handlers ? { actions: handlers, context } : undefined;
    return this.render(node, { ...context, inputs, events, parents: [...context.parents, name] }, scope);
  }

  async execute(action, context, target, event) {
    if (this.design || target.getAttribute("aria-busy") === "true") return;
    let pending = false;
    let waiting;
    try {
      const ctx = { ...context, event };
      if (action.kind === "emit") {
        const handler = context.events?.actions[action.event];
        if (handler) await this.execute(handler, context.events.context, target, this.evaluate(action.value, ctx));
        return;
      }
      if (action.kind === "select") {
        this.setState(ctx, action.key, this.evaluate(action.value, ctx));
        return;
      }
      // A confirmation is a user-interface safeguard only; the PLC still
      // decides whether it accepts the command.
      if (action.confirm && !window.confirm(action.confirm)) return;
      const { confirm, ...rest } = action;
      const request = { ...rest, device: this.evaluate(action.device, ctx) };
      if (action.kind === "command") {
        request.args = Object.fromEntries(Object.entries(action.args ?? {}).map(([name, value]) => [name, this.evaluate(value, ctx)]));
      } else {
        request.value = this.evaluate(action.value, ctx);
      }
      pending = true;
      target.setAttribute("aria-busy", "true");
      // An accepted command shows on the control itself. The page only reports
      // a refusal, or a reply that is slow enough to make the user wonder.
      this.result.textContent = "";
      waiting = setTimeout(() => {
        if (this.result.textContent) return;
        this.result.className = "toast";
        this.result.textContent = tr("Waiting for the command to be confirmed…");
      }, WAITING_DELAY);
      const result = await this.provider.dispatch(request);
      if (result.outcome !== "accepted") this.warn(new Error(result.message ?? result.outcome));
    } catch (error) {
      this.warn(error);
    } finally {
      clearTimeout(waiting);
      if (this.result.textContent === tr("Waiting for the command to be confirmed…")) this.result.textContent = "";
      if (pending) target.removeAttribute("aria-busy");
    }
  }
}
