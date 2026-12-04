(function () {
  const state = { layout: null, grid: null, charts: new Map(), saveTimer: null, revision: 0, conflict: false };
  const bootstrap = document.getElementById('builder-layout');
  if (!bootstrap) return;
  try { state.layout = JSON.parse(bootstrap.textContent || '{}'); } catch (e) { state.layout = { version: 1, widgets: [], revision: 0 }; }
  state.revision = state.layout.revision || 0;

  const gridEl = document.getElementById('dashboard-grid');
  const paletteType = document.getElementById('builder-type');
  const paletteEntity = document.getElementById('builder-entity');
  const paletteMetric = document.getElementById('builder-metric');

  function el(tag, cls, text) { const e = document.createElement(tag); if (cls) e.className = cls; if (text !== undefined) e.textContent = text; return e; }

  function widgetNode(widget) {
    const item = el('div', 'grid-stack-item');
    item.setAttribute('gs-id', widget.id);
    item.setAttribute('gs-x', widget.x); item.setAttribute('gs-y', widget.y);
    item.setAttribute('gs-w', widget.w); item.setAttribute('gs-h', widget.h);
    const content = el('div', 'grid-stack-item-content card');
    const header = el('div', 'widget-header');
    const title = el('span', 'widget-drag');
    title.appendChild(el('strong', '', widget.title || widget.type));
    title.appendChild(el('span', 'badge bg-secondary ms-2', widget.type));
    header.appendChild(title);
    const actions = el('span', 'widget-actions');
    const remove = el('button', 'btn btn-sm btn-outline-danger', 'Remove');
    remove.setAttribute('data-remove', widget.id);
    actions.appendChild(remove);
    header.appendChild(actions);
    content.appendChild(header);
    const chart = el('div', 'chart'); chart.id = 'chart-' + widget.id;
    content.appendChild(chart);
    item.appendChild(content);
    return item;
  }

  function renderGrid() {
    if (!gridEl) return;
    gridEl.innerHTML = '';
    (state.layout.widgets || []).forEach(w => gridEl.appendChild(widgetNode(w)));
    if (typeof GridStack === 'undefined') return;
    if (state.grid) state.grid.destroy(false);
    state.grid = GridStack.init({ column: 12, cellHeight: 80, margin: 8, float: false, draggable: { handle: '.widget-header' }, resizable: { handles: 'se,sw,e,w,s' } }, gridEl);
    state.grid.on('change', function (_event, items) {
      const byId = {};
      (items || []).forEach(i => { const id = i.el && i.el.getAttribute('gs-id'); if (id) byId[id] = { x: i.x, y: i.y, w: i.w, h: i.h }; });
      state.layout.widgets.forEach(w => { const p = byId[w.id]; if (p) { w.x = p.x; w.y = p.y; w.w = p.w; w.h = p.h; } });
      scheduleSave();
    });
  }

  function scheduleSave() {
    if (state.saveTimer) clearTimeout(state.saveTimer);
    state.saveTimer = setTimeout(saveLayout, 150);
  }

  function conflictBanner() { return document.getElementById('builder-conflict'); }

  function showConflict() {
    state.conflict = true;
    const banner = conflictBanner();
    if (banner) banner.classList.remove('d-none');
  }

  function hideConflict() {
    state.conflict = false;
    const banner = conflictBanner();
    if (banner) banner.classList.add('d-none');
  }

  function saveLayout(force) {
    if (state.conflict && !force) return;
    const url = force
      ? '/api/dashboard/layout'
      : '/api/dashboard/layout?expected_revision=' + encodeURIComponent(state.revision);
    fetch(url, { method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(state.layout) })
      .then(r => {
        if (r.status === 409) { showConflict(); return null; }
        if (!r.ok) throw new Error('save failed');
        return fetch('/api/dashboard/layout');
      })
      .then(r => r ? r.json() : null)
      .then(layout => {
        if (!layout) return;
        state.layout.revision = layout.revision;
        state.revision = layout.revision || 0;
        hideConflict();
      })
      .catch(() => {});
  }

  function reloadConflict() {
    fetch('/api/dashboard/layout').then(r => r.json()).then(layout => {
      state.layout = layout;
      state.revision = layout.revision || 0;
      hideConflict();
      renderGrid();
      renderCharts();
    }).catch(() => {});
  }

  function overwriteConflict() {
    saveLayout(true);
  }

  function barOption(title, name, labels, values) {
    return { title: { text: title, left: 'center', textStyle: { fontSize: 13 } }, tooltip: { trigger: 'axis' },
      grid: { left: 56, right: 16, top: 40, bottom: 56 },
      xAxis: { type: 'category', data: labels, axisLabel: { rotate: 35, fontSize: 10 } },
      yAxis: { type: 'value', scale: true },
      series: [{ name: name, type: 'bar', data: values, barMaxWidth: 28 }] };
  }
  function lineOption(title, name, labels, values) {
    return { title: { text: title, left: 'center', textStyle: { fontSize: 13 } }, tooltip: { trigger: 'axis' },
      grid: { left: 56, right: 16, top: 40, bottom: 56 },
      xAxis: { type: 'category', data: labels, axisLabel: { rotate: 35, fontSize: 10 } },
      yAxis: { type: 'value', scale: true },
      series: [{ name: name, type: 'line', smooth: true, showSymbol: false, areaStyle: { opacity: 0.12 }, data: values }] };
  }
  function params(obj) { const q = new URLSearchParams(); Object.entries(obj).forEach(([k, v]) => { if (v !== null && v !== undefined && v !== '') q.set(k, v); }); return q.toString(); }
  function getJSON(url) { return fetch(url).then(r => r.ok ? r.json() : []).catch(() => []); }

  async function loadOption(widget) {
    const c = widget.config || {};
    switch (widget.type) {
      case 'series': {
        if (!c.entity || !c.metric) return null;
        const rows = await getJSON('/api/series?' + params({ entity: c.entity, metric: c.metric }));
        return lineOption(widget.title, c.metric, rows.map(r => r.period), rows.map(r => r.value));
      }
      case 'coverage': {
        const rows = await getJSON('/api/coverage');
        return barOption(widget.title, 'Observations', rows.map(r => r.metric_code), rows.map(r => r.observation_count));
      }
      case 'snapshot': {
        if (!c.entity) return null;
        const rows = await getJSON('/api/snapshot?' + params({ entity: c.entity, limit: 100 }));
        const latest = {};
        rows.forEach(r => { if (!latest[r.metric_code] || (r.period || '') > (latest[r.metric_code].period || '')) latest[r.metric_code] = r; });
        const picked = Object.values(latest).sort((a, b) => b.value - a.value).slice(0, 12);
        return barOption(widget.title, 'Latest value', picked.map(r => r.metric_code), picked.map(r => r.value));
      }
      case 'runs': {
        const rows = (await getJSON('/api/runs?limit=20')).reverse();
        return barOption(widget.title, 'Seconds', rows.map(r => r.run_timestamp), rows.map(r => r.execution_seconds));
      }
      case 'growth': {
        if (!c.entity || !c.metric) return null;
        const kind = c.kind || 'yoy'; const periods = c.periods || 10;
        const rows = await getJSON('/api/analytics/growth?' + params({ metric: c.metric, entity: c.entity, kind: kind, periods: periods }));
        return lineOption(widget.title, 'Growth %', rows.map(r => r.period), rows.map(r => r.growth_pct));
      }
      case 'ranking': {
        if (!c.metric || !c.period) return null;
        const rows = await getJSON('/api/analytics/ranking?' + params({ metric: c.metric, period: c.period, direction: c.direction || 'desc', limit: 10 }));
        return barOption(widget.title, c.metric, rows.map(r => r.entity_code), rows.map(r => r.value));
      }
      case 'correlation': {
        if (!c.metric_a || !c.metric_b || !c.period) return null;
        const rows = await getJSON('/api/analytics/correlation?' + params({ metricA: c.metric_a, metricB: c.metric_b, period: c.period }));
        if (!rows.length) return barOption(widget.title, 'Correlation', ['no data'], [null]);
        return barOption(widget.title, 'Correlation', rows.map(r => r.period + ' (N=' + r.n + ')'), rows.map(r => r.correlation));
      }
      case 'freshness': {
        const rows = (await getJSON('/api/analytics/freshness')).sort((a, b) => (b.lag_years ?? 1e9) - (a.lag_years ?? 1e9)).slice(0, 12);
        return barOption(widget.title, 'Lag (years)', rows.map(r => r.metric_code), rows.map(r => r.lag_years || 0));
      }
      default: return null;
    }
  }

  async function renderCharts() {
    if (typeof echarts === 'undefined') return;
    for (const widget of (state.layout.widgets || [])) {
      const node = document.getElementById('chart-' + widget.id);
      if (!node) continue;
      let option;
      try { option = await loadOption(widget); } catch (e) { option = null; }
      let chart = state.charts.get(widget.id);
      if (!chart) { chart = echarts.init(node); state.charts.set(widget.id, chart); }
      if (option) chart.setOption(option, { replaceMerge: ['series', 'xAxis', 'yAxis', 'dataset'] });
      else chart.clear();
      chart.resize();
    }
  }

  function addWidget() {
    const type = paletteType ? paletteType.value : 'series';
    const id = 'w_' + Math.random().toString(16).slice(2, 10);
    const nextY = (state.layout.widgets || []).reduce((max, w) => Math.max(max, w.y + w.h), 0);
    const config = { entity: null, metric: null, category: null, kind: null, period: null, direction: null, metric_a: null, metric_b: null, periods: null };
    let title = type;
    if (type === 'series' || type === 'snapshot' || type === 'growth') config.entity = paletteEntity ? paletteEntity.value : null;
    if (type === 'series' || type === 'growth' || type === 'ranking') config.metric = paletteMetric ? paletteMetric.value : null;
    if (type === 'series') title = config.entity + ' - ' + config.metric;
    if (type === 'snapshot') title = config.entity + ' - latest values';
    if (type === 'coverage') title = 'Observations by metric';
    if (type === 'runs') title = 'Pipeline run duration (seconds)';
    if (type === 'growth') { config.kind = 'yoy'; config.periods = 10; title = config.entity + ' - ' + config.metric + ' yoy growth'; }
    if (type === 'ranking') { config.period = '2024-01-01'; config.direction = 'desc'; title = 'Top ' + config.metric; }
    if (type === 'correlation') { config.metric_a = 'gdp_usd'; config.metric_b = 'population'; config.period = '2024-01-01'; title = config.metric_a + ' vs ' + config.metric_b; }
    if (type === 'freshness') title = 'Metric freshness';
    state.layout.widgets.push({ id: id, type: type, title: title, x: 0, y: nextY, w: 6, h: 3, config: config });
    renderGrid(); renderCharts(); scheduleSave();
  }

  document.addEventListener('click', function (event) {
    const remove = event.target.closest('[data-remove]');
    if (remove) {
      const id = remove.getAttribute('data-remove');
      state.layout.widgets = state.layout.widgets.filter(w => w.id !== id);
      const chart = state.charts.get(id); if (chart) { chart.dispose(); state.charts.delete(id); }
      renderGrid(); scheduleSave();
    }
  });
  const refresh = document.getElementById('builder-refresh');
  if (refresh) refresh.addEventListener('click', renderCharts);
  const save = document.getElementById('builder-save');
  if (save) save.addEventListener('click', function () { saveLayout(false); });
  const reload = document.getElementById('builder-reload');
  if (reload) reload.addEventListener('click', reloadConflict);
  const overwrite = document.getElementById('builder-overwrite');
  if (overwrite) overwrite.addEventListener('click', overwriteConflict);
  const add = document.getElementById('builder-add');
  if (add) add.addEventListener('click', addWidget);

  renderGrid();
  setTimeout(renderCharts, 50);
})();
