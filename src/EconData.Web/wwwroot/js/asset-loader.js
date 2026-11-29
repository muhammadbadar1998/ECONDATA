// Deduplicating script loader for the dashboard-only vendor bundles.
//
// GridStack and ECharts are heavy and only the Builder page needs them, so they
// are loaded here on demand instead of from App.razor. Concurrent callers for the
// same URL share one promise so a navigation race cannot inject the script twice.

const pending = new Map();

function loadScript(url) {
    if (!url) {
        return Promise.reject(new Error('No script URL provided.'));
    }

    const existing = pending.get(url);
    if (existing) {
        return existing;
    }

    const promise = new Promise((resolve, reject) => {
        const script = document.createElement('script');
        script.src = url;
        script.async = false;
        script.onload = () => resolve();
        script.onerror = () => {
            pending.delete(url);
            reject(new Error(`Failed to load ${url}`));
        };
        document.head.appendChild(script);
    });
    pending.set(url, promise);
    return promise;
}

export async function loadDashboardFromPage(markerId) {
    const marker = document.getElementById(markerId);
    if (!marker) {
        throw new Error(`Dashboard asset marker #${markerId} not found.`);
    }

    const { gridstack, echarts, dashboard } = marker.dataset;
    await Promise.all([loadScript(gridstack), loadScript(echarts)]);
    return dashboard;
}
