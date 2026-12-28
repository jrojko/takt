// Blinds and lights of the Takt export pilot. No framework and no build step.
// The protocol is the same as in PILOT.JS (format TaktCompiler/docs/export-catalog.md, client rules D-094):
//  - reading the templates TKD<n>.XML / TKDATA.XML, element DATA = Base64 of the segment, first word of the header = change mark;
//  - commands by a POST of the fields rev, cmd, argN, seq to TKCMD.XML and waiting for ack = seq; result = the command was accepted;
//  - the revision field in every reply; if it is missing or differs from TKBIND.JS, the page decodes nothing and sends no commands.
// The export does not report blind movement: the page derives it from changes of position and slats between reads.
(function () {
  'use strict';

  // --- placement in the floor plan (viewBox 560 x 420); keys = device ids in TKBIND.JS --------------------------------------------
  var PLAN = {
    rooms: [
      { name: 'Living room', x: 20, y: 40, w: 290, h: 170 },
      { name: 'Bedroom', x: 310, y: 40, w: 230, h: 170 },
      { name: 'Kitchen', x: 20, y: 210, w: 200, h: 130 },
      { name: 'Hall', x: 220, y: 210, w: 320, h: 130 }
    ],
    garden: { name: 'Garden', x: 0, y: 356, w: 560, h: 64 },
    blinds: {                                  // window glass in the upper wall
      blind_living: { x: 70, y: 34, w: 190, h: 12 },
      blind_bedroom: { x: 355, y: 34, w: 140, h: 12 }
    },
    lights: { living: [165, 130], bedroom: [425, 130], kitchen: [120, 280], hall: [380, 280], garden: [280, 390] }
  };
  var MIN_POLL = 250, RETRY = 2000, MOVE_HOLD = 700;
  var RESULT_TEXT = {
    none: 'the PLC did not process the command', ok: 'accepted', revision: 'rejected: another program revision',
    unknown: 'rejected: unknown command', argument: 'rejected: missing or bad argument',
    range: 'rejected: value out of range', value: 'rejected: value is not a whole number'
  };
  var SIZES = { BOOL: 1, USINT: 1, SINT: 1, BYTE: 1, UINT: 2, INT: 2, WORD: 2, UDINT: 4, DINT: 4, DWORD: 4, REAL: 4, LREAL: 8 };
  var DEMO = new URLSearchParams(location.search).has('demo');

  var $ = function (id) { return document.getElementById(id); };
  var X = window.TaktExport;
  if (!X || X.schema !== 'takt-web' || X.schemaVersion !== 1) {
    banner('The file TKBIND.JS is missing or has an unknown format. Upload the output of takt mosaic-verify of this build to the PLC.');
    setConn(false, 'no bindings');
    return;
  }
  $('rev').textContent = X.revision;
  var pageRevision = parseInt(X.revision, 16) >>> 0;
  var blocked = !DEMO, revisionKnown = false;
  var resultNames = {};
  Object.keys(X.commands ? X.commands.results : {}).forEach(function (k) { resultNames[X.commands.results[k]] = k; });

  // --- devices from the bindings ---------------------------------------------------------------------------------------------------
  function exportedMemberOf(d, name) { return d.members.filter(function (r) { return r.name === name; })[0]; }
  var devices = X.devices.map(function (d) {
    return { id: d.id, name: d.name || d.path, profile: d.profile, members: d.members, state: {}, move: null };
  });
  var byId = {};
  devices.forEach(function (d) { byId[d.id] = d; });

  // --- HTTP: one request at a time ---------------------------------------------------------------------------------------
  var chain = Promise.resolve();
  function serial(job) {
    var run = chain.then(job, job);
    chain = run.then(function () {}, function () {});
    return run;
  }
  function parsePage(text) {
    if (text.indexOf('<PAGE') < 0) throw new Error('login');
    var page = { inputs: {}, data: {} };
    var re = /<(INPUT|DATA)\s+NAME="([^"]*)"\s+VALUE="([^"]*)"/g, m;
    while ((m = re.exec(text)) !== null) (m[1] === 'DATA' ? page.data : page.inputs)[m[2]] = m[3];
    return page;
  }
  function request(file, body) {
    var init = { cache: 'no-store', credentials: 'same-origin', headers: { 'x-tecomat': 'data' } };
    if (body !== undefined) {
      init.method = 'POST';
      init.headers['Content-Type'] = 'application/x-www-form-urlencoded';
      init.body = body;
    }
    return fetch(file, init).then(function (r) {
      if (r.status === 401 || r.status === 403) throw new Error('login');
      if (!r.ok) throw new Error('HTTP ' + r.status);
      return r.text();
    }).then(parsePage);
  }
  // --- revision -------------------------------------------------------------------------------------------------------------
  function checkRevision(page) {
    var raw = page.inputs[X.revisionField];          // a template of another build does not have the field: a mismatch too
    var plc = raw === undefined ? null : parseInt(raw, 10) >>> 0;
    var mismatch = plc !== pageRevision;
    if (revisionKnown && mismatch === blocked) return;
    revisionKnown = true;
    blocked = mismatch;
    $('plan').classList.toggle('stale', mismatch);
    if (mismatch) {
      var hex = plc === null ? 'another build' : 'revision ' + ('0000000' + plc.toString(16)).slice(-8);
      banner('The program in the PLC (' + hex + ') does not match the page (revision ' + X.revision + '). The state is not shown and no commands are ' +
        'sent. Upload the www/ files of the same build as the program to the PLC.');
      segments.forEach(function (s) { s.mark = null; });
    } else {
      banner('');
    }
    render();
  }
  function banner(text) {
    $('banner').textContent = text;
    $('banner').classList.toggle('show', !!text);
  }
  function setConn(ok, text, html) {
    $('dot').className = 'dot ' + (ok ? 'ok' : 'err');
    if (html) $('conn').innerHTML = html; else $('conn').textContent = text;
  }

  // --- segments and decoding ------------------------------------------------------------------------------------------------
  var segments = X.segments.map(function (s) {
    var own = X.templates.filter(function (t) { return t.segments.length === 1 && t.segments[0] === s.name; })[0];
    return { name: s.name, period: s.period, field: s.field, headerSize: s.headerSize, template: own && own.file,
      mark: null, lastRead: -Infinity, properties: [] };
  });
  var combined = X.templates.filter(function (t) { return t.segments.length === segments.length && segments.length > 1; })[0];
  var bySegment = {};
  segments.forEach(function (s) { bySegment[s.name] = s; });
  devices.forEach(function (d) {
    d.members.forEach(function (r) {
      if (r.read && r.segment && bySegment[r.segment]) bySegment[r.segment].properties.push({ device: d, property: r });
    });
  });

  function readProperty(view, base, property) {
    var at = base + property.offset;
    if (at + (SIZES[property.type] || 1) > view.byteLength) return undefined;
    switch (property.type) {
      case 'BOOL': return (view.getUint8(at) >> property.bit & 1) === 1;
      case 'USINT': case 'BYTE': return view.getUint8(at);
      case 'SINT': return view.getInt8(at);
      case 'UINT': case 'WORD': return view.getUint16(at, true);
      case 'INT': return view.getInt16(at, true);
      case 'UDINT': case 'DWORD': return view.getUint32(at, true);
      case 'DINT': return view.getInt32(at, true);
      case 'REAL': return view.getFloat32(at, true);
      case 'LREAL': return view.getFloat64(at, true);
    }
    return undefined;
  }

  // new value of a property; for a blind it derives the direction from a change of position, from a change of slats only when the
  // blind stands still (the slats can turn against the direction of the blind)
  function update(d, name, v) {
    var old = d.state[name];
    if (v === old) return false;
    d.state[name] = v;
    if (d.profile === 'cover' && old !== undefined && (name === 'position' || name === 'tilt')) {
      var now = performance.now(), dir = v > old ? 'up' : 'down';
      if (name === 'position') d.move = { dir: dir, at: now, by: 'position' };
      else if (!d.move || d.move.by === 'tilt' || now - d.move.at >= MOVE_HOLD) d.move = { dir: dir, at: now, by: 'tilt' };
    }
    return true;
  }

  function applyPage(page) {
    checkRevision(page);
    if (blocked) return;
    var changed = false;
    segments.forEach(function (s) {
      var raw = page.data[s.field];
      if (raw === undefined) return;
      s.lastRead = performance.now();
      var bin = atob(raw), bytes = new Uint8Array(bin.length);
      for (var i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i);
      if (bytes.length < s.headerSize) return;              // empty VALUE: the server did not send the block
      var view = new DataView(bytes.buffer), mark = view.getUint16(0, true);
      if (mark === s.mark) return;                          // the same mark: nothing new
      s.mark = mark;
      s.properties.forEach(function (r) {
        var v = readProperty(view, s.headerSize, r.property);
        if (v !== undefined && update(r.device, r.property.name, v)) changed = true;
      });
    });
    if (changed) render();
  }

  function tick() {
    var now = performance.now();
    var list = segments.filter(function (s) { return now - s.lastRead >= Math.max(s.period, MIN_POLL); });
    var files = !list.length ? [] : combined && list.length === segments.length ? [combined.file]
      : list.map(function (s) { return s.template; }).filter(Boolean);
    files.reduce(function (p, file) {
      return p.then(function () { return serial(function () { return request(file); }); }).then(applyPage);
    }, Promise.resolve()).then(function () {
      setConn(!blocked, blocked ? 'another build' : 'connected');
      var later = Math.min.apply(null, segments.map(function (s) { return s.lastRead + Math.max(s.period, MIN_POLL); }));
      setTimeout(tick, Math.max(20, later - performance.now()));
    }, function (e) {
      if (e.message === 'login') setConn(false, '', 'not signed in – <a href="/SYSWWW/LOGIN.HTM">sign in</a>');
      else setConn(false, 'connection error (' + e.message + '), retrying');
      setTimeout(tick, RETRY);
    });
  }

  // --- commands ---------------------------------------------------------------------------------------------------------------
  var commands = X.commands;
  function msg(kind, text) { $('msg').className = 'msg' + (kind ? ' ' + kind : ''); $('msg').textContent = text; }

  // args in the order of the catalog parameters; unused arguments are not sent (the PLC has them as NaN)
  function command(d, name, args, label) {
    var r = exportedMemberOf(d, name);
    if (!r || r.command === null || r.command === undefined) { msg('bad', label + ': the export has no such command'); return; }
    if (DEMO) { demo.apply(d, name, args); msg('ok', label + ': accepted (preview)'); return; }
    if (!commands) return;
    if (blocked) { msg('bad', label + ': not sent, the program revision in the PLC does not match the page'); return; }
    msg('', label + ': sending…');
    serial(function () {
      return window.sendTaktCommand(commands, X.revisionField, pageRevision, request, r.command, args);
    }).then(function (code) {
      var n = resultNames[code] || String(code);
      msg(n === 'ok' ? 'ok' : 'bad', label + ': ' + (RESULT_TEXT[n] || 'result ' + code));
    }, function (e) {
      msg('bad', label + ': ' + (e.message === 'login' ? 'not signed in' : e.message));
    });
  }

  // --- preview without a PLC (?demo): simulation as in the pilot (1 % of position in 50 ms, slats 1 % in 10 ms) -----------------------
  var demo = {
    target: {},
    start: function () {
      devices.forEach(function (d, k) {
        if (d.profile === 'cover') {
          d.state.position = [100, 30][k % 2]; d.state.tilt = [100, 40][k % 2];
          demo.target[d.id] = { position: d.state.position, tilt: d.state.tilt };
        } else {
          d.state.on = k % 3 === 0;
          if (exportedMemberOf(d, 'brightness')) d.state.brightness = 70;
        }
      });
      setInterval(function () {
        var changed = false;
        devices.forEach(function (d) {
          var t = demo.target[d.id];
          if (!t) return;
          ['position', 'tilt'].forEach(function (k) {
            var step = k === 'position' ? 2 : 10, v = d.state[k];
            if (v !== t[k]) { changed = update(d, k, v < t[k] ? Math.min(t[k], v + step) : Math.max(t[k], v - step)) || changed; }
          });
        });
        if (changed) render();
      }, 100);
      setConn(true, 'preview without a PLC');
      render();
    },
    apply: function (d, name, args) {
      var t = demo.target[d.id];
      if (name === 'open') t.position = 100;
      else if (name === 'close') t.position = 0;
      else if (name === 'stop') { t.position = d.state.position; t.tilt = d.state.tilt; }
      else if (name === 'set_position') { t.position = args[0]; if (args.length > 1) t.tilt = args[1]; }
      else if (name === 'tilt') t.tilt = args[0];
      else update(d, name, name === 'on' ? args[0] === 1 : args[0]);
      render();
    }
  };

  // --- drawing the floor plan ----------------------------------------------------------------------------------------------------
  var SVGNS = 'http://www.w3.org/2000/svg';
  function el(tag, attrs, parent, text) {
    var e = document.createElementNS(SVGNS, tag);
    Object.keys(attrs).forEach(function (k) { e.setAttribute(k, attrs[k]); });
    if (text !== undefined) e.textContent = text;
    if (parent) parent.appendChild(e);
    return e;
  }
  var plan = $('plan'), selected = null;
  var G = PLAN.garden;
  el('rect', { 'class': 'garden', x: G.x, y: G.y, width: G.w, height: G.h }, plan);
  el('text', { 'class': 'rname', x: G.x + 10, y: G.y + 18 }, plan, G.name);
  PLAN.rooms.forEach(function (r) {
    el('rect', { 'class': 'room', x: r.x, y: r.y, width: r.w, height: r.h }, plan);
    el('text', { 'class': 'rname', x: r.x + 10, y: r.y + r.h - 10 }, plan, r.name);
  });
  function pick(d) {
    return function (e) { if (e) e.stopPropagation(); selected = d; render(); };
  }
  function clickable(g, d) {
    g.addEventListener('click', pick(d));
    g.addEventListener('keydown', function (e) { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); pick(d)(); } });
  }
  devices.forEach(function (d) {
    var g;
    if (d.profile === 'cover' && PLAN.blinds[d.id]) {
      var b = PLAN.blinds[d.id];
      g = el('g', { 'class': 'blind', tabindex: 0, role: 'button', 'aria-label': d.name }, plan);
      el('title', {}, g, d.name);
      el('rect', { 'class': 'halo', x: b.x - 4, y: b.y - 4, width: b.w + 8, height: b.h + 8, rx: 3 }, g);
      el('rect', { 'class': 'glass', x: b.x, y: b.y, width: b.w, height: b.h }, g);
      d.slats = el('g', {}, g);
      var ax = b.x + b.w + 8, ay = b.y + b.h / 2;
      el('path', { 'class': 'arrow a-up', d: 'M' + ax + ' ' + (ay - 2) + ' l5 -8 l5 8 z' }, g);
      el('path', { 'class': 'arrow a-down', d: 'M' + ax + ' ' + (ay + 2) + ' l5 8 l5 -8 z' }, g);
      d.tag = el('text', { 'class': 'tag', x: b.x, y: b.y - 8 }, g, d.name);
      el('rect', { 'class': 'hit', x: b.x - 6, y: b.y - 22, width: b.w + 30, height: b.h + 36 }, g);
      d.box = b;
    } else if (d.profile === 'light' && PLAN.lights[d.id]) {
      var x = PLAN.lights[d.id][0], y = PLAN.lights[d.id][1];
      g = el('g', { 'class': 'light', tabindex: 0, role: 'button', 'aria-label': d.name }, plan);
      el('title', {}, g, d.name);
      el('circle', { 'class': 'halo', cx: x, cy: y, r: 17 }, g);
      for (var k = 0; k < 8; k++) {
        var a = k * Math.PI / 4, c = Math.cos(a), s = Math.sin(a);
        el('line', { 'class': 'ray', x1: x + 10 * c, y1: y + 10 * s, x2: x + 14 * c, y2: y + 14 * s }, g);
      }
      el('circle', { 'class': 'bulb', cx: x, cy: y, r: 7.5 }, g);
      el('circle', { 'class': 'hit', cx: x, cy: y, r: 16 }, g);
    } else {
      return;                                  // the page does not show a device without a place in the floor plan (PLAN)
    }
    d.g = g;
    clickable(g, d);
  });
  plan.addEventListener('click', function () { selected = null; render(); });

  // slats in the floor plan: the closed part from the left edge, thickness by tilt (closed = denser)
  function drawPlanSlats(d) {
    var b = d.box, p = d.state.position, t = d.state.tilt;
    d.slats.replaceChildren();
    if (p === undefined) return;
    var len = b.w * (1 - clamp(p) / 100), thick = 1 + 2.2 * (1 - clamp(t || 0) / 100);
    for (var x = 0; x + 0.5 < len; x += 3.5) {
      el('rect', { 'class': 'slat', x: b.x + x, y: b.y + 1, width: Math.min(thick, len - x), height: b.h - 2 }, d.slats);
    }
  }
  // front view of a window with a blind (panel)
  function drawFront(d) {
    var f = $('front'), X0 = 15, Y0 = 12, W = 100, H = 146;
    f.replaceChildren();
    var lg = el('linearGradient', { id: 'sky', x1: 0, y1: 0, x2: 0, y2: 1 }, el('defs', {}, f));
    el('stop', { offset: 0, 'stop-color': 'var(--sky1)' }, lg);
    el('stop', { offset: 1, 'stop-color': 'var(--sky2)' }, lg);
    el('rect', { x: X0 - 6, y: Y0 - 8, width: W + 12, height: H + 14, rx: 4, fill: 'var(--line)' }, f);
    el('rect', { x: X0, y: Y0, width: W, height: H, fill: 'url(#sky)' }, f);
    el('rect', { x: X0 - 8, y: Y0 - 10, width: W + 16, height: 8, rx: 2, fill: 'var(--slat)' }, f);
    if (d.state.position === undefined) return;
    var len = H * (1 - clamp(d.state.position) / 100), open = clamp(d.state.tilt || 0) / 100;
    var th = 1.5 + 4.8 * (1 - open);
    for (var t = 0; t < len; t += 7) el('rect', { x: X0, y: Y0 + t, width: W, height: Math.min(th, len - t), fill: 'var(--slat)', rx: .6 }, f);
    if (len > 2) {
      el('rect', { x: X0 - 1, y: Y0 + len - 2.5, width: W + 2, height: 3, rx: 1, fill: 'var(--slat)' }, f);
      el('line', { x1: X0 + 8, y1: Y0, x2: X0 + 8, y2: Y0 + len, stroke: 'var(--slat-light)', 'stroke-width': .8 }, f);
      el('line', { x1: X0 + W - 8, y1: Y0, x2: X0 + W - 8, y2: Y0 + len, stroke: 'var(--slat-light)', 'stroke-width': .8 }, f);
    }
  }
  function clamp(v) { return Math.max(0, Math.min(100, Math.round(v))); }
  function moving(d) { return d.move && performance.now() - d.move.at < MOVE_HOLD ? d.move.dir : null; }
  function known(d) { return !blocked && Object.keys(d.state).length > 0; }

  // --- panel ----------------------------------------------------------------------------------------------------------------
  function slider(input, out, unit, onchange) {
    input.addEventListener('input', function () { out.textContent = input.value + unit; input.dataset.busy = '1'; });
    input.addEventListener('change', function () { delete input.dataset.busy; onchange(Number(input.value)); });
  }
  function showSlider(input, out, value, unit) {
    if (value === undefined) { out.textContent = '–'; return; }
    if (!input.dataset.busy) input.value = String(value);
    if (!input.dataset.busy) out.textContent = value + unit;
  }
  $('b-up').addEventListener('click', function () {
    var d = selected;
    if (moving(d)) command(d, 'stop', [], d.name + ' stop'); else command(d, 'open', [], d.name + ' open');
  });
  $('b-down').addEventListener('click', function () {
    var d = selected;
    if (moving(d)) command(d, 'stop', [], d.name + ' stop'); else command(d, 'close', [], d.name + ' close');
  });
  $('b-stop').addEventListener('click', function () { command(selected, 'stop', [], selected.name + ' stop'); });
  slider($('b-pos'), $('b-pos-v'), ' %', function (v) {
    var d = selected, sp = exportedMemberOf(d, 'set_position');
    var args = sp && sp.parameters.length > 1 ? [v, d.state.tilt || 0] : [v];
    command(d, 'set_position', args, d.name + ' position ' + v + ' %');
  });
  slider($('b-tilt'), $('b-tilt-v'), ' %', function (v) {
    var d = selected, tilt = exportedMemberOf(d, 'tilt');
    if (tilt && tilt.write) command(d, 'tilt', [v], d.name + ' slats ' + v + ' %');     // [Control("tilt")]: the position does not change
    else command(d, 'set_position', [d.state.position || 0, v], d.name + ' slats ' + v + ' %');
  });
  $('l-on').addEventListener('click', function () { command(selected, 'on', [1], selected.name + ' turn on'); });
  $('l-off').addEventListener('click', function () { command(selected, 'on', [0], selected.name + ' turn off'); });
  slider($('l-level'), $('l-level-v'), ' %', function (v) { command(selected, 'brightness', [v], selected.name + ' brightness ' + v + ' %'); });

  function render() {
    devices.forEach(function (d) {
      if (!d.g) return;
      var ok = known(d);
      d.g.classList.toggle('sel', d === selected);
      d.g.classList.toggle('nodata', !ok);
      if (d.profile === 'cover') {
        var dir = moving(d);
        d.g.classList.toggle('up', dir === 'up');
        d.g.classList.toggle('down', dir === 'down');
        drawPlanSlats(d);
      } else {
        d.g.classList.toggle('on', ok && d.state.on === true);
      }
    });
    var d = selected, panel = $('panel');
    panel.className = 'card' + (!d ? '' : d.profile === 'cover' ? ' blind-sel' : ' light-sel');
    document.querySelectorAll('#panel button, #panel input').forEach(function (e) { e.disabled = blocked; });
    if (!d) return;
    var ok = known(d);
    if (d.profile === 'cover') {
      var dir = moving(d), p = d.state.position, t = d.state.tilt;
      $('b-name').textContent = d.name;
      var chip = $('b-state');
      chip.textContent = !ok ? 'no data' : dir === 'up' ? '▲ going up' : dir === 'down' ? '▼ going down'
        : p >= 100 ? 'Open' : p <= 0 ? 'Closed' : 'Partly open';
      chip.className = 'chip ' + (!ok ? '' : dir ? 'move' : p > 0 ? 'open' : 'off');
      $('b-nums').textContent = ok ? 'position ' + p + ' % · slats ' + t + ' %' : ' ';
      $('b-up').title = dir ? 'Stop' : 'Open';
      $('b-down').title = dir ? 'Stop' : 'Close';
      drawFront(d);
      showSlider($('b-pos'), $('b-pos-v'), ok ? p : undefined, ' %');
      showSlider($('b-tilt'), $('b-tilt-v'), ok ? t : undefined, ' %');
      $('b-tilt').parentNode.style.display = exportedMemberOf(d, 'tilt') ? '' : 'none';
    } else {
      var dim = exportedMemberOf(d, 'brightness'), on = d.state.on === true;
      $('l-name').textContent = d.name;
      $('l-state').textContent = !ok ? 'no data' : on ? 'On' : 'Off';
      $('l-state').className = 'chip ' + (!ok ? '' : on ? 'on' : 'off');
      $('l-on').classList.toggle('cur', ok && on);
      $('l-off').classList.toggle('cur', ok && !on);
      $('l-dim').style.display = dim ? '' : 'none';
      if (dim) {
        $('l-level').min = dim.min !== null ? dim.min : 0;
        $('l-level').max = dim.max !== null ? dim.max : 100;
        showSlider($('l-level'), $('l-level-v'), ok ? d.state.brightness : undefined, ' %');
      }
    }
  }
  // movement derived from changing values ends after a while without a change
  setInterval(function () {
    var any = false;
    devices.forEach(function (d) {
      if (!d.move) return;
      any = true;
      if (performance.now() - d.move.at >= MOVE_HOLD) d.move = null;
    });
    if (any) render();
  }, 300);

  render();
  if (DEMO) { blocked = false; demo.start(); } else tick();
}());
