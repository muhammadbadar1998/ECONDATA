const grids = new Map();
const charts = new Map();
let dotNetRef = null;
let saveTimer = null;
let pendingLayout = null;
let resizeObserver = null;

function ensureResizeObserver() {
    if (resizeObserver || typeof ResizeObserver === 'undefined') {
        return;
    }

    resizeObserver = new ResizeObserver(entries => {
        for (const entry of entries) {
            const id = entry.target.getAttribute('data-chart-id');
            const chart = id ? charts.get(id) : null;
            if (chart) {
                chart.resize();
            }
        }
    });
}

function emitLayout(layout) {
    pendingLayout = layout;
    if (saveTimer) {
        clearTimeout(saveTimer);
    }

    saveTimer = setTimeout(() => {
        saveTimer = null;
        if (dotNetRef && pendingLayout) {
            dotNetRef.invokeMethodAsync('OnLayoutChanged', JSON.stringify(pendingLayout));
        }
    }, 150);
}

export function initGrid(containerId, widgetsJson, ref) {
    dotNetRef = ref;
    const element = document.getElementById(containerId);
    const existing = grids.get(containerId);
    if (!element || typeof GridStack === 'undefined') {
        if (existing) {
            existing.destroy(false);
            grids.delete(containerId);
        }

        return;
    }

    if (existing) {
        existing.destroy(false);
        grids.delete(containerId);
    }

    const widgets = JSON.parse(widgetsJson);
    for (const widget of widgets) {
        const item = element.querySelector(`.grid-stack-item[gs-id="${widget.id}"]`);
        if (item) {
            item.setAttribute('gs-x', widget.x);
            item.setAttribute('gs-y', widget.y);
            item.setAttribute('gs-w', widget.w);
            item.setAttribute('gs-h', widget.h);
        }
    }

    const grid = GridStack.init({
        column: 12,
        cellHeight: 80,
        margin: 8,
        float: false,
        draggable: { handle: '.widget-header' },
        resizable: { handles: 'se,sw,e,w,s' }
    }, element);

    grid.on('change', (_event, items) => {
        const layout = items
            .filter(item => item.el && item.el.getAttribute('gs-id'))
            .map(item => ({
                id: item.el.getAttribute('gs-id'),
                x: item.x,
                y: item.y,
                w: item.w,
                h: item.h
            }));
        emitLayout(layout);
    });

    grid.on('resizestop', () => resizeCharts());
    grids.set(containerId, grid);
    resizeCharts();
}

// Only the widgets in the dirty set are re-rendered. Existing charts receive an
// incremental setOption instead of being disposed, and charts whose widget was
// removed (or whose option is now invalid) are disposed.
export function renderCharts(entriesJson, liveIdsJson) {
    const liveIds = new Set(JSON.parse(liveIdsJson));
    for (const id of Array.from(charts.keys())) {
        if (!liveIds.has(id)) {
            disposeChart(id);
        }
    }

    if (typeof echarts === 'undefined') {
        return;
    }

    for (const entry of JSON.parse(entriesJson)) {
        const element = document.getElementById(`chart-${entry.id}`);
        if (!element || entry.option === null || entry.option === undefined) {
            disposeChart(entry.id);
            continue;
        }

        let chart = charts.get(entry.id);
        if (!chart) {
            chart = echarts.init(element);
            charts.set(entry.id, chart);
            ensureResizeObserver();
            if (resizeObserver) {
                element.setAttribute('data-chart-id', entry.id);
                resizeObserver.observe(element);
            }
        }

        chart.setOption(entry.option, { replaceMerge: ['series', 'xAxis', 'yAxis', 'dataset'] });
    }
}

export function disposeChart(id) {
    const chart = charts.get(id);
    if (!chart) {
        return;
    }

    const element = document.getElementById(`chart-${id}`);
    if (element) {
        element.removeAttribute('data-chart-id');
        if (resizeObserver) {
            resizeObserver.unobserve(element);
        }
    }

    chart.dispose();
    charts.delete(id);
}

export function resizeCharts() {
    for (const chart of charts.values()) {
        chart.resize();
    }
}

export function dispose() {
    if (saveTimer) {
        clearTimeout(saveTimer);
        saveTimer = null;
    }

    for (const chart of charts.values()) {
        chart.dispose();
    }

    charts.clear();

    if (resizeObserver) {
        resizeObserver.disconnect();
        resizeObserver = null;
    }

    for (const grid of grids.values()) {
        grid.destroy(false);
    }

    grids.clear();
    dotNetRef = null;
    pendingLayout = null;
}
