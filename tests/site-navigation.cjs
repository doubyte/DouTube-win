const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const source = fs.readFileSync(path.join(__dirname, '../src/DouTube/Web/SiteNavigation.js'), 'utf8');
let passed = 0;
function check(name, run) { run(); console.log('PASS: ' + name); passed++; }
function page(hostname = 'www.youtube.com') {
    const events = new Map();
    const clicks = [];
    const messages = [];
    const timers = new Map();
    let timerId = 0;
    let now = 0;
    const links = ['/', '/shorts', '/feed/subscriptions', '/feed/history', '/playlist?list=WL', '/playlist?list=LL', '/feed/playlists'].map(route => ({
        href: 'https://' + hostname + route,
        click() { clicks.push(route); }
    }));
    const context = {
        URL, performance: { now: () => now },
        setTimeout: callback => { timers.set(++timerId, callback); return timerId; },
        clearTimeout: id => timers.delete(id),
        location: { hostname, origin: 'https://' + hostname, href: 'https://' + hostname + '/' },
        chrome: { webview: { postMessage: message => messages.push(JSON.parse(message.slice(17))) } },
        document: {
            querySelectorAll: () => links,
            addEventListener: (name, listener) => events.set(name, listener)
        }
    };
    context.window = context;
    context.top = context;
    vm.createContext(context);
    vm.runInContext(source, context);
    return { context, links, clicks, messages,
        navigate: value => context.__ytDesktopNavigation?.navigate(value),
        finish: elapsed => { now += elapsed; events.get('yt-navigate-finish')?.(); },
        fail: () => events.get('yt-navigate-error')?.(),
        timeout: () => { for (const callback of [...timers.values()]) callback(); }
    };
}
check('Home reuses the site link even when already at Home', () => {
    const site = page();
    assert.equal(site.navigate('https://www.youtube.com/'), true);
    assert.deepEqual(site.clicks, ['/']);
    assert.equal(site.messages[0].phase, 'start');
    site.finish(750);
    assert.equal(site.messages.at(-1).durationMs, 750);
    assert.equal(site.messages.at(-1).phase, 'complete');
});
check('Repeated clicks share the pending refresh and become usable again after completion', () => {
    const site = page();
    site.navigate('/'); site.navigate('/');
    assert.equal(site.clicks.length, 1);
    site.finish(1000); site.navigate('/');
    assert.equal(site.clicks.length, 2);
});
check('A different sidebar destination can replace an in-flight navigation', () => {
    const site = page();
    site.navigate('/'); site.navigate('/shorts');
    assert.deepEqual(site.clicks, ['/', '/shorts']);
});
check('Missing site navigation links request the native fallback', () => {
    const site = page(); site.links.length = 0;
    assert.equal(site.navigate('/'), false);
    assert.equal(site.messages.length, 0);
});
check('Navigation errors and timeouts allow a fresh retry', () => {
    const site = page();
    site.navigate('/'); site.fail();
    assert.equal(site.messages.at(-1).phase, 'error');
    site.navigate('/'); site.timeout();
    assert.equal(site.messages.at(-1).phase, 'error');
    site.navigate('/');
    assert.equal(site.clicks.length, 3);
});
check('Accounts and arbitrary destinations never use the sidebar router', () => {
    const site = page();
    for (const url of ['https://evil.example/', 'https://www.youtube.com.evil.example/', 'https://evil@www.youtube.com/', 'https://www.youtube.com:8443/', 'http://www.youtube.com/', 'javascript:alert(1)', 'https://accounts.google.com/', '/account', '/?extra=1', '/#hash'])
        assert.equal(site.navigate(url), false, url);
    assert.equal(site.clicks.length, 0);
});
check('Watch Later, Liked, and Playlists routes use the sidebar router', () => {
    const site = page();
    for (const route of ['/playlist?list=WL', '/playlist?list=LL', '/feed/playlists']) {
        assert.equal(site.navigate('https://www.youtube.com' + route), true, route);
        site.finish(100);
    }
    assert.deepEqual(site.clicks, ['/playlist?list=WL', '/playlist?list=LL', '/feed/playlists']);
});
check('Authentication documents never receive the YouTube router', () => {
    assert.equal(page('accounts.google.com').context.__ytDesktopNavigation, undefined);
});
console.log(passed + ' site navigation checks passed.');
