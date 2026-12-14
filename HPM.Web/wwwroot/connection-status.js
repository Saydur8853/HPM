(() => {
    'use strict';

    const content = document.getElementById('hpm-app-content');
    const status = document.getElementById('hpm-connection-status');
    const message = document.getElementById('hpm-connection-message');
    const retry = document.getElementById('hpm-connection-retry');
    let disconnected = true;
    let started = false;
    let rejected = false;
    let inFlight = false;
    let attempts = 0;
    let retryTimer;
    let hideTimer;
    const maxAttempts = 8;

    function show(state, text, action) {
        clearTimeout(hideTimer);
        if (isStaticPage()) {
            status.hidden = true;
            return;
        }
        status.hidden = false;
        status.dataset.state = state;
        message.textContent = text;
        retry.hidden = !action;
        retry.textContent = action || 'Retry';
    }

    // Static pages (sign-in) are plain HTML forms that post to the server; they never need the live connection.
    function isStaticPage() {
        return content.hasAttribute('data-hpm-static-page');
    }

    function lockActions(locked) {
        if (isStaticPage()) locked = false;
        disconnected = locked;
        document.body.toggleAttribute('data-hpm-disconnected', locked);
        content.setAttribute('aria-busy', String(locked));
        // Login's ordinary HTML inputs remain editable. Never persist credentials.
        // Other pages may have server-bound controls, so disable their interactions.
        content.inert = locked && !content.querySelector('.login-shell');
    }

    // Capture native form submits too (including Enter), not just Blazor clicks.
    function guardAction(event) {
        if (!disconnected || isStaticPage() || !content.contains(event.target)) return;
        if (event.type === 'submit' || event.target.closest('button, a, input[type="submit"], input[type="button"], [role="button"]')) {
            event.preventDefault();
            event.stopImmediatePropagation();
        }
    }
    document.addEventListener('click', guardAction, true);
    document.addEventListener('submit', guardAction, true);

    function connected() {
        const wasDisconnected = disconnected;
        clearTimeout(retryTimer);
        lockActions(false);
        rejected = false;
        attempts = 0;
        if (started && wasDisconnected) {
            show('connected', 'Connected');
            hideTimer = setTimeout(() => { status.hidden = true; }, 3000);
        } else if (!started) {
            status.hidden = true;
        }
    }

    function failed() {
        show('failed', navigator.onLine ? 'Unable to connect' : 'No internet connection', 'Retry');
    }

    async function reconnect() {
        if (!disconnected || inFlight || rejected || !started) return;
        clearTimeout(retryTimer);
        if (!navigator.onLine) {
            failed();
            return;
        }
        inFlight = true;
        attempts++;
        show('connecting', 'Reconnecting…');
        try {
            const restored = await Blazor.reconnect();
            if (restored) {
                connected();
            } else if (disconnected) {
                // The server no longer has this circuit. Refresh only on user action.
                rejected = true;
                show('failed', 'Session ended. Refresh to reconnect.', 'Refresh');
            }
        } catch {
            if (disconnected) {
                if (attempts < maxAttempts) {
                    retryTimer = setTimeout(reconnect, Math.min(1000 * attempts, 5000));
                } else {
                    failed();
                }
            }
        } finally {
            inFlight = false;
        }
    }

    function resume() {
        if (document.visibilityState !== 'visible' || !disconnected || rejected) return;
        attempts = 0;
        void reconnect();
    }
    document.addEventListener('visibilitychange', resume);
    window.addEventListener('online', resume);
    window.addEventListener('pageshow', resume);
    retry.addEventListener('click', () => {
        if (rejected || !started) {
            window.location.reload();
        } else {
            attempts = 0;
            void reconnect();
        }
    });

    lockActions(true);
    Blazor.start({
        circuit: {
            reconnectionHandler: {
                onConnectionDown: () => {
                    lockActions(true);
                    attempts = 0;
                    show('connecting', 'Reconnecting…');
                    void reconnect();
                },
                onConnectionUp: connected
            }
        }
    }).then(() => {
        connected();
        started = true;
    }).catch(() => {
        lockActions(true);
        show('failed', 'Unable to start connection', 'Refresh');
    });
})();
