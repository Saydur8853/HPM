// Run: node --test HPM.Web.Tests/connection-status.test.cjs
const { test } = require('node:test');
const assert = require('node:assert/strict');
const vm = require('node:vm');
const fs = require('node:fs');
const path = require('node:path');
const source = fs.readFileSync(path.join(__dirname, '../HPM.Web/wwwroot/connection-status.js'), 'utf8');

async function setup(login = true, startFails = false) {
    const events = {}, nodes = {}, timers = new Map();
    for (const id of ['hpm-app-content', 'hpm-connection-status', 'hpm-connection-message', 'hpm-connection-retry']) {
        nodes[id] = {
            dataset: {}, setAttribute() {},
            querySelector: () => login ? {} : null,
            contains: target => target.inside,
            addEventListener(name, fn) { this[name] = fn; }
        };
    }
    const body = { toggleAttribute(name, value) { this.locked = value; } };
    const navigator = { onLine: true };
    let handler, calls = 0, reloads = 0, restore = async () => true;
    vm.runInNewContext(source, {
        document: { body, visibilityState: 'visible', getElementById: id => nodes[id], addEventListener: (n, f) => { events[n] = f; } },
        window: { addEventListener: (n, f) => { events[n] = f; }, location: { reload: () => { reloads++; } } },
        navigator,
        Blazor: {
            start(options) { handler = options.circuit.reconnectionHandler; return startFails ? Promise.reject(Error('start')) : Promise.resolve(); },
            reconnect() { calls++; return restore(); }
        },
        setTimeout(fn, delay) { const key = {}; timers.set(key, { fn, delay }); return key; },
        clearTimeout(key) { timers.delete(key); }
    });
    const flush = async () => { for (let i = 0; i < 6; i++) await Promise.resolve(); };
    await flush();
    return { nodes, body, navigator, handler, events, timers, flush,
        status: nodes['hpm-connection-status'], retry: nodes['hpm-connection-retry'], content: nodes['hpm-app-content'],
        restore(fn) { restore = fn; }, get calls() { return calls; }, get reloads() { return reloads; } };
}

test('reconnect unlocks actions and briefly shows success', async () => {
    const h = await setup();
    assert.equal(h.status.hidden, true);
    h.handler.onConnectionDown();
    assert.equal(h.body.locked, true);
    await h.flush();
    assert.equal(h.body.locked, false);
    assert.equal(h.status.dataset.state, 'connected');
    const timer = [...h.timers.values()].find(t => t.delay === 3000);
    assert.ok(timer);
    timer.fn();
    assert.equal(h.status.hidden, true);
});

test('offline login permits text entry but blocks buttons and native submits', async () => {
    const h = await setup();
    h.navigator.onLine = false;
    h.handler.onConnectionDown();
    assert.equal(h.content.inert, false);
    assert.equal(h.calls, 0);
    for (const type of ['click', 'submit']) {
        let blocked = false;
        h.events[type]({ type, target: { inside: true, closest: () => ({}) }, preventDefault() { blocked = true; }, stopImmediatePropagation() {} });
        assert.equal(blocked, true);
    }
    h.events.click({ type: 'click', target: { inside: true, closest: () => null }, preventDefault() { assert.fail('text entry blocked'); } });
    h.navigator.onLine = true;
    h.events.online();
    await h.flush();
    assert.equal(h.body.locked, false);
});

test('server-bound pages are inert while disconnected', async () => {
    const h = await setup(false);
    h.navigator.onLine = false;
    h.handler.onConnectionDown();
    assert.equal(h.content.inert, true);
    h.navigator.onLine = true;
    h.events.online();
    await h.flush();
    assert.equal(h.content.inert, false);
});

test('foreground reconnect cancels backoff and avoids overlapping attempts', async () => {
    const h = await setup();
    h.restore(async () => { throw Error('network'); });
    h.handler.onConnectionDown();
    await h.flush();
    assert.equal(h.timers.size, 1);
    let finish;
    h.restore(() => new Promise(resolve => { finish = resolve; }));
    h.events.visibilitychange();
    h.events.online();
    assert.equal(h.calls, 2);
    assert.equal(h.timers.size, 0);
    finish(true);
    await h.flush();
    assert.equal(h.status.dataset.state, 'connected');
});

test('retry limit offers manual retry', async () => {
    const h = await setup();
    h.restore(async () => { throw Error('network'); });
    h.handler.onConnectionDown();
    await h.flush();
    for (let i = 1; i < 8; i++) {
        const [key, timer] = [...h.timers][0];
        h.timers.delete(key);
        timer.fn();
        await h.flush();
    }
    assert.equal(h.calls, 8);
    assert.equal(h.retry.hidden, false);
    assert.equal(h.status.dataset.state, 'failed');
    assert.equal(h.reloads, 0);
    h.restore(async () => true);
    h.retry.click();
    await h.flush();
    assert.equal(h.body.locked, false);
});

test('expired circuit requires explicit refresh', async () => {
    const h = await setup();
    h.restore(async () => false);
    h.handler.onConnectionDown();
    await h.flush();
    assert.equal(h.retry.textContent, 'Refresh');
    h.events.visibilitychange();
    assert.equal(h.calls, 1);
    assert.equal(h.reloads, 0);
    h.retry.click();
    assert.equal(h.reloads, 1);
});

test('startup failure keeps actions blocked and allows refresh', async () => {
    const h = await setup(true, true);
    assert.equal(h.body.locked, true);
    assert.equal(h.retry.textContent, 'Refresh');
    h.retry.click();
    assert.equal(h.reloads, 1);
});
