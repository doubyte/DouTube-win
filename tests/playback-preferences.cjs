const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const webRoot = path.join(__dirname, '..', 'src', 'YouTubeDesktop', 'Web');
const helpers = require(path.join(webRoot, 'PlaybackPreferences.js'));
const { chooseQuality } = helpers;
let passed = 0;
function check(name, callback) {
    callback();
    console.log(`PASS: ${name}`);
    passed++;
}

check('Highest uses actual resolution rather than manifest order', () => {
    assert.equal(chooseQuality(['hd720', 'tiny', 'hd2160', 'hd1080'], 'highest'), 'hd2160');
});
check('Unsupported target falls back to a lower available resolution', () => {
    assert.equal(chooseQuality(['hd2160', 'hd720', 'medium'], 'hd1080'), 'hd720');
});
check('Sparse low resolution video still has a valid fallback', () => {
    assert.equal(chooseQuality(['large', 'medium'], 'hd720'), 'large');
});
check('Unknown and duplicate levels do not hide the highest level', () => {
    assert.equal(chooseQuality(['default', 'hd1080', 'hd4320', 'hd1080', null], 'highest'), 'hd4320');
});
check('Wait for manifest instead of claiming an unavailable quality', () => {
    assert.equal(chooseQuality([], 'highest'), null);
});
check('Automatic preference does not require a manifest', () => {
    assert.equal(chooseQuality([], 'auto'), 'auto');
});

function browser(preferences = { quality: 'highest', theater: true }, options = {}) {
    const listeners = new Map();
    const timers = new Map();
    const styles = new Map();
    const attributes = new Set();
    const styleProperties = new Map();
    const messageListeners = [];
    const observers = [];
    const calls = [];
    const themeActions = [];
    const root = {
        classList: { add() {} },
        hasAttribute: name => attributes.has(name),
        toggleAttribute: (name, enabled) => enabled ? attributes.add(name) : attributes.delete(name),
        style: { setProperty: (name, value) => styleProperties.set(name, value) }
    };
    const systemColorScheme = {
        matches: options.systemDark || false,
        addEventListener: (_, callback) => { systemColorScheme.onChange = callback; }
    };
    let timerId = 0;
    let theater = false;
    let actual = 'medium';
    let statsVisible = false;
    let ad = options.ad || false;
    let videoId = 'first-video';
    let levels = ['hd720', 'hd2160', 'medium'];
    const watch = { hasAttribute: name => name === 'theater' && theater };
    const app = { dispatchEvent: event => themeActions.push(event.detail.actionName) };
    const player = {
        getVideoData: () => ({ video_id: videoId }),
        getAvailableQualityLevels: () => levels,
        getPlaybackQuality: () => actual,
        isVideoInfoVisible: () => statsVisible,
        showVideoInfo: () => { statsVisible = true; },
        hideVideoInfo: () => { statsVisible = false; },
        setPlaybackQualityRange: (minimum, maximum) => {
            calls.push(['quality', minimum, maximum]);
            actual = minimum === 'auto' ? 'hd720' : minimum;
        },
        setPlaybackQuality: () => {},
        querySelector: () => ({ click: () => { calls.push(['theater']); theater = !theater; } }),
        classList: { contains: name => name === 'ad-showing' && ad }
    };
    if (options.delayedApi) delete player.setPlaybackQualityRange;
    const context = {
        URL, console,
        CustomEvent: class { constructor(type, options) { this.type = type; this.detail = options.detail; } },
        Date: { now: () => 10000 },
        location: { hostname: 'www.youtube.com', pathname: '/watch', href: 'https://www.youtube.com/watch?v=first-video' },
        document: {
            documentElement: root,
            head: { appendChild: style => styles.set(style.id, style) },
            getElementById: id => id === 'movie_player' ? player : styles.get(id),
            createElement: () => ({}),
            querySelector: selector => selector === 'ytd-app' ? app : watch,
            addEventListener: (name, callback) => {
                if (!listeners.has(name)) listeners.set(name, []);
                listeners.get(name).push(callback);
            }
        },
        chrome: { webview: { postMessage() {}, addEventListener: (_, callback) => messageListeners.push(callback) } },
        matchMedia: () => systemColorScheme,
        MutationObserver: class {
            constructor(callback) { this.callback = callback; observers.push(this); }
            observe(target) { this.target = target; }
            disconnect() { this.target = null; }
        },
        setTimeout: callback => { timers.set(++timerId, callback); return timerId; },
        clearTimeout: id => timers.delete(id)
    };
    context.window = context;
    context.top = context;
    vm.createContext(context);
    vm.runInContext(fs.readFileSync(path.join(webRoot, 'PlaybackPreferences.js'), 'utf8'), context);
    vm.runInContext(fs.readFileSync(path.join(webRoot, 'YouTubeShell.js'), 'utf8')
        .replace('__YTDESKTOP_PREFERENCES__', JSON.stringify(preferences)), context);
    return {
        context, player, calls, root, themeActions,
        colorScheme: () => styleProperties.get('color-scheme'),
        sendTheme: theme => messageListeners.forEach(callback => callback({ data: { type: 'ytdesktop:theme', theme } })),
        siteChangesTheme: dark => {
            root.toggleAttribute('dark', dark);
            observers.filter(observer => observer.target === root).forEach(observer => observer.callback());
        },
        systemChangesTheme: dark => { systemColorScheme.matches = dark; systemColorScheme.onChange(); },
        state: () => context.__ytDesktopShell.getState(),
        emit: name => (listeners.get(name) || []).forEach(callback => callback()),
        tick: () => {
            const callbacks = [...timers.values()];
            timers.clear();
            callbacks.forEach(callback => callback());
        },
        manuallyChange: () => { actual = 'small'; theater = false; },
        endAd: () => { ad = false; },
        navigate: () => {
            videoId = 'second-video'; levels = ['large', 'hd1080', 'hd720'];
            context.location.href = 'https://www.youtube.com/watch?v=second-video';
        }
    };
}

check('Initial preferences reach the actual player controls', () => {
    const page = browser();
    page.tick();
    assert.equal(page.state().actual, 'hd2160');
    assert.equal(page.state().theater, true);
    assert.equal(page.state().qualityApplied, true);
});
check('Stats button opens and closes the player overlay without changing playback preferences', () => {
    const page = browser(); page.tick();
    const before = page.calls.length;
    assert.equal(page.context.__ytDesktopShell.toggleStats().visible, true);
    assert.equal(page.player.isVideoInfoVisible(), true);
    assert.equal(page.context.__ytDesktopShell.toggleStats().visible, false);
    assert.equal(page.player.isVideoInfoVisible(), false);
    assert.equal(page.calls.length, before);
});
check('Stats button reads the actual overlay state after the player menu changes it', () => {
    const page = browser();
    page.player.showVideoInfo();
    assert.equal(page.context.__ytDesktopShell.toggleStats().visible, false);
    page.player.hideVideoInfo();
    assert.equal(page.context.__ytDesktopShell.toggleStats().visible, true);
});
check('Missing stats API is reported without throwing or changing the player', () => {
    const page = browser();
    delete page.player.showVideoInfo;
    assert.equal(page.context.__ytDesktopShell.toggleStats().available, false);
    assert.equal(page.player.isVideoInfoVisible(), false);
});
check('Later metadata events respect a manual change on the same video', () => {
    const page = browser(); page.tick(); page.manuallyChange();
    const before = page.calls.length;
    page.emit('loadedmetadata');
    assert.equal(page.calls.length, before);
    assert.equal(page.state().actual, 'small');
    assert.equal(page.state().theater, false);
});
check('SPA next video receives defaults again', () => {
    const page = browser(); page.tick(); page.manuallyChange(); page.navigate();
    page.emit('yt-navigate-finish'); page.tick();
    assert.equal(page.state().actual, 'hd1080');
    assert.equal(page.state().theater, true);
});
check('Saving preferences applies to the current video without a reload', () => {
    const page = browser(); page.tick();
    page.context.__ytDesktopShell.setPreferences({ quality: 'hd720', theater: false }); page.tick();
    assert.equal(page.state().actual, 'hd720');
    assert.equal(page.state().theater, false);
});
check('Video defaults wait for an advertisement to finish', () => {
    const page = browser(undefined, { ad: true });
    assert.equal(page.calls.length, 0);
    page.endAd(); page.tick(); page.tick();
    assert.equal(page.state().actual, 'hd2160');
});
check('A player API that initializes later is retried', () => {
    const page = browser(undefined, { delayedApi: true });
    assert.equal(page.state().qualityApplied, false);
    page.player.setPlaybackQualityRange = () => {};
    page.player.getPlaybackQuality = () => 'hd2160';
    page.tick();
    assert.equal(page.state().qualityApplied, true);
});
check('Dark app preference overrides a light website at document creation', () => {
    const page = browser({ quality: 'highest', theater: true, theme: 'Dark' });
    assert.equal(page.root.hasAttribute('dark'), true);
    assert.equal(page.colorScheme(), 'dark');
});
check('Theme messages change the current page without reapplying playback preferences', () => {
    const page = browser(); page.tick();
    const before = page.calls.length;
    page.sendTheme('Light');
    assert.equal(page.root.hasAttribute('dark'), false);
    assert.equal(page.colorScheme(), 'light');
    assert.equal(page.calls.length, before);
});
check('SPA page updates do not repeat an unchanged Appearance action', () => {
    const page = browser();
    const before = page.themeActions.length;
    page.emit('yt-page-data-updated');
    page.emit('yt-navigate-finish');
    page.emit('yt-page-data-updated');
    assert.equal(page.themeActions.length, before);
});
check('YouTube cannot restore a conflicting saved website theme', () => {
    const page = browser();
    page.siteChangesTheme(false);
    assert.equal(page.root.hasAttribute('dark'), true);
});
check('Follow-system mode responds to both system theme directions', () => {
    const page = browser({ quality: 'highest', theater: true, theme: 'Default' });
    assert.equal(page.root.hasAttribute('dark'), false);
    page.systemChangesTheme(true);
    assert.equal(page.root.hasAttribute('dark'), true);
    page.systemChangesTheme(false);
    assert.equal(page.root.hasAttribute('dark'), false);
});
check('Explicit app theme remains stable when the system theme changes', () => {
    const page = browser({ quality: 'highest', theater: true, theme: 'Light' });
    page.systemChangesTheme(true);
    assert.equal(page.root.hasAttribute('dark'), false);
});
check('YouTube components receive the matching Appearance action', () => {
    const page = browser();
    assert.equal(page.themeActions.at(-1), 'yt-signal-action-toggle-dark-theme-on');
    page.sendTheme('Light');
    assert.equal(page.themeActions.at(-1), 'yt-signal-action-toggle-dark-theme-off');
    page.sendTheme('Default');
    assert.equal(page.themeActions.at(-1), 'yt-signal-action-toggle-dark-theme-device');
});
console.log(`${passed} player and theme checks passed.`);
