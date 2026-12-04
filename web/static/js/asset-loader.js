// Deduplicating script loader for the dashboard-only vendor bundles.
//
// GridStack and ECharts are heavy and only the Builder page needs them, so they
// are loaded here on demand instead of from App.razor. Concurrent callers for the
// same URL share one promise so a navigation race cannot inject the script twice.

const pending = new Map();

function resolve(url) {
    return new URL(url, document.baseURI).href;
}

function loadScript(url) {
    if (!url) {
        return Promise.reject(new Error('No script URL provided.'));
    }

    const source = resolve(url);
    const existing = pending.get(source);
    if (existing) {
        return existing;
    }

    const promise = new Promise((resolvePromise, reject) => {
        const script = document.createElement('script');
        script.src = source;
        script.async = false;
        script.onload = () => resolvePromise();
        script.onerror = () => {
            pending.delete(source);
            reject(new Error(`Failed to load ${source}`));
        };
        document.head.appendChild(script);
    });
    pending.set(source, promise);
    return promise;
}

export async function loadDashboardFromPage(markerId) {
    const marker = document.getElementById(markerId);
    if (!marker) {
        throw new Error(`Dashboard asset marker #${markerId} not found.`);
    }

    const { gridstack, echarts, dashboard } = marker.dataset;
    await Promise.all([loadScript(gridstack), loadScript(echarts)]);
    return resolve(dashboard);
}
