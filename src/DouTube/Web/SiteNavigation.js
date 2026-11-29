(() => {
    if (window.top !== window || !['youtube.com', 'www.youtube.com'].includes(location.hostname)) return;
    if (window.__ytDesktopNavigation) return;
    const routes = new Set([
        '/', '/shorts', '/feed/subscriptions', '/feed/history',
        '/playlist?list=WL', '/playlist?list=LL', '/feed/playlists'
    ]);
    let pending;
    let deadline;

    function report(phase) {
        if (!pending) return;
        window.chrome?.webview?.postMessage('navigation:state:' + JSON.stringify({
            phase, path: pending.path, durationMs: Math.round(performance.now() - pending.started)
        }));
    }

    function navigate(value) {
        let target;
        try { target = new URL(value, location.href); } catch { return false; }
        const route = target.pathname + target.search;
        if (target.protocol !== 'https:' || !['youtube.com', 'www.youtube.com'].includes(target.hostname) ||
            target.port || target.username || target.password || target.hash || !routes.has(route))
            return false;
        if (pending?.path === route) return true;

        // These are YouTube's original links, still present behind our native navigation.
        // Their click handlers use the site's SPA router, including Home's feed refresh.
        const links = document.querySelectorAll('ytd-guide-entry-renderer a[href], ytd-mini-guide-entry-renderer a[href], ytd-masthead a#logo[href]');
        const link = Array.from(links).find(item => {
            try {
                const url = new URL(item.href, location.href);
                return url.origin === location.origin && (url.pathname + url.search) === route && !url.hash;
            } catch { return false; }
        });
        if (!link) return false;
        clearTimeout(deadline);
        const active = pending = { path: route, started: performance.now() };
        deadline = setTimeout(() => { if (pending === active) finish('error'); }, 15000);
        report('start');
        try { link.click(); }
        catch { clearTimeout(deadline); pending = undefined; return false; }
        return true;
    }

    function finish(phase) {
        if (!pending) return;
        clearTimeout(deadline);
        report(phase);
        pending = undefined;
    }
    document.addEventListener('yt-navigate-finish', () => finish('complete'));
    document.addEventListener('yt-navigate-error', () => finish('error'));
    window.__ytDesktopNavigation = Object.freeze({ navigate });
})();
