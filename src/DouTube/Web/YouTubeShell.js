(() => {
    // Authentication documents and embedded player frames keep their own UI.
    if (window.top !== window || !['youtube.com', 'www.youtube.com'].includes(location.hostname)) return;

    const initialPreferences = __YTDESKTOP_PREFERENCES__;
    if (window.__ytDesktopShell) {
        window.__ytDesktopShell.setPreferences(initialPreferences);
        return;
    }
    let preferences = {
        quality: initialPreferences.quality || 'highest',
        theater: initialPreferences.theater !== false,
        defaultZen: !!initialPreferences.defaultZen,
        sponsorBlock: initialPreferences.sponsorBlock !== false,
        cleanFeed: initialPreferences.cleanFeed !== false,
        autoDisableCcOnHardSub: initialPreferences.autoDisableCcOnHardSub !== false
    };
    let themePreference = initialPreferences.theme || 'Dark';
    const systemColorScheme = window.matchMedia?.('(prefers-color-scheme: dark)');
    let themedApp;
    let appliedThemePreference;
    let themeActionRunning = false;
    let zenMode = false;

    const sbState = {
        videoId: '',
        enabled: preferences.sponsorBlock,
        segments: [],
        skipped: new Set(),
        lastSkipped: null,
        toastTimer: null
    };

    const autoDisabledCcKey = 'ytdesktop:autoDisabledCc';
    function getAutoDisabledCc() {
        try { return localStorage.getItem(autoDisabledCcKey) === '1'; } catch { return false; }
    }
    function setAutoDisabledCc(value) {
        try {
            if (value) localStorage.setItem(autoDisabledCcKey, '1');
            else localStorage.removeItem(autoDisabledCcKey);
        } catch { }
    }

    const hardSubState = {
        videoId: '',
        samples: 0,
        disabled: false,
        userOverridden: false,
        lastSampleTime: -10,
        toastTimer: null,
        restoreTimer: null,
        canvas: null
    };

    function hideHardSubToast() {
        clearTimeout(hardSubState.toastTimer);
        document.querySelectorAll('.ytdesktop-hardsub-toast').forEach(el => el.remove());
    }

    function resetHardSubState(id = '') {
        clearTimeout(hardSubState.restoreTimer);
        hardSubState.videoId = id;
        hardSubState.samples = 0;
        hardSubState.disabled = false;
        hardSubState.userOverridden = false;
        hardSubState.lastSampleTime = -10;
        hideHardSubToast();
    }

    function getCaptionsButton() {
        const btn = document.querySelector('#movie_player .ytp-subtitles-button');
        if (!btn || btn.disabled) return null;
        const style = window.getComputedStyle?.(btn);
        if (style && (style.display === 'none' || style.visibility === 'hidden')) return null;
        return btn;
    }

    function isCaptionsOn() {
        const btn = getCaptionsButton();
        return btn?.getAttribute('aria-pressed') === 'true';
    }

    function setCaptionsEnabled(enabled) {
        const btn = getCaptionsButton();
        if (!btn) return false;
        const currentlyOn = btn.getAttribute('aria-pressed') === 'true';
        if (currentlyOn !== !!enabled) btn.click();
        return btn.getAttribute('aria-pressed') === (enabled ? 'true' : 'false');
    }

    function scheduleAutoRestoreCc(id, attempt = 0) {
        clearTimeout(hardSubState.restoreTimer);
        if (!preferences.autoDisableCcOnHardSub || !getAutoDisabledCc()) return;
        if (!id || watchId() !== id || hardSubState.userOverridden || hardSubState.disabled) return;
        const btn = getCaptionsButton();
        if (btn) {
            if (btn.getAttribute('aria-pressed') === 'true') {
                setAutoDisabledCc(false);
                return;
            }
            if (setCaptionsEnabled(true)) {
                setAutoDisabledCc(false);
                return;
            }
        }
        if (attempt < 30) {
            hardSubState.restoreTimer = setTimeout(() => scheduleAutoRestoreCc(id, attempt + 1), 500);
        }
    }

    function showHardSubToast() {
        hideHardSubToast();
        const player = document.getElementById('movie_player');
        if (!player) return;
        const toast = document.createElement('div');
        toast.className = 'ytdesktop-sb-toast ytdesktop-hardsub-toast';
        const text = document.createElement('span');
        text.textContent = '检测到硬字幕，已关闭 CC';
        const restoreBtn = document.createElement('button');
        restoreBtn.type = 'button';
        restoreBtn.textContent = '恢复 CC';
        restoreBtn.addEventListener('click', e => {
            e.stopPropagation();
            hardSubState.userOverridden = true;
            setAutoDisabledCc(false);
            setCaptionsEnabled(true);
            hideHardSubToast();
        });
        toast.append(text, restoreBtn);
        player.appendChild(toast);
        hardSubState.toastTimer = setTimeout(hideHardSubToast, 6000);
    }

    function sampleHardSubtitleFrame() {
        if (!preferences.autoDisableCcOnHardSub) return;
        const id = watchId();
        if (!id) return;
        if (hardSubState.videoId !== id) resetHardSubState(id);
        if (hardSubState.disabled || hardSubState.userOverridden || hardSubState.samples >= 48) return;
        if (!isCaptionsOn()) return;

        const video = document.querySelector('#movie_player video.html5-main-video');
        if (!video || video.paused || video.ended || video.readyState < 2) return;
        const vw = video.videoWidth || 0;
        const vh = video.videoHeight || 0;
        if (vw < 320 || vh < 180) return;
        if (Math.abs(video.currentTime - hardSubState.lastSampleTime) < 2.2) return;

        try {
            const sx = Math.round(vw * 0.10);
            const sw = Math.round(vw * 0.80);
            const sy = Math.round(vh * 0.72);
            const sh = Math.round(vh * 0.25);
            const outW = Math.min(640, sw);
            const outH = Math.max(32, Math.round(sh * (outW / sw)));
            if (!hardSubState.canvas) hardSubState.canvas = document.createElement('canvas');
            const canvas = hardSubState.canvas;
            if (canvas.width !== outW || canvas.height !== outH) {
                canvas.width = outW;
                canvas.height = outH;
            }
            const ctx = canvas.getContext('2d', { willReadFrequently: true });
            if (!ctx) return;
            ctx.drawImage(video, sx, sy, sw, sh, 0, 0, outW, outH);
            // Skip completely dark/blank frames (e.g. fade-to-black transitions).
            let hasPixels = true;
            try {
                const probe = ctx.getImageData(0, 0, outW, outH).data;
                hasPixels = false;
                for (let i = 0; i < probe.length; i += 64) {
                    if (probe[i] > 8 || probe[i + 1] > 8 || probe[i + 2] > 8) { hasPixels = true; break; }
                }
            } catch { hasPixels = false; }
            if (!hasPixels) return;
            const dataUrl = canvas.toDataURL('image/jpeg', 0.78);
            const prefix = 'data:image/jpeg;base64,';
            if (!dataUrl.startsWith(prefix)) return;
            hardSubState.samples++;
            hardSubState.lastSampleTime = video.currentTime;
            window.chrome?.webview?.postMessage('hardsub:frame:' + id + ':' + dataUrl.slice(prefix.length));
        } catch {
            // DRM-protected or tainted video frames cannot be sampled; stop retrying for this video.
            hardSubState.samples = 999;
        }
    }

    function onHardSubDetected(videoId) {
        if (!preferences.autoDisableCcOnHardSub || !videoId || videoId !== watchId()) return;
        if (hardSubState.userOverridden || hardSubState.disabled) return;
        hardSubState.disabled = true;
        if (isCaptionsOn() && setCaptionsEnabled(false)) {
            setAutoDisabledCc(true);
            showHardSubToast();
        }
    }

    function synchronizeWebsiteTheme(force = false) {
        const app = document.querySelector('ytd-app');
        if (!app?.dispatchEvent || themeActionRunning) return;
        if (!force && themedApp === app && appliedThemePreference === themePreference) return;
        const mode = themePreference === 'Default' ? 'device' : themePreference === 'Dark' ? 'on' : 'off';
        themeActionRunning = true;
        try {
            // Use YouTube's Appearance action so component palettes (including
            // inverse/selected buttons) agree with the document color scheme.
            app.dispatchEvent(new CustomEvent('yt-action', {
                detail: {
                    actionName: 'yt-signal-action-toggle-dark-theme-' + mode,
                    args: [], optionalAction: false, returnValue: []
                },
                bubbles: true, composed: true
            }));
            themedApp = app;
            appliedThemePreference = themePreference;
        } finally { themeActionRunning = false; }
    }

    function applyTheme() {
        const root = document.documentElement;
        if (!root) return;
        const dark = themePreference === 'Dark' || (themePreference === 'Default' && systemColorScheme?.matches);
        if (root.hasAttribute('dark') !== !!dark) root.toggleAttribute('dark', !!dark);
        root.style.setProperty('color-scheme', dark ? 'dark' : 'light');
    }

    function setTheme(value) {
        if (!['Dark', 'Light', 'Default'].includes(value)) return;
        const changed = themePreference !== value;
        themePreference = value;
        synchronizeWebsiteTheme(changed);
        applyTheme();
    }

    systemColorScheme?.addEventListener('change', () => {
        if (themePreference === 'Default') applyTheme();
    });

    const styleId = 'ytdesktop-native-navigation';
    const css = `
        html.ytdesktop-shell,
        html.ytdesktop-shell ytd-app {
            --ytd-masthead-height: 0px !important;
            --ytd-toolbar-height: 0px !important;
            --app-drawer-width: 0px !important;
            --ytd-mini-guide-width: 0px !important;
            --ytd-persistent-guide-width: 0px !important;
        }

        html.ytdesktop-shell ytd-masthead,
        html.ytdesktop-shell ytd-app #masthead-container,
        html.ytdesktop-shell ytd-app tp-yt-app-drawer#guide,
        html.ytdesktop-shell ytd-app ytd-guide-renderer,
        html.ytdesktop-shell ytd-app ytd-mini-guide-renderer,
        html.ytdesktop-shell ytd-app #guide-wrapper,
        html.ytdesktop-shell ytd-app #guide-spacer {
            display: none !important;
        }

        html.ytdesktop-shell ytd-app > #content {
            padding-top: 0 !important;
        }

        html.ytdesktop-shell ytd-page-manager#page-manager {
            margin-top: 0 !important;
            margin-left: 0 !important;
            margin-right: 0 !important;
        }

        html.ytdesktop-shell ytd-watch-flexy {
            --ytd-watch-flexy-masthead-height: 0px !important;
        }

        /* Win11-inspired slim scrollbars */
        html.ytdesktop-shell ::-webkit-scrollbar {
            width: 8px;
            height: 8px;
        }
        html.ytdesktop-shell ::-webkit-scrollbar-track {
            background: transparent;
        }
        html.ytdesktop-shell ::-webkit-scrollbar-thumb {
            background: rgba(128, 128, 128, 0.38);
            border-radius: 999px;
            border: 2px solid transparent;
            background-clip: content-box;
        }
        html.ytdesktop-shell ::-webkit-scrollbar-thumb:hover {
            background: rgba(128, 128, 128, 0.65);
            border: 1px solid transparent;
            background-clip: content-box;
        }
        html.ytdesktop-shell[dark] ::-webkit-scrollbar-thumb {
            background: rgba(255, 255, 255, 0.24);
            border: 2px solid transparent;
            background-clip: content-box;
        }
        html.ytdesktop-shell[dark] ::-webkit-scrollbar-thumb:hover {
            background: rgba(255, 255, 255, 0.45);
            border: 1px solid transparent;
            background-clip: content-box;
        }

        /* Clean feed: hide Shorts shelves & promo banners in feeds (sidebar Shorts tab still works) */
        html.ytdesktop-clean-feed ytd-rich-section-renderer:has(ytd-rich-shelf-renderer[is-shorts]),
        html.ytdesktop-clean-feed ytd-reel-shelf-renderer,
        html.ytdesktop-clean-feed grid-shelf-view-model:has(ytm-shorts-lockup-view-model),
        html.ytdesktop-clean-feed ytd-banner-promo-renderer,
        html.ytdesktop-clean-feed ytd-statement-banner-renderer,
        html.ytdesktop-clean-feed ytd-mealbar-promo-renderer {
            display: none !important;
        }

        /* Pure Video Zen Mode: fill WebView2 viewport without OS fullscreen */
        html.ytdesktop-zen,
        html.ytdesktop-zen body {
            overflow: hidden !important;
            background: #000 !important;
        }
        html.ytdesktop-zen ytd-watch-flexy #below,
        html.ytdesktop-zen ytd-watch-flexy #secondary,
        html.ytdesktop-zen ytd-watch-flexy #related,
        html.ytdesktop-zen ytd-watch-flexy #comments {
            display: none !important;
        }
        html.ytdesktop-zen ytd-watch-flexy #full-bleed-container,
        html.ytdesktop-zen ytd-watch-flexy #player-full-bleed-container,
        html.ytdesktop-zen ytd-watch-flexy #player-container-outer,
        html.ytdesktop-zen ytd-watch-flexy #player-container-inner,
        html.ytdesktop-zen ytd-watch-flexy #player-container {
            transform: none !important;
            contain: none !important;
            overflow: visible !important;
        }
        html.ytdesktop-zen #movie_player {
            position: fixed !important;
            inset: 0 !important;
            width: 100vw !important;
            height: 100vh !important;
            max-width: 100vw !important;
            max-height: 100vh !important;
            margin: 0 !important;
            padding: 0 !important;
            z-index: 9999 !important;
            background: #000 !important;
        }
        html.ytdesktop-zen #movie_player .html5-video-container {
            width: 100% !important;
            height: 100% !important;
        }
        html.ytdesktop-zen #movie_player video.html5-main-video {
            width: 100% !important;
            height: 100% !important;
            left: 0 !important;
            top: 0 !important;
            object-fit: contain !important;
        }

        /* SponsorBlock native progress bar markers & toast */
        .ytdesktop-sb-bar {
            position: absolute;
            inset: 0;
            pointer-events: none;
            z-index: 34;
        }
        .ytdesktop-sb-segment {
            position: absolute;
            top: 0;
            bottom: 0;
            opacity: 0.85;
            pointer-events: none;
        }
        .ytdesktop-sb-toast {
            position: absolute;
            top: 16px;
            right: 16px;
            z-index: 70;
            display: flex;
            align-items: center;
            gap: 10px;
            padding: 8px 14px;
            border-radius: 8px;
            background: rgba(20, 20, 20, 0.88);
            color: #fff;
            font-family: "Segoe UI", sans-serif;
            font-size: 13px;
            box-shadow: 0 4px 16px rgba(0, 0, 0, 0.45);
            backdrop-filter: blur(8px);
            border: 1px solid rgba(255, 255, 255, 0.14);
        }
        .ytdesktop-sb-toast button {
            background: rgba(255, 255, 255, 0.14);
            color: #fff;
            border: none;
            border-radius: 5px;
            padding: 3px 9px;
            font-size: 12px;
            cursor: pointer;
        }
        .ytdesktop-sb-toast button:hover {
            background: rgba(255, 255, 255, 0.28);
        }
    `;

    let headObserver;
    let observedHead;
    let themeObserver;
    function install() {
        if (!document.documentElement) return false;
        synchronizeWebsiteTheme();
        applyTheme();
        if (!themeObserver) {
            themeObserver = new MutationObserver(applyTheme);
            themeObserver.observe(document.documentElement, { attributes: true, attributeFilter: ['dark'] });
        }
        document.documentElement.classList.add('ytdesktop-shell');
        document.documentElement.classList.toggle('ytdesktop-clean-feed', !!preferences.cleanFeed);
        document.documentElement.classList.toggle('ytdesktop-zen', zenMode);
        if (!document.getElementById(styleId)) {
            const style = document.createElement('style');
            style.id = styleId;
            style.textContent = css;
            (document.head || document.documentElement).appendChild(style);
        }

        // CSS automatically covers new SPA content. Only observe the head;
        // watching the entire video/comment DOM would cause unnecessary work.
        if (document.head && observedHead !== document.head) {
            headObserver?.disconnect();
            observedHead = document.head;
            headObserver = new MutationObserver(install);
            headObserver.observe(observedHead, { childList: true });
        }
        return true;
    }

    if (!install()) {
        const observer = new MutationObserver(() => {
            if (install()) observer.disconnect();
        });
        observer.observe(document, { childList: true, subtree: true });
    }
    document.addEventListener('DOMContentLoaded', install, { once: true });
    document.addEventListener('yt-navigate-finish', install);
    document.addEventListener('yt-page-data-updated', install);
    window.customElements?.whenDefined('ytd-app').then(() => synchronizeWebsiteTheme(true));

    let session;
    let retryTimer;
    let lastReport = '';
    let boundVideo;

    function watchId() {
        return location.pathname === '/watch' ? new URL(location.href).searchParams.get('v') : null;
    }

    function setZenMode(enabled) {
        const next = !!enabled && !!watchId();
        if (zenMode === next) return zenMode;
        zenMode = next;
        document.documentElement?.classList.toggle('ytdesktop-zen', zenMode);
        window.chrome?.webview?.postMessage('zen:state:' + (zenMode ? 'true' : 'false'));
        const resize = () => {
            try { document.getElementById('movie_player')?.setSize?.(); } catch { }
            window.dispatchEvent(new Event('resize'));
        };
        setTimeout(resize, 30);
        setTimeout(resize, 180);
        return zenMode;
    }

    function toggleZenMode() {
        return setZenMode(!zenMode);
    }

    // SponsorBlock helpers
    function sbColor(category) {
        switch (category) {
            case 'sponsor': return '#00d400';
            case 'selfpromo': return '#ffff00';
            case 'intro': return '#00ffff';
            case 'outro': return '#0202ed';
            default: return '#cc00ff';
        }
    }

    function clearSponsorBar() {
        document.querySelectorAll('.ytdesktop-sb-bar').forEach(el => el.remove());
    }

    function hideSponsorToast() {
        clearTimeout(sbState.toastTimer);
        document.querySelectorAll('.ytdesktop-sb-toast').forEach(el => el.remove());
    }

    function renderSponsorBar() {
        clearSponsorBar();
        if (!sbState.enabled || !sbState.segments.length || sbState.videoId !== watchId()) return;
        const player = document.getElementById('movie_player');
        const video = player?.querySelector('video');
        const progressBar = player?.querySelector('.ytp-progress-bar');
        const duration = video?.duration || player?.getDuration?.() || 0;
        if (!progressBar || !duration || !Number.isFinite(duration) || duration <= 0) return;

        const container = document.createElement('div');
        container.className = 'ytdesktop-sb-bar';
        for (const seg of sbState.segments) {
            const left = Math.max(0, Math.min(100, (seg.start / duration) * 100));
            const right = Math.max(left, Math.min(100, (seg.end / duration) * 100));
            const width = Math.max(0.35, right - left);
            const bar = document.createElement('div');
            bar.className = 'ytdesktop-sb-segment';
            bar.style.left = left + '%';
            bar.style.width = width + '%';
            bar.style.background = sbColor(seg.category);
            container.appendChild(bar);
        }
        progressBar.appendChild(container);
    }

    function showSponsorToast(segment) {
        hideSponsorToast();
        const player = document.getElementById('movie_player');
        if (!player) return;
        const toast = document.createElement('div');
        toast.className = 'ytdesktop-sb-toast';
        const text = document.createElement('span');
        text.textContent = '已跳过' + (segment.label || '赞助片段');
        const btn = document.createElement('button');
        btn.type = 'button';
        btn.textContent = '撤销 (Backspace)';
        btn.addEventListener('click', e => {
            e.stopPropagation();
            undoSponsorSkip();
        });
        toast.appendChild(text);
        toast.appendChild(btn);
        player.appendChild(toast);
        sbState.toastTimer = setTimeout(hideSponsorToast, 5500);
    }

    function undoSponsorSkip() {
        const seg = sbState.lastSkipped;
        if (!seg) return;
        sbState.lastSkipped = null;
        hideSponsorToast();
        const player = document.getElementById('movie_player');
        const video = player?.querySelector('video');
        try {
            if (typeof player?.seekTo === 'function') player.seekTo(seg.start, true);
            else if (video) video.currentTime = seg.start;
        } catch { }
    }

    function checkSponsorBlock() {
        if (!sbState.enabled || !sbState.segments.length || sbState.videoId !== watchId()) return;
        const player = document.getElementById('movie_player');
        if (!player || player.classList.contains('ad-showing') || player.classList.contains('ad-interrupting')) return;
        const video = player.querySelector('video');
        if (!video || video.paused) return;
        const t = video.currentTime;
        for (const seg of sbState.segments) {
            if (sbState.skipped.has(seg.uuid)) continue;
            if (t >= seg.start && t < seg.end - 0.4) {
                sbState.skipped.add(seg.uuid);
                sbState.lastSkipped = seg;
                try {
                    if (typeof player.seekTo === 'function') player.seekTo(seg.end, true);
                    else video.currentTime = seg.end;
                } catch { }
                showSponsorToast(seg);
                break;
            }
        }
    }

    function bindVideoEvents() {
        const video = document.querySelector('#movie_player video');
        if (!video || video === boundVideo) return;
        boundVideo = video;
        video.addEventListener('timeupdate', checkSponsorBlock);
        video.addEventListener('durationchange', renderSponsorBar);
        video.addEventListener('loadedmetadata', () => { renderSponsorBar(); report(); });
        video.addEventListener('playing', report);
    }

    function setSponsorBlockData(data) {
        if (!data) return;
        sbState.enabled = !!data.enabled;
        sbState.videoId = data.videoId || '';
        sbState.segments = Array.isArray(data.segments) ? data.segments : [];
        sbState.skipped = new Set();
        sbState.lastSkipped = null;
        hideSponsorToast();
        bindVideoEvents();
        renderSponsorBar();
    }

    function parseCodecName(mimeType) {
        if (typeof mimeType !== 'string') return '';
        const match = /codecs="([^"]+)"/i.exec(mimeType);
        if (!match) return '';
        const raw = match[1].split(',')[0].trim().toLowerCase();
        if (raw.startsWith('av01') || raw.startsWith('dav1')) return 'AV1';
        if (raw.startsWith('vp9') || raw.startsWith('vp09')) return 'VP9';
        if (raw.startsWith('avc1')) return 'H.264';
        if (raw.startsWith('hev1') || raw.startsWith('hvc1') || raw.startsWith('dvh1') || raw.startsWith('dvhe')) return 'HEVC';
        return raw.split('.')[0].toUpperCase();
    }

    function detectDynamicRange(format, qualityLabel) {
        const mime = typeof format?.mimeType === 'string' ? format.mimeType.toLowerCase() : '';
        const label = (format?.qualityLabel || qualityLabel || '').toString();
        if (/\b(dvh1|dvhe|dav1)\b/i.test(mime) || /dolby\s*vision/i.test(label)) return 'Dolby Vision';
        const transfer = (format?.colorInfo?.transferCharacteristics || '').toString().toUpperCase();
        if (transfer.includes('SMPTEST2084')) return 'HDR10';
        if (transfer.includes('ARIB_STD_B67')) return 'HLG';
        if (/\bHDR\b/i.test(label)) return 'HDR';
        return '';
    }

    function getStreamMetrics(player) {
        let fps = 0;
        let bitrate = 0;
        let codec = '';
        let hdr = '';
        try {
            const label = player?.getPlaybackQualityLabel?.() || '';
            const stats = player?.getVideoStats?.();
            const fmt = Number(stats?.fmt || 0);
            let match;
            if (fmt > 0) {
                const streaming = player?.getPlayerResponse?.()?.streamingData;
                const all = [
                    ...(Array.isArray(streaming?.adaptiveFormats) ? streaming.adaptiveFormats : []),
                    ...(Array.isArray(streaming?.formats) ? streaming.formats : [])
                ];
                match = all.find(f => Number(f?.itag) === fmt);
                if (match) {
                    fps = Number(match.fps || 0) || 0;
                    bitrate = Number(match.averageBitrate || match.bitrate || 0) || 0;
                    codec = parseCodecName(match.mimeType);
                }
            }
            hdr = detectDynamicRange(match, label);
            if (!fps) {
                const fpsMatch = /\d+p(\d+)/i.exec(label);
                if (fpsMatch) fps = Number(fpsMatch[1]) || 0;
            }
        } catch { }
        return { fps, bitrate, codec, hdr };
    }

    function playerState() {
        const player = document.getElementById('movie_player');
        let actual = '';
        try { actual = player?.getPlaybackQuality?.() || ''; } catch { }
        const metrics = getStreamMetrics(player);
        return {
            requested: preferences.quality,
            target: session?.target || '',
            actual,
            fps: metrics.fps,
            bitrate: metrics.bitrate,
            codec: metrics.codec,
            hdr: metrics.hdr,
            theater: document.querySelector('ytd-watch-flexy')?.hasAttribute('theater') || false,
            qualityApplied: session?.qualityDone || false,
            pending: !!session && !session.finished
        };
    }

    function report() {
        if (!watchId()) return;
        const value = JSON.stringify(playerState());
        if (value === lastReport) return;
        lastReport = value;
        window.chrome?.webview?.postMessage('player:state:' + value);
    }

    function apply(active) {
        if (session !== active || watchId() !== active.id) return;
        active.attempts++;
        bindVideoEvents();
        const player = document.getElementById('movie_player');
        const watch = document.querySelector('ytd-watch-flexy');
        let videoData;
        try { videoData = player?.getVideoData?.(); } catch { }
        const ready = player && watch && videoData?.video_id === active.id;
        const advertisement = player?.classList.contains('ad-showing') || player?.classList.contains('ad-interrupting');

        if (ready && !advertisement) {
            renderSponsorBar();
            if (!active.theaterDone && !document.fullscreenElement && !zenMode) {
                const enabled = watch.hasAttribute('theater');
                if (enabled === preferences.theater) active.theaterDone = true;
                else if (Date.now() - active.lastTheaterClick > 1500 && active.theaterClicks < 3) {
                    const button = player.querySelector('.ytp-size-button');
                    if (button) {
                        active.lastTheaterClick = Date.now();
                        active.theaterClicks++;
                        button.click();
                    }
                }
            }

            if (!active.qualityDone) {
                try {
                    const levels = player.getAvailableQualityLevels?.() || [];
                    const target = window.__ytDesktopQuality.chooseQuality(levels, preferences.quality);
                    if (target && (active.target !== target || !active.qualityRequested)) {
                        active.target = target;
                        if (typeof player.setPlaybackQualityRange === 'function') {
                            player.setPlaybackQualityRange(target, target);
                            player.setPlaybackQuality?.(target);
                            active.qualityRequested = true;
                        }
                    }
                    if (active.qualityRequested && (target === 'auto' || player.getPlaybackQuality?.() === target))
                        active.qualityDone = true;
                } catch { /* A new player/manifest may still be initializing. */ }
            }
        }

        active.finished = (active.qualityDone && active.theaterDone) || active.attempts >= 90;
        report();
        if (!active.finished) retryTimer = setTimeout(() => apply(active), 1000);
    }

    function start(force = false) {
        const id = watchId();
        if (!id) {
            clearTimeout(retryTimer);
            session = null;
            if (zenMode) setZenMode(false);
            clearSponsorBar();
            hideSponsorToast();
            resetHardSubState();
            return;
        }
        bindVideoEvents();
        const isNewVideo = session?.id !== id;
        if (!force && !isNewVideo) {
            report();
            renderSponsorBar();
            if (preferences.autoDisableCcOnHardSub && getAutoDisabledCc() && !hardSubState.userOverridden && !hardSubState.disabled) {
                scheduleAutoRestoreCc(id);
            }
            return;
        }
        clearTimeout(retryTimer);
        session = {
            id, attempts: 0, target: '', qualityRequested: false, qualityDone: false,
            theaterDone: false, theaterClicks: 0, lastTheaterClick: 0, finished: false
        };
        if (isNewVideo) {
            resetHardSubState(id);
            if (preferences.autoDisableCcOnHardSub && getAutoDisabledCc()) {
                scheduleAutoRestoreCc(id);
            }
        }
        if (isNewVideo && preferences.defaultZen) setZenMode(true);
        apply(session);
    }

    function setPreferences(value) {
        const allowed = ['highest', 'auto', 'hd2160', 'hd1440', 'hd1080', 'hd720'];
        if (!value || !allowed.includes(value.quality) || typeof value.theater !== 'boolean') return;
        const zenToggled = !!value.defaultZen !== preferences.defaultZen;
        preferences = {
            quality: value.quality,
            theater: value.theater,
            defaultZen: !!value.defaultZen,
            sponsorBlock: value.sponsorBlock !== false,
            cleanFeed: value.cleanFeed !== false,
            autoDisableCcOnHardSub: value.autoDisableCcOnHardSub !== false
        };
        sbState.enabled = preferences.sponsorBlock;
        if (!preferences.autoDisableCcOnHardSub) setAutoDisabledCc(false);
        document.documentElement?.classList.toggle('ytdesktop-clean-feed', !!preferences.cleanFeed);
        renderSponsorBar();
        if (!sbState.enabled) hideSponsorToast();
        if (zenToggled && watchId()) setZenMode(preferences.defaultZen);
        setTheme(value.theme);
        start(true);
    }

    function toggleStats() {
        const player = document.getElementById('movie_player') || document.getElementById('shorts-player');
        if (typeof player?.isVideoInfoVisible !== 'function' ||
            typeof player.showVideoInfo !== 'function' || typeof player.hideVideoInfo !== 'function')
            return { available: false };
        try {
            if (player.isVideoInfoVisible()) player.hideVideoInfo();
            else player.showVideoInfo();
            return { available: true, visible: !!player.isVideoInfoVisible() };
        } catch { return { available: false }; }
    }

    document.addEventListener('click', event => {
        if (!event.isTrusted) return;
        const btn = event.target?.closest?.('#movie_player .ytp-subtitles-button');
        if (!btn) return;
        // User manually toggled CC: stop auto-restoring and stop fighting them on this video.
        setAutoDisabledCc(false);
        if (hardSubState.disabled) hardSubState.userOverridden = true;
    }, true);

    window.addEventListener('keydown', event => {
        if (!event.isTrusted) return;
        const target = event.target;
        const typing = target && (target.tagName === 'INPUT' || target.tagName === 'TEXTAREA' || target.isContentEditable);
        if (!typing && !event.ctrlKey && !event.altKey && !event.metaKey && event.key?.toLowerCase() === 'c' && watchId()) {
            setAutoDisabledCc(false);
            if (hardSubState.disabled) hardSubState.userOverridden = true;
        }
        if (event.key === 'Escape' && zenMode && !document.fullscreenElement) {
            event.preventDefault();
            event.stopImmediatePropagation();
            setZenMode(false);
        } else if (event.key === 'Backspace' && !typing && sbState.lastSkipped) {
            event.preventDefault();
            event.stopImmediatePropagation();
            undoSponsorSkip();
        }
    }, true);

    window.__ytDesktopShell = Object.freeze({ setPreferences, getState: playerState, toggleStats, setZenMode, toggleZenMode });
    window.chrome?.webview?.addEventListener('message', event => {
        if (event.data?.type === 'ytdesktop:playback-preferences') setPreferences(event.data);
        else if (event.data?.type === 'ytdesktop:theme') setTheme(event.data.theme);
        else if (event.data?.type === 'ytdesktop:sponsorblock') setSponsorBlockData(event.data);
        else if (event.data?.type === 'ytdesktop:hardsub-detected') onHardSubDetected(event.data.videoId);
    });
    document.addEventListener('DOMContentLoaded', () => {
        if (zenMode) {
            document.documentElement?.classList.toggle('ytdesktop-zen', true);
            setTimeout(() => {
                try { document.getElementById('movie_player')?.setSize?.(); } catch { }
                window.dispatchEvent(new Event('resize'));
            }, 250);
        }
        start();
    }, { once: true });
    document.addEventListener('yt-navigate-finish', () => start());
    document.addEventListener('yt-page-data-updated', () => start());
    document.addEventListener('loadedmetadata', () => start(), true);
    document.addEventListener('resize', report, true);
    document.addEventListener('fullscreenchange', report);
    setInterval(() => { if (watchId()) report(); }, 2000);
    setInterval(() => { sampleHardSubtitleFrame(); }, 2500);
    start();
})();
