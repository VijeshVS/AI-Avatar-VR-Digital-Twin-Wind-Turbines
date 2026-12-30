const HEALTH_OK = 0.75;
const HEALTH_WARN = 0.45;
const HISTORY_POINTS = 60;
const POLL_MS = 1000;
const READ_TIMEOUT_MS = 15000;

// A hung proxy/network request must eventually release its in-flight guard.
async function fetchRead(url, options = {}) {
  const controller = new AbortController();
  const timer = setTimeout(() => controller.abort(), READ_TIMEOUT_MS);
  try {
    return await fetch(url, { ...options, signal: controller.signal });
  } finally {
    clearTimeout(timer);
  }
}

const state = {
  data: null,
  scenarios: [],
  catalog: null,
  sites: [],
  fleet: [],
  turbineId: 'T1',
  siteId: '',
  fleetSort: 'risk',
  injections: [],
  injectionFingerprint: null,
  history: new Map(),
  historyScenario: null,
  historyTick: -1,
  events: [],
  eventIds: new Set(),
  eventsStream: null,
  scrubbing: false,
  loading: false,
  fleetLoading: false,
  injectionsLoading: false,
  labSignalsLoading: false,
  applyingPreset: false,
  asking: false,
  answerMode: 'summary',
  activeTab: 'copilot',
  error: null,
  pendingAsk: null,
  askedOnLoad: false,
};

const el = {
  dot: document.getElementById('conn-dot'),
  status: document.getElementById('status'),
  cards: document.getElementById('cards'),
  detailTitle: document.getElementById('detail-hint'),
  detailId: document.getElementById('detail-id'),
  detailSite: document.getElementById('detail-site'),
  detailState: document.getElementById('detail-state'),
  fleetHealth: document.getElementById('fleet-health'),
  fleetTtf: document.getElementById('fleet-ttf'),
  plant: document.getElementById('plant'),
  sensorBanner: document.getElementById('sensor-banner'),
  sensorBannerText: document.getElementById('sensor-banner-text'),
  alerts: document.getElementById('alerts'),
  alertCount: document.getElementById('alert-count'),
  scenarios: document.getElementById('scenarios'),
  play: document.getElementById('play'),
  restart: document.getElementById('restart'),
  speed: document.getElementById('speed'),
  clock: document.getElementById('clock'),
  scrub: document.getElementById('scrub'),
  fleetCount: document.getElementById('fleet-count'),
  fleetRows: document.getElementById('fleet-rows'),
  fleetSite: document.getElementById('fleet-site'),
  fleetSort: document.getElementById('fleet-sort'),
  labTurbine: document.getElementById('lab-turbine'),
  labPresets: document.getElementById('lab-presets'),
  labForm: document.getElementById('lab-form'),
  labType: document.getElementById('lab-type'),
  labSeverity: document.getElementById('lab-severity'),
  labSeverityVal: document.getElementById('lab-severity-val'),
  labOnsetNow: document.getElementById('lab-onset-now'),
  labOnsetH: document.getElementById('lab-onset-h'),
  labProgression: document.getElementById('lab-progression'),
  labDuration: document.getElementById('lab-duration'),
  labSignalWrap: document.getElementById('lab-signal-wrap'),
  labSignal: document.getElementById('lab-signal'),
  labActive: document.getElementById('lab-active'),
  labSignals: document.getElementById('lab-signals'),
  labReset: document.getElementById('lab-reset'),
  labSave: document.getElementById('lab-save'),
  labLoadBtn: document.getElementById('lab-load-btn'),
  labLoadFile: document.getElementById('lab-load-file'),
  presets: document.getElementById('ai-presets'),
  question: document.getElementById('ai-question'),
  mode: document.getElementById('ai-mode'),
  ask: document.getElementById('ai-ask'),
  empty: document.getElementById('ai-empty'),
  answerPanel: document.getElementById('answer-panel'),
  answer: document.getElementById('ai-answer'),
  meta: document.getElementById('ai-meta'),
  diagnosis: document.getElementById('ai-diagnosis'),
  tools: document.getElementById('ai-tools'),
  steps: document.getElementById('ai-steps'),
  disclaimer: document.getElementById('ai-disclaimer'),
  tabs: document.getElementById('tabs'),
  tabPanels: [...document.querySelectorAll('[data-tab-panel]')],
};

const bandClass = (health) => (health >= HEALTH_OK ? 'ok' : health >= HEALTH_WARN ? 'warn' : 'bad');

const STATE_LABELS = {
  healthy: 'Nominal',
  warning: 'Degraded',
  critical: 'Critical',
  failed: 'Failed',
};

const stateLabel = (value) => STATE_LABELS[value] || String(value || '—').toUpperCase();

const pretty = (id) => String(id || '').replaceAll('_', ' ');

const SIGNAL_LABELS = {
  wind_speed_ms: 'wind speed',
  ambient_temp_c: 'ambient temperature',
  rotor_rpm: 'rotor speed',
  active_power_kw: 'active power',
  power_ratio: 'power ratio',
  yaw_deg: 'yaw angle',
  gearbox_temp_c: 'gearbox oil temperature',
  gearbox_temp_rise_c: 'gearbox oil temperature rise',
  gearbox_vibration_mm_s: 'gearbox vibration',
  nacelle_vibration_mm_s: 'nacelle vibration',
  generator_winding_temp_c: 'generator winding temperature',
  converter_faults: 'converter fault count',
  pitch_angle_deg: 'pitch angle',
  pitch_position_error_deg: 'pitch position error',
  blade_pass_hz: 'blade pass frequency',
  rotor_angle_deg: 'rotor azimuth',
  rotor_imbalance_index: 'rotor imbalance index',
  main_bearing_temp: 'main bearing temperature',
  main_bearing_vibration: 'main bearing vibration',
};

// Short labels keep the card subtitle to a single readable line, the way the
// console prints it beside the component name.
const SHORT_LABELS = {
  gearbox_temp_rise_c: 'Oil Temp',
  gearbox_vibration_mm_s: 'Vib RMS',
  nacelle_vibration_mm_s: 'Vib RMS',
  main_bearing_temp: 'Bearing Temp',
  main_bearing_vibration: 'Vib RMS',
  generator_winding_temp_c: 'Stator',
  converter_faults: 'Converter',
  power_ratio: 'Power',
  pitch_position_error_deg: 'Pitch Err',
  pitch_angle_deg: 'Pitch',
  rotor_imbalance_index: 'Imbalance',
  wind_speed_ms: 'Wind',
};

const UNIT_LABELS = { degC: '°C', '0-1': '', count: '' };

const signalLabel = (id) => SIGNAL_LABELS[id] || pretty(id);
const shortSignal = (id) => SHORT_LABELS[id] || signalLabel(id);

function unitLabel(unit) {
  if (!unit) return '';
  const label = unit in UNIT_LABELS ? UNIT_LABELS[unit] : unit;
  if (!label) return '';
  return label === '°C' ? label : ` ${label}`;
}

function scenarioLabel(id) {
  const match = state.scenarios.find((scenario) => scenario.id === id);
  return match ? match.label : id || '—';
}

function siteForTurbine(turbineId) {
  return state.sites.find((site) => (site.turbine_ids || []).includes(turbineId)) || null;
}

function siteName(siteId) {
  const site = state.sites.find((item) => item.id === siteId);
  return site ? site.name : siteId || '—';
}

function selectedSiteName() {
  const site = siteForTurbine(state.turbineId);
  return site ? site.name : '—';
}

function fmt(value) {
  const number = Number(value);
  if (!Number.isFinite(number)) return '—';
  return Math.abs(number) >= 100 ? number.toFixed(0) : number.toFixed(2);
}

function fmt1(value) {
  const number = Number(value);
  if (!Number.isFinite(number)) return '—';
  return Math.abs(number) >= 100 ? number.toFixed(0) : number.toFixed(1);
}

function chip(text, className = 'tool') {
  const span = document.createElement('span');
  span.className = `chip ${className}`;
  span.textContent = text;
  return span;
}

// -- health cards -----------------------------------------------------------

function factorText(factor) {
  if (!factor) return 'all signals within envelope';
  const value = Number(factor.value);
  const sign = factor.signal.endsWith('_rise_c') && value > 0 ? '+' : '';
  return `${shortSignal(factor.signal)} ${sign}${fmt1(value)}${unitLabel(factor.unit)}`;
}

function rulText(prediction, trend) {
  if (prediction && Array.isArray(prediction.ttf_days) && prediction.ttf_days.length === 2) {
    const [lo, hi] = prediction.ttf_days.map(Number);
    return `${fmt1(lo)}–${fmt1(hi)} d`;
  }
  if (trend && trend.band) {
    const band = trend.band;
    if (band === 'stable') return 'stable';
    if (band === 'critical') return 'at threshold';
    if (band === 'unknown') return '—';
    return band;
  }
  return '—';
}

function ttfText(trend) {
  if (trend && trend.hours_to_critical != null) {
    const hours = Number(trend.hours_to_critical);
    return hours <= 0.05 ? 'at threshold' : `${fmt1(hours)} h`;
  }
  if (trend && trend.days_to_critical != null) {
    const days = Number(trend.days_to_critical);
    return days <= 0.05 ? 'at threshold' : `${fmt1(days)} d`;
  }
  if (trend && trend.band === 'critical') return 'at threshold';
  if (trend && trend.band) return trend.band;
  return '—';
}

// The ranking carries both a precise crossing time and the human band. A
// turbine that is fine for years should read ">30 d", not "2309 d".
function fleetTtf(row) {
  const days = row.days_to_critical == null ? null : Number(row.days_to_critical);
  const band = row.ttf_band;
  if (days != null && days > 0 && days <= 60) return `${fmt1(days)} d`;
  if (band === 'critical') return 'at threshold';
  if (band === 'stable') return 'stable';
  if (band && band !== 'unknown') return band;
  if (days != null) return `${fmt1(days)} d`;
  return '—';
}

function cardHtml(component, trend, prediction, focusId) {
  const health = Number(component.health);
  const color = bandClass(health);
  const factor = (component.factors || []).find((item) => item.severity > 0);
  const subtitle = factorText(factor);
  const focused = component.id === focusId;

  return `
    <article class="card ${color}${focused ? ' focused' : ''}" data-id="${component.id}" tabindex="0"
             role="button" aria-label="Focus ${component.label}">
      <header class="card-head">
        <span class="card-name">${component.label}</span>
        <span class="chip ${color}">${stateLabel(component.state)}</span>
      </header>
      <div class="card-sub">${subtitle}</div>
      <div class="card-row">
        <span class="pct ${color}">${Math.round(health * 100)}%</span>
        <span class="rul">RUL <strong>${rulText(prediction, trend)}</strong></span>
      </div>
      <div class="bar"><div class="fill ${color}" style="width:${Math.max(0, Math.min(100, health * 100))}%"></div></div>
      <div class="card-foot">
        <span>60-sample trend</span>
        <span>${focused ? 'Unity Focused' : 'Focus Camera'}</span>
      </div>
      <canvas id="spark-${component.id}" width="520" height="72"></canvas>
    </article>`;
}

function drawSpark(id, prediction) {
  const canvas = document.getElementById(`spark-${id}`);
  if (!canvas) return;

  const ctx = canvas.getContext('2d');
  const width = canvas.width;
  const height = canvas.height;
  const pad = 6;
  const split = prediction && prediction.ttf_days ? width * 0.78 : width;
  ctx.clearRect(0, 0, width, height);

  // Envelope bands, so a flat line still reads against the thresholds.
  ctx.setLineDash([4, 6]);
  ctx.lineWidth = 1;
  for (const [value, color] of [[HEALTH_WARN, 'rgba(180,35,24,0.30)'], [HEALTH_OK, 'rgba(178,106,0,0.24)']]) {
    const y = pad + (1 - value) * (height - pad * 2);
    ctx.strokeStyle = color;
    ctx.beginPath();
    ctx.moveTo(0, y);
    ctx.lineTo(width, y);
    ctx.stroke();
  }
  ctx.setLineDash([]);

  const points = state.history.get(id) || [];
  if (points.length === 0) return;

  const color = points[points.length - 1].health >= HEALTH_OK
    ? '#1e8e5a'
    : points[points.length - 1].health >= HEALTH_WARN ? '#b26a00' : '#b42318';

  ctx.strokeStyle = color;
  ctx.lineWidth = 2.5;
  ctx.lineJoin = 'round';
  ctx.beginPath();

  const firstTime = points[0].time;
  const lastTime = points[points.length - 1].time;
  points.forEach((point, index) => {
    const x = lastTime === firstTime ? split : ((point.time - firstTime) / (lastTime - firstTime)) * split;
    const y = pad + (1 - point.health) * (height - pad * 2);
    if (index === 0) ctx.moveTo(x, y);
    else ctx.lineTo(x, y);
  });
  ctx.stroke();

  // The interval endpoints are the two forecast crossing times. History and
  // forecast have separate horizontal scales; the exact range is on the card.
  if (prediction && prediction.ttf_days && points.length > 0) {
    const last = points[points.length - 1].health;
    const startX = split;
    const startY = pad + (1 - last) * (height - pad * 2);
    const [lo, hi] = prediction.ttf_days.map(Number);
    const earlyX = startX + (width - pad - startX) * (hi > 0 ? lo / hi : 0);
    const lateX = width - pad;
    const endY = pad + (1 - 0.45) * (height - pad * 2);

    ctx.fillStyle = 'rgba(180, 35, 24, 0.10)';
    ctx.beginPath();
    ctx.moveTo(startX, startY);
    ctx.lineTo(earlyX, endY);
    ctx.lineTo(lateX, endY);
    ctx.closePath();
    ctx.fill();

    ctx.setLineDash([5, 6]);
    ctx.strokeStyle = '#b42318';
    ctx.lineWidth = 1.8;
    ctx.beginPath();
    ctx.moveTo(startX, startY);
    ctx.lineTo((earlyX + lateX) / 2, endY);
    ctx.stroke();
    ctx.setLineDash([]);
  }
}

function renderSensorFaults(predictions) {
  if (!el.sensorBanner) return;
  const faults = [];
  for (const [componentId, prediction] of Object.entries(predictions || {})) {
    for (const signal of prediction.sensor_faults || []) {
      faults.push(`${pretty(componentId)} · ${signalLabel(signal)}`);
    }
  }
  const unique = [...new Set(faults)];
  el.sensorBanner.hidden = unique.length === 0;
  if (el.sensorBannerText) {
    // The banner is a summary, not the full list: name the first couple and
    // count the rest so a noisy scenario cannot push the cards off the screen.
    const shown = unique.slice(0, 2);
    const more = unique.length - shown.length;
    const list = `${shown.join(', ')}${more > 0 ? ` and ${more} more` : ''}`;
    el.sensorBannerText.textContent = unique.length
      ? `${list} — suspect signals are excluded from the composite health score.`
      : '';
  }
}

function renderAlerts() {
  if (!el.alerts) return;
  if (el.alertCount) {
    el.alertCount.textContent = state.events.length ? `(${state.events.length})` : '';
  }
  if (!state.events.length) {
    el.alerts.innerHTML = '<span class="hint">No events yet — the predictor is listening.</span>';
    return;
  }
  el.alerts.innerHTML = state.events
    .slice(0, 12)
    .map((event) => {
      const badge = String(event.status || 'event');
      const tone =
        badge === 'failed' || badge === 'critical'
          ? 'bad'
          : badge === 'imminent' || badge === 'warning'
            ? 'warn'
            : 'tool';
      const time = Number(event.asset_time || 0).toFixed(1);
      return `
        <div class="alert-item">
          <div class="alert-head">
            <span class="chip ${tone}">${badge}</span>
            <span class="alert-time">t=${time} h</span>
          </div>
          <div class="alert-body">${event.message || event.type}</div>
        </div>`;
    })
    .join('');
}

function addEvent(event) {
  const id = event.event_id || `${event.type}:${event.asset_time}:${event.message}`;
  if (state.eventIds.has(id)) return;
  state.eventIds.add(id);
  state.events.unshift(event);
  if (state.events.length > 40) state.events.pop();
  renderAlerts();
}

async function loadEventLog() {
  try {
    const response = await fetchRead(
      `/api/events/log?turbine_id=${encodeURIComponent(state.turbineId)}`,
      { cache: 'no-store' },
    );
    if (!response.ok) return;
    const payload = await response.json();
    state.events = [];
    state.eventIds = new Set();
    for (const event of payload.events || []) addEvent(event);
    renderAlerts();
  } catch (_) {
    // The SSE stream still delivers live events when the log is unavailable.
  }
}

function connectEvents() {
  if (typeof EventSource === 'undefined') return;
  if (state.eventsStream) state.eventsStream.close();
  const stream = new EventSource(
    `/api/events?turbine_id=${encodeURIComponent(state.turbineId)}`,
  );
  state.eventsStream = stream;
  stream.onmessage = (message) => {
    try {
      addEvent(JSON.parse(message.data));
    } catch (_) {
      // Ignore malformed frames rather than tearing down the stream.
    }
  };
}

function setSpeed(speed) {
  if (!el.speed) return;
  el.speed.dataset.value = String(speed);
  for (const button of el.speed.querySelectorAll('button[data-speed]')) {
    button.classList.toggle('active', Number(button.dataset.speed) === Number(speed));
  }
}

function renderHealth(payload) {
  const { session, frame, prognosis, predictions } = payload;

  const trends = new Map(((prognosis && prognosis.components) || []).map((item) => [item.component_id, item]));
  const predicted = predictions || {};

  if (state.historyScenario !== frame.scenario || frame.tick < state.historyTick) {
    state.history.clear();
    if (state.historyScenario !== null) loadEventLog();
  }
  const newTick = frame.tick !== state.historyTick || state.historyScenario !== frame.scenario;
  state.historyScenario = frame.scenario;
  state.historyTick = frame.tick;
  for (const component of frame.components) {
    if (!newTick || !predicted[component.id]) continue;
    const history = state.history.get(component.id) || [];
    history.push({ time: frame.asset_time_h, health: Number(predicted[component.id].health) });
    if (history.length > HISTORY_POINTS) history.shift();
    state.history.set(component.id, history);
  }

  el.cards.innerHTML = frame.components
    .map((component) => cardHtml(component, trends.get(component.id), predicted[component.id], session.focus))
    .join('');
  for (const component of frame.components) drawSpark(component.id, predicted[component.id]);

  renderSensorFaults(predicted);

  const worst = frame.components.reduce((a, b) => (a.health <= b.health ? a : b));
  const worstTrend = trends.get(worst.id);
  const plantHealth = prognosis && prognosis.plant_health != null
    ? Number(prognosis.plant_health)
    : Number(worst.health);

  el.detailId.textContent = frame.turbine_id;
  el.detailSite.textContent = selectedSiteName();
  el.detailState.textContent = stateLabel(worst.state);
  el.detailState.className = `chip ${bandClass(worst.health)}`;

  el.fleetHealth.textContent = `${Math.round(plantHealth * 100)}%`;
  el.fleetHealth.className = `metric-value ${bandClass(plantHealth)}`;
  el.fleetTtf.textContent = ttfText(worstTrend);

  const critical = frame.components.filter((component) => component.health < HEALTH_WARN).length;
  const watch = frame.components.filter(
    (component) => component.health >= HEALTH_WARN && component.health < HEALTH_OK,
  ).length;
  el.plant.textContent =
    `worst ${worst.label} ${Math.round(worst.health * 100)}%     ·     ` +
    `${critical} critical     ·     ${watch} watch`;

  const speed = session.playing ? `${session.speed}×` : 'paused';
  el.status.textContent =
    `${frame.turbine_id} · ${selectedSiteName()}  ·  ${scenarioLabel(session.scenario)}  ·  ` +
    `t=${Math.round(session.t)} s  ·  ${speed}`;
  el.status.className = 'status';
  el.dot.className = 'dot ok';
  state.error = null;

  if (el.detailTitle) {
    el.detailTitle.textContent =
      `${scenarioLabel(session.scenario)} · click a card to focus the twin`;
  }

  el.play.dataset.playing = String(Boolean(session.playing));
  el.play.setAttribute('aria-label', session.playing ? 'Pause' : 'Resume');
  setSpeed(session.speed);

  if (el.scenarios && el.scenarios.value !== session.scenario) {
    el.scenarios.value = session.scenario;
  }
  if (document.activeElement !== el.scrub) el.scrub.value = String(Math.min(Math.round(session.t), Number(el.scrub.max)));
  el.clock.textContent = `${Math.round(session.t)} s`;
  if (el.question) el.question.placeholder = `Ask about ${frame.turbine_id} telemetry…`;

  if (frame.turbine_id === el.labTurbine?.value) renderLabSignals(frame);
}

// -- fleet ------------------------------------------------------------------

function renderSiteFilter() {
  if (!el.fleetSite) return;
  const previous = state.siteId;
  el.fleetSite.replaceChildren(new Option('All Sites', ''));
  for (const site of state.sites) {
    el.fleetSite.append(new Option(`${site.name} (${site.turbine_count})`, site.id));
  }
  const known = state.sites.some((site) => site.id === previous);
  el.fleetSite.value = known ? previous : '';
  state.siteId = el.fleetSite.value;
}

function populateTurbineSelect() {
  if (!el.labTurbine) return;
  const previous = el.labTurbine.value || state.turbineId;
  el.labTurbine.replaceChildren();
  for (const site of state.sites) {
    const group = document.createElement('optgroup');
    group.label = site.name;
    for (const turbineId of site.turbine_ids || []) {
      group.append(new Option(turbineId, turbineId));
    }
    if (group.children.length > 0) el.labTurbine.append(group);
  }

  const options = [...el.labTurbine.options].map((option) => option.value);
  if (previous && options.includes(previous)) {
    el.labTurbine.value = previous;
  } else if (options.length > 0) {
    el.labTurbine.value = options[0];
  }
  return el.labTurbine.value;
}

function sortedFleetRows() {
  const rows = [...state.fleet];
  if (state.fleetSort === 'id') {
    rows.sort((a, b) =>
      String(a.turbine_id).localeCompare(String(b.turbine_id), undefined, { numeric: true }),
    );
  } else if (state.fleetSort === 'site') {
    rows.sort(
      (a, b) =>
        String(a.site_name).localeCompare(String(b.site_name)) ||
        Number(a.health) - Number(b.health) ||
        String(a.turbine_id).localeCompare(String(b.turbine_id), undefined, { numeric: true }),
    );
  } else {
    rows.sort((a, b) => Number(a.rank) - Number(b.rank));
  }
  return rows;
}

function renderFleet(meta) {
  if (!el.fleetRows) return;
  const rows = sortedFleetRows();
  if (el.fleetCount) {
    el.fleetCount.textContent = `${rows.length} Turbines`;
  }

  if (rows.length === 0) {
    el.fleetRows.innerHTML = '<div class="hint pad">No turbines for this filter.</div>';
    return;
  }

  el.fleetRows.innerHTML = rows
    .map((row) => {
      const health = Number(row.health);
      const color = bandClass(health);
      const worst = row.worst_component;
      const worstLabel = worst ? worst.label : '—';
      const ttf = fleetTtf(row);
      const events = Number(row.event_count || 0);
      const selected = row.turbine_id === state.turbineId;
      return `
        <button type="button" class="fleet-row${selected ? ' selected' : ''}"
                data-turbine-id="${row.turbine_id}" aria-pressed="${selected}"
                aria-label="Select ${row.turbine_id}">
          <span class="fleet-row-top">
            <span class="fleet-id">${row.turbine_id}</span>
            <span class="chip ${color}">${stateLabel(row.health_state)}</span>
            <span class="fleet-health ${color}">${Math.round(health * 100)}%</span>
          </span>
          <span class="fleet-row-sub">
            <span class="fleet-worst">${worstLabel}</span>
            <span class="fleet-meta">TTF ${ttf} · ${events} ev</span>
          </span>
        </button>`;
    })
    .join('');
}

async function loadFleet() {
  if (state.fleetLoading) return;
  state.fleetLoading = true;
  const siteId = state.siteId;
  try {
    const params = new URLSearchParams();
    if (state.siteId) params.set('site', state.siteId);
    const query = params.toString();
    const response = await fetchRead(`/api/fleet/risk${query ? `?${query}` : ''}`, {
      cache: 'no-store',
    });
    if (!response.ok) return;
    const payload = await response.json();
    if (siteId !== state.siteId) return;
    state.fleet = payload.turbines || [];
    renderFleet(payload);
  } catch (_) {
    // Detail polling keeps working when the fleet table is momentarily offline.
  } finally {
    state.fleetLoading = false;
  }
}

async function loadSites() {
  try {
    const response = await fetchRead('/api/sites', { cache: 'no-store' });
    if (!response.ok) return;
    const payload = await response.json();
    state.sites = payload.sites || [];
    renderSiteFilter();
    populateTurbineSelect();
  } catch (_) {
    // The legacy /api/state path still works without fleet metadata.
  }
}

function setTurbine(turbineId, { reload = true } = {}) {
  const target = turbineId || state.turbineId;
  if (!target) return;
  const changed = target !== state.turbineId;
  state.turbineId = target;

  if (!changed) {
    renderFleet();
    return;
  }

  state.data = null;
  state.history.clear();
  state.historyScenario = null;
  state.historyTick = -1;
  state.events = [];
  state.eventIds = new Set();
  renderAlerts();
  renderFleet();
  connectEvents();
  loadEventLog();
  if (reload) load();
}

// -- scenario lab -----------------------------------------------------------

const LAB_SIGNAL_IDS = [
  'wind_speed_ms',
  'ambient_temp_c',
  'gearbox_temp_c',
  'gearbox_vibration_mm_s',
  'generator_winding_temp_c',
  'main_bearing_temp',
  'main_bearing_vibration',
  'pitch_angle_deg',
  'pitch_position_error_deg',
  'active_power_kw',
];

function renderLabSignals(frame) {
  if (!el.labSignals || !frame || !Array.isArray(frame.signals)) return;
  const byId = new Map(frame.signals.map((s) => [s.id, s]));
  el.labSignals.replaceChildren();
  for (const id of LAB_SIGNAL_IDS) {
    const sig = byId.get(id);
    if (!sig) continue;
    const item = document.createElement('span');
    item.className = 'lab-sig-pill';
    item.textContent = `${signalLabel(id)}: ${fmt(sig.measured)} ${sig.unit}`;
    el.labSignals.append(item);
  }
}

async function loadLabSignals() {
  const turbineId = el.labTurbine?.value;
  if (!turbineId || turbineId === state.turbineId || state.labSignalsLoading) return;
  state.labSignalsLoading = true;
  try {
    const response = await fetchRead(`/api/turbines/${encodeURIComponent(turbineId)}/state`, { cache: 'no-store' });
    if (!response.ok) return;
    const payload = await response.json();
    if (turbineId === el.labTurbine.value) renderLabSignals(payload.frame);
  } catch (_) {
    // Keep the last readings until the target turbine is available again.
  } finally {
    state.labSignalsLoading = false;
  }
}

function catalogEntryById(typeId) {
  if (!state.catalog || !Array.isArray(state.catalog.entries)) return null;
  return state.catalog.entries.find((entry) => entry.id === typeId) || null;
}

function syncLabDefaults() {
  const entry = catalogEntryById(el.labType.value);
  if (!entry) return;
  const prog = entry.default_progression || {};
  if (prog.kind) el.labProgression.value = prog.kind;
  if (prog.duration_h !== undefined) el.labDuration.value = String(prog.duration_h);

  const isSensor = entry.category === 'sensor';
  el.labSignalWrap.hidden = !isSensor;
  if (isSensor && entry.default_params && entry.default_params.signal) {
    el.labSignal.value = entry.default_params.signal;
  }
}

function renderActiveInjections() {
  if (!el.labActive) return;
  el.labActive.replaceChildren();
  if (!state.injections.length) {
    const empty = document.createElement('span');
    empty.className = 'hint';
    empty.textContent = 'No active injections — nominal physics running.';
    el.labActive.append(empty);
    return;
  }

  for (const inj of state.injections) {
    const entry = catalogEntryById(inj.type);
    const label = entry ? entry.label : inj.type;
    const prog = inj.progression || {};
    const paramNote = inj.params && inj.params.signal ? ` · ${inj.params.signal}` : '';

    const row = document.createElement('div');
    row.className = 'lab-active-item';

    const info = document.createElement('span');
    info.className = 'lab-active-info';
    info.textContent =
      `${label}${paramNote} · sev ${Number(inj.severity).toFixed(2)} · ` +
      `onset ${Number(inj.onset_asset_h).toFixed(1)} h · ` +
      `${prog.kind || 'ramp'} (${prog.duration_h ?? 0} h)`;

    const removeBtn = document.createElement('button');
    removeBtn.type = 'button';
    removeBtn.className = 'lab-remove';
    removeBtn.dataset.removeId = inj.id;
    removeBtn.textContent = 'Remove';

    row.append(info, removeBtn);
    el.labActive.append(row);
  }
}

async function loadInjections() {
  if (state.injectionsLoading) return;
  state.injectionsLoading = true;
  const turbineId = el.labTurbine?.value;
  if (!turbineId) {
    state.injectionsLoading = false;
    return;
  }
  try {
    const response = await fetchRead(
      `/api/inject?turbine_id=${encodeURIComponent(turbineId)}`,
      { cache: 'no-store' },
    );
    if (!response.ok) return;
    const payload = await response.json();
    if (turbineId !== el.labTurbine.value) return;
    const injections = payload.injections || [];
    const fingerprint = JSON.stringify(injections);
    const changed = fingerprint !== state.injectionFingerprint;
    if (turbineId === state.turbineId && state.injectionFingerprint !== null && fingerprint !== state.injectionFingerprint) {
      state.history.clear();
      state.historyTick = -1;
      loadEventLog();
    }
    state.injectionFingerprint = fingerprint;
    state.injections = injections;
    if (changed) renderActiveInjections();
  } catch (_) {
    // Keep last known injection list when polling offline.
  } finally {
    state.injectionsLoading = false;
  }
}

async function loadCatalog() {
  try {
    const response = await fetchRead('/api/inject/catalog', { cache: 'no-store' });
    if (!response.ok) return;
    const catalog = await response.json();
    state.catalog = catalog;

    el.labType.replaceChildren();
    for (const cat of catalog.categories || []) {
      const group = document.createElement('optgroup');
      group.label = cat.label;
      for (const entry of (catalog.entries || []).filter((item) => item.category === cat.id)) {
        const option = document.createElement('option');
        option.value = entry.id;
        option.textContent = entry.label;
        group.append(option);
      }
      if (group.children.length > 0) el.labType.append(group);
    }

    el.labSignal.replaceChildren();
    for (const signalId of catalog.signals || []) {
      const option = document.createElement('option');
      option.value = signalId;
      option.textContent = `${signalLabel(signalId)} (${signalId})`;
      el.labSignal.append(option);
    }

    el.labPresets.replaceChildren();
    for (const preset of catalog.presets || []) {
      const button = document.createElement('button');
      button.type = 'button';
      button.dataset.presetId = preset.id;
      button.title = preset.description || '';
      button.textContent = preset.label;
      el.labPresets.append(button);
    }

    syncLabDefaults();
  } catch (_) {
    el.labType.innerHTML = '<option value="">catalog unavailable</option>';
  }
}

async function applyPreset(presetId) {
  if (!state.catalog || state.applyingPreset) return;
  const preset = (state.catalog.presets || []).find((item) => item.id === presetId);
  if (!preset) return;

  state.applyingPreset = true;
  const turbineId = el.labTurbine?.value;
  if (!turbineId) {
    state.applyingPreset = false;
    return;
  }
  // Stop the poll loop during the multi-request mutation and do not proceed
  // after a failed reset/injection. This keeps both clients on one scenario.
  const post = async (url, payload) => {
    const response = await fetch(url, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(payload),
    });
    if (!response.ok) throw new Error(`HTTP ${response.status} (${url})`);
    return response.json();
  };
  try {
    await post('/api/inject/reset', {
      turbine_id: turbineId,
      reset_t: Boolean(preset.reset_t),
    });
    await post('/api/session', {
      scenario: preset.scenario || 'nominal',
      reset_t: Boolean(preset.reset_t),
      playing: false,
      speed: preset.speed || 1.0,
    });
    for (const inj of preset.injections || []) {
      await post('/api/inject', { ...inj, turbine_id: turbineId });
    }
    await post('/api/session', {
      playing: preset.playing !== undefined ? Boolean(preset.playing) : true,
    });
    state.history.clear();
    await loadEventLog();
    await loadInjections();
    await load();
  } catch (error) {
    renderOffline(String(error));
  } finally {
    state.applyingPreset = false;
  }
}

// -- copilot ----------------------------------------------------------------

function setAsking(busy) {
  state.asking = busy;
  el.ask.disabled = busy;
  el.ask.textContent = busy ? 'Asking…' : 'Ask';
  for (const button of el.presets.querySelectorAll('button')) button.disabled = busy;
}

function setAnswerMode(mode) {
  state.answerMode = mode;
  if (!el.mode) return;
  el.mode.dataset.value = mode;
  for (const button of el.mode.querySelectorAll('button[data-mode]')) {
    button.classList.toggle('active', button.dataset.mode === mode);
  }
}

function renderDiagnosis(diagnosis) {
  const hasDiagnosis = diagnosis && diagnosis.component_id;
  el.diagnosis.hidden = !hasDiagnosis;
  el.diagnosis.replaceChildren();
  if (!hasDiagnosis) return;

  el.diagnosis.append(
    chip(`${diagnosis.label} · ${diagnosis.health_pct}% · ${stateLabel(diagnosis.state)}`, bandClass(diagnosis.health)),
  );
  if (diagnosis.band && diagnosis.band !== 'unknown') {
    el.diagnosis.append(
      chip(
        diagnosis.band === 'critical' ? 'at critical threshold' : `${diagnosis.band} to critical`,
        'tool',
      ),
    );
  }
  if (diagnosis.top_factor) {
    const factor = diagnosis.top_factor;
    el.diagnosis.append(
      chip(`${signalLabel(factor.signal)} ${fmt(factor.value)} ${factor.unit}`, 'tool'),
    );
  }
}

function renderFaultDiagnosis(assessment) {
  if (!assessment) return;
  el.diagnosis.hidden = false;

  const section = document.createElement('section');
  section.className = 'fault-diagnosis';
  const heading = document.createElement('h4');
  heading.textContent = 'Fault diagnosis';
  section.append(heading);

  const findings = assessment.findings || [];
  if (!findings.length) {
    const empty = document.createElement('p');
    empty.textContent = 'No fault pattern matches the current usable readings.';
    section.append(empty);
  }
  for (const finding of findings) {
    const card = document.createElement('div');
    card.className = 'fault-finding';
    const title = document.createElement('strong');
    title.textContent = `${finding.component} · ${finding.title}`;
    const list = document.createElement('ul');
    for (const evidence of finding.evidence) {
      const item = document.createElement('li');
      item.textContent = `${signalLabel(evidence.signal)}: ${fmt(evidence.value)} ${evidence.unit} (warning ${fmt(evidence.warning)} ${evidence.unit})`;
      list.append(item);
    }
    card.append(title, list);
    section.append(card);
  }
  if (assessment.suspect_sensors?.length) {
    const sensors = document.createElement('p');
    sensors.textContent = `Suspect readings excluded: ${assessment.suspect_sensors.map(signalLabel).join(', ')}.`;
    section.append(sensors);
  }
  if (findings.length) {
    const note = document.createElement('p');
    note.textContent = 'Possible causes based on the current readings. Further inspection is needed to confirm them.';
    section.append(note);
  }
  el.diagnosis.append(section);
}

function renderTools(tools) {
  const hasTools = Array.isArray(tools) && tools.length > 0;
  el.tools.hidden = !hasTools;
  el.tools.replaceChildren();
  if (!hasTools) return;

  const label = document.createElement('span');
  label.className = 'tools-label';
  label.textContent = 'Required tools';
  el.tools.append(label, ...tools.map((tool) => chip(tool, 'tool')));
}

function renderSteps(procedure) {
  const hasSteps = procedure && Array.isArray(procedure.steps) && procedure.steps.length > 0;
  el.steps.hidden = !hasSteps;
  el.steps.replaceChildren();
  if (!hasSteps) return;

  const list = document.createElement('ol');
  list.className = 'step-list';

  for (const step of procedure.steps) {
    const item = document.createElement('li');
    item.className = step.safety ? 'step safety' : 'step';

    const head = document.createElement('div');
    head.className = 'step-head';

    const action = document.createElement('span');
    action.className = 'step-action';
    action.textContent = step.action;
    head.append(action);

    if (step.safety) head.append(chip('safety', 'bad'));
    if (step.tool) head.append(chip(step.tool, 'tool'));

    const why = document.createElement('p');
    why.className = 'step-why';
    why.textContent = step.why;

    item.append(head, why);
    list.append(item);
  }

  el.steps.append(list);
}

function renderAssistant(payload) {
  el.empty.hidden = true;
  el.answerPanel.hidden = false;
  el.answer.hidden = false;
  el.answer.classList.remove('bad');
  el.answer.textContent = payload.answer;

  el.meta.hidden = false;
  el.meta.replaceChildren();

  const row = document.createElement('div');
  row.className = 'grounded-row';

  const badge = document.createElement('span');
  badge.className = 'grounded-badge';
  const dot = document.createElement('span');
  dot.className = 'grounded-dot';
  badge.append(dot, document.createTextNode('Grounded · /api/state'));

  const mode = document.createElement('span');
  mode.className = 'grounded-mode';
  mode.textContent = `MODE: ${payload.mode === 'procedure' ? 'REPAIR PLAN' : 'ANSWER'}`;

  row.append(badge, mode);

  const context = document.createElement('div');
  context.className = 'grounded-context';
  context.textContent =
    `${payload.turbine_id} · ${scenarioLabel(payload.scenario)} · t=${Number(payload.t).toFixed(1)} s` +
    (payload.worst ? ` · worst ${payload.worst.label}` : '') +
    ` · ${payload.source === 'llm' ? 'LLM' : 'rules'}`;

  el.meta.append(row, context);

  if (payload.mode === 'procedure' && payload.procedure) {
    renderDiagnosis(payload.diagnosis);
    renderTools(payload.procedure.tools);
    renderSteps(payload.procedure);
    el.disclaimer.hidden = false;
    el.disclaimer.textContent = payload.disclaimer || '';
  } else {
    // Summary answers still carry the worst component, so the panel shows the
    // same diagnosis chip the repair plan would.
    el.diagnosis.replaceChildren();
    el.diagnosis.hidden = !payload.worst;
    if (payload.worst) {
      const health = Number(payload.worst.health);
      el.diagnosis.append(
        chip(
          `${payload.worst.label} · ${Math.round(health * 100)}% · ${stateLabel(payload.worst.state)}`,
          bandClass(health),
        ),
      );
    }
    el.tools.hidden = true;
    el.steps.hidden = true;
    el.disclaimer.hidden = true;
  }

  renderFaultDiagnosis(payload.fault_diagnosis);

  applyActions(payload.actions);
}

async function applyActions(actions) {
  for (const action of actions || []) {
    if (action.type === 'focus_component') await command({ focus: action.component_id });
    else if (action.type === 'set_scenario') await command({ scenario: action.scenario, reset_t: true });
    else if (action.type === 'set_time') await command({ t: action.seconds });
  }
}

async function ask(mode) {
  if (state.asking) return;

  const question = el.question.value.trim() || 'What is wrong with the turbine?';
  const answerMode = mode || state.answerMode;

  setAsking(true);
  el.empty.hidden = true;
  el.answerPanel.hidden = false;
  el.meta.hidden = true;
  el.answer.hidden = false;
  el.answer.classList.remove('bad');
  el.answer.textContent = 'Thinking…';
  el.diagnosis.hidden = true;
  el.tools.hidden = true;
  el.steps.hidden = true;
  el.disclaimer.hidden = true;

  try {
    const response = await fetch('/api/assistant', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ question, mode: answerMode, turbine_id: state.turbineId }),
    });
    if (!response.ok) throw new Error(`HTTP ${response.status}`);
    renderAssistant(await response.json());
  } catch (error) {
    el.answerPanel.hidden = false;
    el.answer.textContent =
      `Copilot unavailable: ${error}. The clock and health cards keep working.`;
    el.answer.classList.add('bad');
  } finally {
    setAsking(false);
  }
}

function maybeAskOnLoad() {
  if (!state.pendingAsk || state.askedOnLoad) return;
  state.askedOnLoad = true;
  el.question.value = state.pendingAsk.question;
  setAnswerMode(state.pendingAsk.mode);
  ask(state.pendingAsk.mode);
}

// -- tabs -------------------------------------------------------------------

function activateTab(name) {
  state.activeTab = name;
  if (el.tabs) {
    for (const button of el.tabs.querySelectorAll('button[data-tab]')) {
      const active = button.dataset.tab === name;
      button.classList.toggle('active', active);
      button.setAttribute('aria-selected', String(active));
    }
  }
  for (const panel of el.tabPanels) {
    panel.hidden = panel.dataset.tabPanel !== name;
  }
}

// -- polling and commands ---------------------------------------------------

function renderOffline(message) {
  state.error = message;
  el.status.textContent = 'service unreachable — retrying';
  el.status.className = 'status bad';
  el.dot.className = 'dot bad';
}

async function load() {
  if (state.loading) return;
  state.loading = true;
  const turbineId = state.turbineId;
  try {
    const response = await fetchRead(
      `/api/turbines/${encodeURIComponent(turbineId)}/state`,
      { cache: 'no-store' },
    );
    if (!response.ok) throw new Error(`HTTP ${response.status}`);
    const payload = await response.json();
    if (turbineId !== state.turbineId) return;
    state.data = payload;
    renderHealth(payload);
    maybeAskOnLoad();
  } catch (error) {
    renderOffline(String(error));
  } finally {
    state.loading = false;
  }
}

async function command(body) {
  try {
    const response = await fetch('/api/session', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(body),
    });
    if (!response.ok) throw new Error(`HTTP ${response.status}`);
    await load();
  } catch (error) {
    renderOffline(String(error));
  }
}

async function loadScenarios() {
  try {
    const response = await fetchRead('/api/scenarios', { cache: 'no-store' });
    const payload = await response.json();
    state.scenarios = payload.scenarios || [];
    el.scenarios.innerHTML = state.scenarios
      .map((scenario) => `<option value="${scenario.id}">${scenario.label}</option>`)
      .join('');
    const current = state.data && state.data.session ? state.data.session.scenario : null;
    if (current) el.scenarios.value = current;
  } catch (error) {
    el.scenarios.innerHTML = '<option value="">scenario catalogue unavailable</option>';
  }
}

// -- events -----------------------------------------------------------------

el.play.addEventListener('click', () => {
  if (!state.data) return;
  command({ playing: !state.data.session.playing });
});

if (el.restart) {
  el.restart.addEventListener('click', () => command({ t: 0, playing: true }));
}

if (el.speed) {
  el.speed.addEventListener('click', (event) => {
    const button = event.target.closest('button[data-speed]');
    if (button) command({ speed: Number(button.dataset.speed) });
  });
}

el.scrub.addEventListener('pointerdown', () => { state.scrubbing = true; });
el.scrub.addEventListener('input', () => {
  el.clock.textContent = `${el.scrub.value} s`;
});
el.scrub.addEventListener('change', () => {
  state.scrubbing = false;
  command({ t: Number(el.scrub.value) });
});

el.scenarios.addEventListener('change', () => {
  command({ scenario: el.scenarios.value, reset_t: true });
});

if (el.tabs) {
  el.tabs.addEventListener('click', (event) => {
    const button = event.target.closest('button[data-tab]');
    if (button) activateTab(button.dataset.tab);
  });
}

el.cards.addEventListener('click', (event) => {
  const card = event.target.closest('.card[data-id]');
  if (card) command({ focus: card.dataset.id });
});

el.cards.addEventListener('keydown', (event) => {
  if (event.key !== 'Enter' && event.key !== ' ') return;
  const card = event.target.closest('.card[data-id]');
  if (card) {
    event.preventDefault();
    command({ focus: card.dataset.id });
  }
});

if (el.fleetRows) {
  const selectFleetRow = (target) => {
    const row = target.closest('[data-turbine-id]');
    if (row) setTurbine(row.dataset.turbineId);
  };
  el.fleetRows.addEventListener('click', (event) => selectFleetRow(event.target));
  el.fleetRows.addEventListener('keydown', (event) => {
    if (event.key !== 'Enter' && event.key !== ' ') return;
    event.preventDefault();
    selectFleetRow(event.target);
  });
}

if (el.fleetSite) {
  el.fleetSite.addEventListener('change', () => {
    state.siteId = el.fleetSite.value;
    const site = state.sites.find((item) => item.id === state.siteId);
    const selected = site && !site.turbine_ids.includes(state.turbineId) ? site.turbine_ids[0] : null;
    if (selected) setTurbine(selected);
    else renderFleet();
    loadFleet();
  });
}

if (el.fleetSort) {
  el.fleetSort.addEventListener('change', () => {
    state.fleetSort = el.fleetSort.value;
    renderFleet();
  });
}

if (el.labTurbine) {
  el.labTurbine.addEventListener('change', () => {
    state.injections = [];
    state.injectionFingerprint = null;
    renderActiveInjections();
    el.labSignals?.replaceChildren();
    setTurbine(el.labTurbine.value);
    loadInjections();
  });
}

el.presets.addEventListener('click', (event) => {
  const button = event.target.closest('button[data-question]');
  if (!button) return;
  el.question.value = button.dataset.question;
  setAnswerMode(button.dataset.mode);
  ask(button.dataset.mode);
});

if (el.mode) {
  el.mode.addEventListener('click', (event) => {
    const button = event.target.closest('button[data-mode]');
    if (button) setAnswerMode(button.dataset.mode);
  });
}

el.ask.addEventListener('click', () => ask());

el.question.addEventListener('keydown', (event) => {
  if (event.key === 'Enter') {
    event.preventDefault();
    ask();
  }
});

if (el.labType) {
  el.labType.addEventListener('change', syncLabDefaults);
}

if (el.labSeverity) {
  el.labSeverity.addEventListener('input', () => {
    el.labSeverityVal.textContent = Number(el.labSeverity.value).toFixed(2);
  });
}

if (el.labOnsetNow) {
  el.labOnsetNow.addEventListener('change', () => {
    el.labOnsetH.disabled = el.labOnsetNow.checked;
  });
}

if (el.labForm) {
  el.labForm.addEventListener('submit', async (event) => {
    event.preventDefault();
    const type = el.labType.value;
    if (!type) return;
    const entry = catalogEntryById(type);
    const params = {};
    if (entry && entry.category === 'sensor' && el.labSignal.value) {
      params.signal = el.labSignal.value;
    }
    const body = {
      turbine_id: el.labTurbine.value,
      type,
      severity: Number(el.labSeverity.value),
      onset_asset_h: el.labOnsetNow.checked ? 'now' : Number(el.labOnsetH.value || 0),
      progression: {
        kind: el.labProgression.value,
        duration_h: Number(el.labDuration.value || 0),
      },
      params,
    };
    if (!body.turbine_id) return;
    try {
      const response = await fetch('/api/inject', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(body),
      });
      if (!response.ok) throw new Error(`HTTP ${response.status}`);
      await loadInjections();
      await load();
    } catch (error) {
      renderOffline(String(error));
    }
  });
}

if (el.labPresets) {
  el.labPresets.addEventListener('click', (event) => {
    const button = event.target.closest('button[data-preset-id]');
    if (button) applyPreset(button.dataset.presetId);
  });
}

if (el.labActive) {
  el.labActive.addEventListener('click', async (event) => {
    const button = event.target.closest('button[data-remove-id]');
    if (!button) return;
    try {
      const response = await fetch(`/api/inject/${encodeURIComponent(button.dataset.removeId)}`, {
        method: 'DELETE',
      });
      if (!response.ok) throw new Error(`HTTP ${response.status}`);
      await loadInjections();
      await load();
    } catch (error) {
      renderOffline(String(error));
    }
  });
}

if (el.labReset) {
  el.labReset.addEventListener('click', async () => {
    const turbineId = el.labTurbine?.value;
    if (!turbineId) return;
    try {
      const response = await fetch('/api/inject/reset', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ turbine_id: turbineId, reset_t: false }),
      });
      if (!response.ok) throw new Error(`HTTP ${response.status}`);
      state.history.clear();
      await loadEventLog();
      await loadInjections();
      await load();
    } catch (error) {
      renderOffline(String(error));
    }
  });
}

if (el.labSave) {
  el.labSave.addEventListener('click', async () => {
    try {
      const response = await fetch('/api/inject/export', { cache: 'no-store' });
      if (!response.ok) throw new Error(`HTTP ${response.status}`);
      const payload = await response.json();
      const blob = new Blob([JSON.stringify(payload, null, 2)], { type: 'application/json' });
      const url = URL.createObjectURL(blob);
      const link = document.createElement('a');
      link.href = url;
      link.download = 'scenario_injections.json';
      link.click();
      URL.revokeObjectURL(url);
    } catch (error) {
      renderOffline(String(error));
    }
  });
}

if (el.labLoadBtn && el.labLoadFile) {
  el.labLoadBtn.addEventListener('click', () => el.labLoadFile.click());
  el.labLoadFile.addEventListener('change', async () => {
    const file = el.labLoadFile.files && el.labLoadFile.files[0];
    if (!file) return;
    try {
      const parsed = JSON.parse(await file.text());
      const response = await fetch('/api/inject/import', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(parsed),
      });
      if (!response.ok) throw new Error(`HTTP ${response.status}`);
      state.history.clear();
      await loadEventLog();
      await loadInjections();
      await load();
    } catch (error) {
      renderOffline(String(error));
    } finally {
      el.labLoadFile.value = '';
    }
  });
}

const presets = {
  what: { question: 'What is wrong with the turbine?', mode: 'summary' },
  why: { question: 'Why is it failing?', mode: 'summary' },
  fix: { question: 'How do I fix it?', mode: 'procedure' },
};

const askParam = new URLSearchParams(location.search).get('ask');
if (askParam) {
  state.pendingAsk = presets[askParam] || { question: askParam, mode: 'summary' };
}

activateTab(state.activeTab);
setAnswerMode(state.answerMode);
setSpeed(1);

async function boot() {
  loadScenarios();
  loadCatalog();
  await loadSites();

  connectEvents();
  loadEventLog();
  loadInjections();
  loadLabSignals();
  loadFleet();
  load();
}

boot();
setInterval(() => {
  if (state.applyingPreset) return;
  load();
  loadFleet();
  loadInjections();
  loadLabSignals();
}, POLL_MS);
