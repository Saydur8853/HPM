window.hpm = {
    updateFavicon: function (href) {
        if (!href) return;
        try {
            var existingLink = document.getElementById('app-favicon') || document.querySelector("link[rel*='icon']");
            var newLink = document.createElement('link');
            newLink.id = 'app-favicon';
            newLink.rel = 'icon';
            newLink.href = href;
            if (existingLink && existingLink.parentNode) {
                existingLink.parentNode.replaceChild(newLink, existingLink);
            } else {
                document.head.appendChild(newLink);
            }
        } catch (e) {
            console.error('Failed to update favicon:', e);
        }
    },

    _activeWebcamStream: null,

    startWebcam: async function (videoElementId) {
        try {
            var video = document.getElementById(videoElementId);
            if (!video) {
                // Allow Blazor conditional DOM render up to 2 seconds
                for (var i = 0; i < 20; i++) {
                    await new Promise(function(resolve) { setTimeout(resolve, 100); });
                    video = document.getElementById(videoElementId);
                    if (video) break;
                }
            }
            if (!video) return { success: false, error: 'Video element not found.' };
            if (!navigator.mediaDevices || !navigator.mediaDevices.getUserMedia) {
                return { success: false, error: 'Camera access is not supported by your browser or environment.' };
            }
            if (window.hpm._activeWebcamStream) {
                window.hpm.stopWebcam(videoElementId);
            }
            var stream = await navigator.mediaDevices.getUserMedia({
                video: {
                    width: { ideal: 640 },
                    height: { ideal: 640 },
                    facingMode: 'user'
                },
                audio: false
            });
            window.hpm._activeWebcamStream = stream;
            video.srcObject = stream;
            try {
                await video.play();
            } catch (playErr) {
                console.warn('video.play() warning:', playErr);
            }

            // Ensure video width & height metadata are ready before declaring success
            await new Promise(function (resolve) {
                if (video.videoWidth > 0 && video.videoHeight > 0) {
                    return resolve();
                }
                var maxWait = 25; // 2.5s
                var timer = setInterval(function () {
                    maxWait--;
                    if ((video.videoWidth > 0 && video.videoHeight > 0) || maxWait <= 0) {
                        clearInterval(timer);
                        resolve();
                    }
                }, 100);
            });

            return { success: true };
        } catch (err) {
            console.error('Camera access error:', err);
            return { success: false, error: err.message || 'Camera permission denied or camera unavailable.' };
        }
    },

    captureWebcam: async function (videoElementId, maxDim) {
        try {
            maxDim = maxDim || 360;
            var video = document.getElementById(videoElementId);
            if (!video) {
                return { success: false, error: 'Video element not found.' };
            }

            // If dimensions are not ready, wait briefly for frame to arrive
            if (!video.videoWidth || !video.videoHeight) {
                await new Promise(function (resolve) {
                    var waitCount = 20; // 2s
                    var interval = setInterval(function () {
                        waitCount--;
                        if ((video.videoWidth > 0 && video.videoHeight > 0) || waitCount <= 0) {
                            clearInterval(interval);
                            resolve();
                        }
                    }, 100);
                });
            }

            if (!video.videoWidth || !video.videoHeight) {
                return { success: false, error: 'Video stream is not ready yet. Please wait a moment.' };
            }

            var canvas = document.createElement('canvas');
            var vw = video.videoWidth;
            var vh = video.videoHeight;
            var minDim = Math.min(vw, vh);
            var sx = (vw - minDim) / 2;
            var sy = (vh - minDim) / 2;

            var targetDim = Math.min(minDim, maxDim);
            canvas.width = targetDim;
            canvas.height = targetDim;
            var ctx = canvas.getContext('2d');
            ctx.drawImage(video, sx, sy, minDim, minDim, 0, 0, targetDim, targetDim);
            var dataUrl = canvas.toDataURL('image/jpeg', 0.82);
            window.hpm.stopWebcam(videoElementId);
            return { success: true, dataUrl: dataUrl };
        } catch (err) {
            console.error('Webcam capture error:', err);
            return { success: false, error: err.message || 'Failed to capture frame.' };
        }
    },

    stopWebcam: function (videoElementId) {
        try {
            if (window.hpm._activeWebcamStream) {
                window.hpm._activeWebcamStream.getTracks().forEach(function (track) {
                    try { track.stop(); } catch (e) {}
                });
                window.hpm._activeWebcamStream = null;
            }
            var video = document.getElementById(videoElementId);
            if (video) {
                video.srcObject = null;
            }
            return true;
        } catch (err) {
            return false;
        }
    },

    rememberPublishDependency: function (url, target, message) {
        const destination = new URL(url, window.location.href);
        if (destination.origin !== window.location.origin) return;
        try { sessionStorage.setItem('hpm.publishDependency', JSON.stringify({
            url: destination.pathname + destination.search, target, message, expires: Date.now() + 120000
        })); } catch (_) { /* Navigation remains available if browser storage is disabled. */ }
    },
    takePublishDependency: function () {
        try {
            const value = JSON.parse(sessionStorage.getItem('hpm.publishDependency') || 'null');
            if (!value) return null;
            if (value.expires < Date.now()) { sessionStorage.removeItem('hpm.publishDependency'); return null; }
            if (value.url !== location.pathname + location.search) return null;
            sessionStorage.removeItem('hpm.publishDependency');
            return { target: value.target, message: value.message };
        } catch (_) { return null; }
    },
    // Result entry department sheet: bring one test's section to the top and put the cursor in its first empty result box.
    scrollToSection: function (id) {
        const section = document.getElementById(id);
        if (!section) return;
        section.scrollIntoView({ behavior: matchMedia('(prefers-reduced-motion: reduce)').matches ? 'instant' : 'smooth', block: 'start' });
        const inputs = [...section.querySelectorAll('input[type="text"]:not([disabled]):not([readonly])')];
        const target = inputs.find(x => !x.value) || inputs[0];
        if (target) target.focus({ preventScroll: true });
    },
    revealDependency: function (id) {
        const reveal = () => {
            const element = document.getElementById(id);
            if (!element) return false;
            element.classList.remove('publish-dependency-attention');
            void element.offsetWidth;
            element.classList.add('publish-dependency-attention');
            element.scrollIntoView({ behavior: matchMedia('(prefers-reduced-motion: reduce)').matches ? 'instant' : 'smooth', block: 'center' });
            element.focus({ preventScroll: true });
            setTimeout(() => element.classList.remove('publish-dependency-attention'), 6000);
            return true;
        };
        if (reveal()) return;
        const observer = new MutationObserver(() => { if (reveal()) observer.disconnect(); });
        observer.observe(document.body, { childList: true, subtree: true });
        setTimeout(() => observer.disconnect(), 10000);
    },
    focusElementById: function (id) {
        const el = document.getElementById(id);
        if (el) {
            el.focus();
            if (el.select && typeof el.select === 'function') {
                el.select();
            }
        }
    },

    // Styled replacement for window.confirm. Returns a Promise<bool>, which Blazor's
    // InvokeAsync<bool>("hpm.confirm", msg) awaits, so existing callers need no change.
    // Optional options: { title, okText, cancelText, variant: 'danger' | 'warning' | 'info' }.
    _confirmQueue: Promise.resolve(),
    confirm: function (message, options) {
        const run = () => window.hpm._showConfirm(String(message || ''), options || {});
        const result = window.hpm._confirmQueue.then(run, run);
        window.hpm._confirmQueue = result.catch(() => false);
        return result;
    },
    _showConfirm: function (message, options) {
        return new Promise((resolve) => {
            // Detect Bangla letters, not every character in the Bengali Unicode block.
            // The Taka sign (৳) appears in otherwise-English money messages and must not
            // switch the confirmation dialog chrome to Bangla.
            const bangla = /[ঀ-ৢৰ-ৱ]/.test(message);
            const lower = message.toLowerCase();
            const variant = options.variant
                || (/\b(delete|remove|discard|cancel|void|reverse|lost)\b|মুছ|বাতিল/.test(lower) ? 'danger' : 'warning');
            const title = options.title
                || (variant === 'danger' ? (bangla ? 'আপনি কি নিশ্চিত?' : 'Are you sure?') : (bangla ? 'নিশ্চিত করুন' : 'Please confirm'));
            const okText = options.okText || (bangla ? 'হ্যাঁ, নিশ্চিত' : (variant === 'danger' ? 'Yes, continue' : 'Yes, confirm'));
            const cancelText = options.cancelText || (bangla ? 'বাতিল' : 'Cancel');

            const previousFocus = document.activeElement;
            const backdrop = document.createElement('div');
            backdrop.className = 'hpm-confirm-backdrop';
            backdrop.innerHTML =
                '<div class="hpm-confirm-dialog hpm-confirm-' + variant + '" role="alertdialog" aria-modal="true"' +
                ' aria-labelledby="hpm-confirm-title" aria-describedby="hpm-confirm-message">' +
                '<div class="hpm-confirm-icon" aria-hidden="true">' + (variant === 'info' ? 'i' : '!') + '</div>' +
                '<div class="hpm-confirm-content">' +
                '<h3 id="hpm-confirm-title"></h3><p id="hpm-confirm-message"></p>' +
                '<div class="hpm-confirm-buttons">' +
                '<button type="button" class="btn btn-secondary hpm-confirm-cancel"></button>' +
                '<button type="button" class="btn hpm-confirm-ok"></button>' +
                '</div></div></div>';
            // textContent: messages carry patient names and other user-typed text.
            backdrop.querySelector('#hpm-confirm-title').textContent = title;
            backdrop.querySelector('#hpm-confirm-message').textContent = message;
            const okBtn = backdrop.querySelector('.hpm-confirm-ok');
            const cancelBtn = backdrop.querySelector('.hpm-confirm-cancel');
            okBtn.textContent = okText;
            cancelBtn.textContent = cancelText;

            let done = false;
            const close = (value) => {
                if (done) return;
                done = true;
                window.removeEventListener('keydown', onKey, true);
                backdrop.classList.add('is-closing');
                setTimeout(() => backdrop.remove(), 120);
                if (previousFocus && previousFocus.focus && document.contains(previousFocus)) {
                    try { previousFocus.focus(); } catch (e) { }
                }
                resolve(value);
            };
            // Window capture runs before the pages' document-level shortcut handlers, so Esc/Enter
            // here never also clear the form or close the modal underneath.
            const onKey = (e) => {
                if (e.key === 'Escape') { e.preventDefault(); e.stopImmediatePropagation(); close(false); return; }
                if (e.key === 'Enter') {
                    e.preventDefault(); e.stopImmediatePropagation();
                    close(document.activeElement !== cancelBtn);
                    return;
                }
                if (e.key === 'Tab') {
                    e.preventDefault(); e.stopImmediatePropagation();
                    (document.activeElement === okBtn ? cancelBtn : okBtn).focus();
                    return;
                }
                // Keep other shortcuts (Ctrl+S etc.) away from the page while the dialog is open.
                e.stopImmediatePropagation();
            };
            okBtn.addEventListener('click', () => close(true));
            cancelBtn.addEventListener('click', () => close(false));
            backdrop.addEventListener('mousedown', (e) => { if (e.target === backdrop) close(false); });
            window.addEventListener('keydown', onKey, true);

            document.body.appendChild(backdrop);
            // Losing typed data or deleting is the risky choice: start on Cancel for those.
            (variant === 'danger' ? cancelBtn : okBtn).focus();
        });
    },
    prompt: function (message) {
        // No pre-filled text: a reason must actually be typed (audit trail).
        return window.prompt(message, '');
    },
    clickElementById: function (id) {
        const el = document.getElementById(id);
        if (el && !el.disabled) el.click();
    },

    attachPatientShortcuts: function (dotNetRef) {
        this.detachPatientShortcuts();
        this._patientShortcutRef = dotNetRef;
        this._patientShortcutHandler = (event) => {
            let action = null;
            const key = String(event.key || '').toLowerCase();

            if ((event.ctrlKey || event.metaKey) && key === 's') action = 'save';
            else if ((event.ctrlKey || event.metaKey) && key === 'u') action = 'update';
            else if ((event.ctrlKey || event.metaKey) && key === 'p') action = 'print';
            // New patient: Alt+N (browsers reserve Ctrl+N for a new window and never pass it to the page).
            else if (event.altKey && !event.ctrlKey && !event.metaKey && event.code === 'KeyN') action = 'new';
            else if (key === 'escape') action = 'clear';

            if (!action) return;
            event.preventDefault();
            event.stopPropagation();
            // Commit the field being typed in (its change event) before saving / updating.
            if ((action === 'save' || action === 'update') && document.activeElement && document.activeElement.blur) {
                document.activeElement.blur();
            }
            dotNetRef.invokeMethodAsync('HandlePatientShortcut', action).catch(() => {});
        };
        document.addEventListener('keydown', this._patientShortcutHandler, true);

        this._patientClickListener = (event) => {
            const idDropdown = document.querySelector('.id-dropdown');
            const phoneDropdown = document.querySelector('.phone-dropdown');
            if (!idDropdown && !phoneDropdown) return;

            const target = event.target instanceof Element ? event.target : (event.target ? event.target.parentElement : null);
            const inIdCombo = !!(target && target.closest && target.closest('.id-search-combo'));
            const inPhoneCombo = !!(target && target.closest && target.closest('.phone-search-combo'));

            if (inIdCombo && idDropdown) idDropdown.style.display = '';
            if (inPhoneCombo && phoneDropdown) phoneDropdown.style.display = '';

            const outsideId = !!(idDropdown && !inIdCombo);
            const outsidePhone = !!(phoneDropdown && !inPhoneCombo);

            if (outsideId || outsidePhone) {
                if (outsideId && idDropdown) idDropdown.style.display = 'none';
                if (outsidePhone && phoneDropdown) phoneDropdown.style.display = 'none';

                if (dotNetRef) {
                    dotNetRef.invokeMethodAsync('HandlePatientClickOutside', outsideId, outsidePhone).catch(() => {});
                }
            }
        };
        document.addEventListener('pointerdown', this._patientClickListener, true);
    },

    scrollGuideTo: function (containerId, sectionId) {
        const box = document.getElementById(containerId);
        const target = document.getElementById(sectionId);
        if (!box || !target) return;
        box.scrollTo({ top: target.offsetTop - 8, behavior: 'smooth' });
    },

    detachPatientShortcuts: function () {
        if (this._patientShortcutHandler) {
            document.removeEventListener('keydown', this._patientShortcutHandler, true);
        }
        if (this._patientClickListener) {
            document.removeEventListener('pointerdown', this._patientClickListener, true);
        }
        this._patientShortcutHandler = null;
        this._patientClickListener = null;
        this._patientShortcutRef = null;
    },

    printPatientCard: function (elementId, title) {
        const source = document.getElementById(elementId);
        if (!source) return;

        const cardElement = source.querySelector('.patient-cr80-card') || source;
        const cardHtml = cardElement.outerHTML;
        const safeTitle = String(title || 'Patient ID Card').replace(/[<>&"']/g, '');

        const frame = document.createElement('iframe');
        frame.style.position = 'fixed';
        frame.style.right = '0';
        frame.style.bottom = '0';
        frame.style.width = '0';
        frame.style.height = '0';
        frame.style.border = '0';
        document.body.appendChild(frame);
        const printWindow = frame.contentWindow;

        printWindow.document.write(`<!doctype html>
<html>
<head>
    <meta charset="utf-8">
    <title>${safeTitle}</title>
    <style>
        @page {
            size: 85.60mm 53.98mm;
            margin: 0 !important;
        }
        @media print {
            @page {
                size: 85.60mm 53.98mm;
                margin: 0 !important;
            }
            html, body {
                width: 85.60mm !important;
                height: 53.98mm !important;
                margin: 0 !important;
                padding: 0 !important;
                overflow: hidden !important;
                -webkit-print-color-adjust: exact !important;
                print-color-adjust: exact !important;
            }
            .patient-cr80-card {
                margin: 0 !important;
                box-shadow: none !important;
                border: none !important;
            }
        }
        * {
            box-sizing: border-box !important;
            -webkit-print-color-adjust: exact !important;
            print-color-adjust: exact !important;
        }
        html, body {
            margin: 0 !important;
            padding: 0 !important;
            width: 85.60mm !important;
            height: 53.98mm !important;
            max-width: 85.60mm !important;
            max-height: 53.98mm !important;
            background: #ffffff !important;
            overflow: hidden !important;
            font-family: 'Plus Jakarta Sans', 'Hind Siliguri', system-ui, -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, sans-serif !important;
            -webkit-print-color-adjust: exact !important;
            print-color-adjust: exact !important;
        }
        .patient-cr80-card {
            width: 85.60mm !important;
            height: 53.98mm !important;
            max-width: 85.60mm !important;
            max-height: 53.98mm !important;
            border-radius: 3.18mm !important;
            background: #ffffff !important;
            box-sizing: border-box !important;
            position: relative !important;
            overflow: hidden !important;
            border: 1px solid #cbd5e1 !important;
            display: flex !important;
            flex-direction: column !important;
            justify-content: space-between !important;
            font-family: 'Plus Jakarta Sans', 'Hind Siliguri', system-ui, -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, sans-serif !important;
            color: #0f172a !important;
            margin: 0 !important;
            padding: 0 !important;
        }
        .patient-cr80-card .card-header {
            height: 13mm !important;
            min-height: 13mm !important;
            max-height: 13mm !important;
            background: linear-gradient(135deg, #0284c7 0%, #0369a1 100%) !important;
            color: #ffffff !important;
            padding: 1.5mm 3.5mm !important;
            display: flex !important;
            align-items: center !important;
            justify-content: space-between !important;
            box-sizing: border-box !important;
            border-top-left-radius: 3.18mm !important;
            border-top-right-radius: 3.18mm !important;
        }
        .patient-cr80-card .card-brand {
            display: flex !important;
            align-items: center !important;
            gap: 2mm !important;
            flex: 1 !important;
            min-width: 0 !important;
            overflow: hidden !important;
        }
        .patient-cr80-card .card-logo {
            width: 8mm !important;
            height: 8mm !important;
            max-width: 8mm !important;
            max-height: 8mm !important;
            object-fit: contain !important;
            background: #ffffff !important;
            border-radius: 1.5mm !important;
            padding: 0.5mm !important;
            flex-shrink: 0 !important;
        }
        .patient-cr80-card .card-logo-fallback {
            width: 8mm !important;
            height: 8mm !important;
            display: flex !important;
            align-items: center !important;
            justify-content: center !important;
            background: rgba(255, 255, 255, 0.2) !important;
            border-radius: 1.5mm !important;
            font-size: 5mm !important;
            flex-shrink: 0 !important;
        }
        .patient-cr80-card .card-title-group {
            display: flex !important;
            flex-direction: column !important;
            justify-content: center !important;
            line-height: 1.15 !important;
            overflow: hidden !important;
        }
        .patient-cr80-card .card-hospital-name {
            font-size: 6.5pt !important;
            font-weight: 800 !important;
            color: #ffffff !important;
            white-space: normal !important;
            overflow: hidden !important;
            letter-spacing: 0.1px !important;
            line-height: 1.2 !important;
            display: -webkit-box !important;
            -webkit-line-clamp: 2 !important;
            -webkit-box-orient: vertical !important;
        }
        .patient-cr80-card .card-doc-type {
            font-size: 5pt !important;
            font-weight: 700 !important;
            color: #bae6fd !important;
            text-transform: uppercase !important;
            letter-spacing: 0.5px !important;
        }
        .patient-cr80-card .card-header-badge {
            background: #ffffff !important;
            color: #0369a1 !important;
            border-radius: 1.8mm !important;
            padding: 0.8mm 2mm !important;
            display: flex !important;
            align-items: center !important;
            gap: 1mm !important;
            font-size: 6.5pt !important;
            font-weight: 800 !important;
            box-shadow: 0 1px 3px rgba(0, 0, 0, 0.12) !important;
            flex-shrink: 0 !important;
        }
        .patient-cr80-card .card-header-badge .badge-label {
            font-size: 5pt !important;
            color: #64748b !important;
            font-weight: 700 !important;
            text-transform: uppercase !important;
        }
        .patient-cr80-card .card-body {
            height: 26mm !important;
            min-height: 26mm !important;
            max-height: 26mm !important;
            padding: 1.5mm 3.5mm 1mm 3.5mm !important;
            display: flex !important;
            align-items: center !important;
            justify-content: space-between !important;
            box-sizing: border-box !important;
            background: #ffffff !important;
        }
        .patient-cr80-card .card-info-col {
            flex: 1 !important;
            max-width: 54mm !important;
            display: flex !important;
            flex-direction: column !important;
            justify-content: space-around !important;
            height: 100% !important;
            overflow: hidden !important;
        }
        .patient-cr80-card .card-patient-name {
            font-size: 9.5pt !important;
            font-weight: 850 !important;
            color: #0f172a !important;
            white-space: nowrap !important;
            overflow: hidden !important;
            text-overflow: ellipsis !important;
            line-height: 1.2 !important;
            margin-bottom: 0.8mm !important;
        }
        .patient-cr80-card .card-grid {
            display: grid !important;
            grid-template-columns: 23mm 28mm !important;
            row-gap: 0.5mm !important;
            column-gap: 1.5mm !important;
        }
        .patient-cr80-card .card-field {
            display: flex !important;
            flex-direction: column !important;
            line-height: 1.15 !important;
        }
        .patient-cr80-card .card-field.span-2 {
            grid-column: span 2 !important;
            flex-direction: row !important;
            align-items: baseline !important;
            gap: 1.5mm !important;
        }
        .patient-cr80-card .field-lbl {
            font-size: 5pt !important;
            font-weight: 700 !important;
            text-transform: uppercase !important;
            color: #64748b !important;
            letter-spacing: 0.3px !important;
        }
        .patient-cr80-card .field-val {
            font-size: 6.5pt !important;
            font-weight: 700 !important;
            color: #1e293b !important;
            white-space: nowrap !important;
            overflow: hidden !important;
            text-overflow: clip !important;
        }
        .patient-cr80-card .blood-highlight {
            color: #dc2626 !important;
            font-weight: 800 !important;
        }
        .patient-cr80-card .card-qr-col {
            width: 20mm !important;
            display: flex !important;
            flex-direction: column !important;
            align-items: center !important;
            justify-content: center !important;
            flex-shrink: 0 !important;
        }
        .patient-cr80-card .card-qr-box {
            width: 18mm !important;
            height: 18mm !important;
            background: #ffffff !important;
            padding: 0.5mm !important;
            border: 1px solid #e2e8f0 !important;
            border-radius: 1.5mm !important;
            display: flex !important;
            align-items: center !important;
            justify-content: center !important;
            box-sizing: border-box !important;
        }
        .patient-cr80-card .card-qr-box svg {
            width: 100% !important;
            height: 100% !important;
            display: block !important;
        }
        .patient-cr80-card .card-qr-sub {
            font-size: 4.5pt !important;
            font-weight: 700 !important;
            color: #64748b !important;
            text-align: center !important;
            letter-spacing: 0.4px !important;
            margin-top: 0.5mm !important;
        }
        .patient-cr80-card .card-footer {
            height: 13.5mm !important;
            min-height: 13.5mm !important;
            max-height: 13.5mm !important;
            background: #f8fafc !important;
            border-top: 1px solid #e2e8f0 !important;
            padding: 0.8mm 3mm !important;
            display: flex !important;
            align-items: center !important;
            justify-content: center !important;
            box-sizing: border-box !important;
            border-bottom-left-radius: 3.18mm !important;
            border-bottom-right-radius: 3.18mm !important;
        }
        .patient-cr80-card .card-barcode-wrap {
            width: 100% !important;
            max-width: 60mm !important;
            height: 100% !important;
            display: flex !important;
            align-items: center !important;
            justify-content: center !important;
        }
        .patient-cr80-card .card-barcode-wrap svg {
            max-width: 100% !important;
            height: 11.5mm !important;
            display: block !important;
        }
        button, .btn, .no-print { display: none !important; }
    </style>
</head>
<body>
    ${cardHtml}
</body>
</html>`);
        printWindow.document.close();

        const cleanup = () => {
            try {
                if (document.body.contains(frame)) {
                    document.body.removeChild(frame);
                }
            } catch (e) {}
        };
        this._printWhenReady(printWindow, cleanup);
    },

    _printWhenReady: function (printWindow, cleanup, beforePrint) {
        printWindow.onafterprint = cleanup;
        let printed = false;
        const triggerPrint = () => {
            if (printed) return;
            printed = true;
            if (beforePrint) {
                try { beforePrint(); } catch (e) { console.warn('Print layout step failed:', e); }
            }
            window.requestAnimationFrame(() => window.requestAnimationFrame(() => {
                printWindow.focus();
                printWindow.print();
                setTimeout(cleanup, 60000);
            }));
        };

        const doc = printWindow.document;
        const waitPromises = [];
        doc.querySelectorAll('link[rel="stylesheet"]').forEach((link) => {
            try {
                if (link.sheet) return;
            } catch (e) {}
            waitPromises.push(new Promise((resolve) => {
                link.addEventListener('load', resolve, { once: true });
                link.addEventListener('error', resolve, { once: true });
            }));
        });
        doc.querySelectorAll('img').forEach((img) => {
            if (img.complete) return;
            waitPromises.push(new Promise((resolve) => {
                img.addEventListener('load', resolve, { once: true });
                img.addEventListener('error', resolve, { once: true });
            }));
        });
        if (doc.fonts && doc.fonts.ready) {
            waitPromises.push(doc.fonts.ready.catch(() => {}));
        }

        const fallbackTimer = setTimeout(triggerPrint, 3000);
        Promise.all(waitPromises).finally(() => {
            clearTimeout(fallbackTimer);
            triggerPrint();
        });
    },

    // A5 diagnostic bill: shrink a long bill (not below 85%) so it stays on one page. A bill too long even then
    // starts its second page with the bill number and patient name, so a loose page can still be matched.
    _fitA5Bill: function (printWindow) {
        const doc = printWindow.document;
        const sheet = doc.querySelector('.a5-memo-sheet');
        if (!sheet) return;
        // The bill is a print-only block; show it on this frame's screen too so it can be measured.
        doc.head.insertAdjacentHTML('beforeend', '<style>@media screen { .print-document { display: block !important; } }</style>');
        const mm = 96 / 25.4;
        const pageHeight = (210 - 10 - 8 - 4) * mm - 6; // A5 less the @page margins, body padding and a little slack
        const height = sheet.getBoundingClientRect().height;
        if (height <= pageHeight) return;
        const minScale = 0.85;
        if (height * minScale <= pageHeight) {
            const scale = Math.floor(pageHeight / height * 1000) / 1000;
            sheet.style.zoom = String(scale);
            // Zoom shrinks the width too; widen the sheet so the scaled bill still fills the page and both side margins stay equal.
            sheet.style.setProperty('width', (134 / scale).toFixed(2) + 'mm', 'important');
            sheet.style.setProperty('max-width', 'none', 'important');
            return;
        }
        const top = sheet.getBoundingClientRect().top;
        const below = (el) => el.getBoundingClientRect().bottom - top > pageHeight;
        const billNo = doc.querySelector('.a5-bill-no-date strong')?.textContent?.trim() || '';
        const name = doc.querySelector('.a5-patient-name')?.textContent?.trim() || '';
        const label = `<span>Bill No. : <strong>${this._escapeHtml(billNo)}</strong> &bull; ${this._escapeHtml(name)}</span><span>(continued)</span>`;
        for (const child of [...sheet.children]) {
            if (!below(child)) continue;
            const rows = child.matches('table') && child.tBodies[0] ? [...child.tBodies[0].rows] : [];
            const row = rows.find(below);
            if (row && row !== rows[0]) {
                const cols = child.tHead?.rows[0]?.cells.length || 1;
                row.insertAdjacentHTML('beforebegin', `<tr class="a5-continued-row"><td colspan="${cols}"><div class="a5-continued">${label}</div></td></tr>`);
            } else {
                child.insertAdjacentHTML('beforebegin', `<div class="a5-continued">${label}</div>`);
            }
            return;
        }
    },

    _fitLabA4Pages: function (source) {
        const sheets = [...source.querySelectorAll('.lab-a4-sheet')];
        const fits = sheets.map(sheet => {
            const area = sheet.querySelector('.lab-a4-results');
            const content = area.querySelector('.lab-a4-results-content');
            const message = sheet.nextElementSibling;
            const fitsAt = scale => {
                content.style.setProperty('--lab-fit-scale', scale);
                return content.getBoundingClientRect().height <= area.clientHeight - 1
                    && content.scrollWidth * scale <= area.clientWidth + 1;
            };
            let scale = 1;
            let fit = fitsAt(scale);
            if (!fit) {
                let low = 0.02;
                let high = 1;
                fit = fitsAt(low);
                if (fit) {
                    for (let step = 0; step < 12; step++) {
                        const middle = (low + high) / 2;
                        if (fitsAt(middle)) low = middle;
                        else high = middle;
                    }
                }
                scale = low;
                fitsAt(scale);
            }
            if (message?.classList.contains('lab-a4-fit-message')) {
                message.hidden = fit && scale >= 0.65;
                message.textContent = fit
                    ? 'This report uses small text to fit on one A4 page.'
                    : 'This report cannot fit on one A4 page with the current header and footer space.';
            }
            return fit;
        });
        return fits.length > 0 && fits.every(Boolean);
    },

    // Lays out the hidden Blazor-rendered department sheets (#id-source) as A4 pages in the host (#id).
    // A department that fits on one page at a readable size stays on one page; a longer one continues on the
    // next page with the same header, patient box and column heads. Signatures print on its last page only.
    _paginateLabA4: function (host) {
        const source = document.getElementById(host.id + '-source');
        if (!source) return this._fitLabA4Pages(host);
        host.replaceChildren(...[...source.children].map(node => node.cloneNode(true)));
        const minReadable = 0.8;
        const compactReadable = 0.75; // tighter rows may go a little smaller before a second page
        const oneTestReadable = 0.02; // one test (a CBC) never goes to a second page: it gets as small as it must
        const scaleFor = (sheet, scale) => {
            const area = sheet.querySelector('.lab-a4-results');
            const content = area?.querySelector('.lab-a4-results-content');
            if (!content) return true;
            content.style.setProperty('--lab-fit-scale', scale);
            return content.getBoundingClientRect().height <= area.clientHeight - 1
                && content.scrollWidth * scale <= area.clientWidth + 1;
        };
        const bestScale = (sheet, floor) => {
            if (scaleFor(sheet, 1)) return 1;
            if (!scaleFor(sheet, floor)) return 0;
            let low = floor, high = 1;
            for (let step = 0; step < 10; step++) {
                const middle = (low + high) / 2;
                if (scaleFor(sheet, middle)) low = middle; else high = middle;
            }
            scaleFor(sheet, low);
            return low;
        };
        const isHeading = item => item.matches?.('.delta-test-separator-row, .delta-group-heading');
        let allFit = true;
        for (const section of [...host.querySelectorAll(':scope > .lab-department-sheet')]) {
            const sheet = section.querySelector('.lab-a4-sheet');
            const fitMessage = section.querySelector('.lab-a4-fit-message');
            if (fitMessage) fitMessage.hidden = true;
            if (!sheet || bestScale(sheet, minReadable) > 0) continue;
            // Tighter rows first (less space between lines, letters the same size): a long test such as a CBC stays on one page.
            sheet.classList.add('lab-a4-compact');
            // A page with one test (a CBC) always stays on one page: its lines get as small as they must.
            if (bestScale(sheet, section.dataset.oneTest === 'true' ? oneTestReadable : compactReadable) > 0) continue;
            sheet.classList.remove('lab-a4-compact');

            const body = sheet.querySelector('tbody.delta-repeat-content');
            const content = sheet.querySelector('.lab-a4-results-content');
            if (!body || !content) { allFit = bestScale(sheet, 0.02) > 0 && allFit; continue; }
            const items = [...body.children, ...content.querySelectorAll(':scope > .delta-report-comment')];
            const template = section.cloneNode(true);
            template.querySelector('tbody.delta-repeat-content')?.replaceChildren();
            template.querySelectorAll('.lab-a4-results-content > .delta-report-comment').forEach(node => node.remove());
            // Signatures go on the last page only, so the earlier pages get that space for results.
            const templateSignatures = template.querySelector('.delta-signatures-row');
            if (templateSignatures) templateSignatures.style.display = 'none';

            const pages = [];
            let page = null, count = 0;
            const newPage = () => {
                page = template.cloneNode(true);
                section.before(page);
                pages.push(page);
                count = 0;
            };
            const place = item => item.matches('tr')
                ? page.querySelector('tbody.delta-repeat-content').appendChild(item)
                : page.querySelector('.lab-a4-results-content').appendChild(item);
            const pageSheet = () => page.querySelector('.lab-a4-sheet');
            newPage();
            for (const item of items) {
                place(item);
                count++;
                if (count === 1 || scaleFor(pageSheet(), 1)) continue;
                // Does not fit: move it, and any heading left alone at the bottom, to a new page.
                const carried = [item];
                item.remove();
                count--;
                const rows = page.querySelector('tbody.delta-repeat-content');
                while (count > 1 && rows.lastElementChild && isHeading(rows.lastElementChild)) {
                    carried.unshift(rows.lastElementChild);
                    rows.lastElementChild.remove();
                    count--;
                }
                newPage();
                carried.forEach(node => { place(node); count++; });
            }
            section.remove();
            // Bring the signatures back on the last page; anything they push out moves to one more page.
            const lastSignatures = page.querySelector('.delta-signatures-row');
            if (lastSignatures) {
                lastSignatures.style.display = '';
                const moved = [];
                const lastItems = () => [...page.querySelector('tbody.delta-repeat-content').children,
                    ...page.querySelectorAll('.lab-a4-results-content > .delta-report-comment')];
                while (!scaleFor(pageSheet(), 1) && lastItems().length > 1) {
                    const items = lastItems();
                    const item = items[items.length - 1];
                    item.remove();
                    moved.unshift(item);
                }
                const rows = page.querySelector('tbody.delta-repeat-content');
                while (moved.length && rows.children.length > 1 && isHeading(rows.lastElementChild)) {
                    moved.unshift(rows.lastElementChild);
                    rows.lastElementChild.remove();
                }
                if (moved.length) {
                    lastSignatures.style.display = 'none';
                    newPage();
                    page.querySelector('.delta-signatures-row').style.display = '';
                    moved.forEach(node => place(node));
                }
            }
            pages.forEach((current, index) => {
                const last = index === pages.length - 1;
                const currentSheet = current.querySelector('.lab-a4-sheet');
                if (!scaleFor(currentSheet, 1)) allFit = bestScale(currentSheet, 0.02) > 0 && allFit;
                const footer = current.querySelector('.delta-report-footer');
                if (footer) {
                    const note = document.createElement('div');
                    note.className = 'lab-a4-page-no';
                    note.textContent = last
                        ? `Page ${index + 1} of ${pages.length}`
                        : `Page ${index + 1} of ${pages.length} · Continued on next page`;
                    footer.appendChild(note);
                }
                if (index > 0) {
                    const title = current.querySelector('.delta-report-title');
                    if (title) title.textContent = title.textContent.replace(/\s*\(CONTINUED\)$/, '') + ' (CONTINUED)';
                }
            });
        }
        return allFit && host.querySelector('.lab-a4-sheet') !== null;
    },

    fitLabA4Preview: function (elementId) {
        const source = document.getElementById(elementId);
        if (!source) return;
        const refit = () => {
            if (source.isConnected) this._paginateLabA4(source);
        };
        refit();
        document.fonts?.ready.then(refit);
        source.querySelectorAll('img').forEach(image => {
            if (!image.complete) image.addEventListener('load', refit, { once: true });
        });
    },

    printLabA4: async function (elementId, title) {
        const source = document.getElementById(elementId);
        if (!source) return false;
        await document.fonts?.ready;
        await Promise.allSettled([...source.querySelectorAll('img')].map(image => image.decode()));
        if (!this._paginateLabA4(source)) return false;
        // Keep the preview's screen rules and viewport breakpoints. Other reports use different print spacing.
        const collectScreenRules = rules => [...rules].map(rule => {
            if (rule.type === CSSRule.PAGE_RULE) return '';
            if (rule.type === CSSRule.MEDIA_RULE) {
                return window.matchMedia(rule.conditionText).matches ? collectScreenRules(rule.cssRules) : '';
            }
            return rule.cssText;
        }).join('\n');
        const screenCss = [...document.styleSheets]
            .filter(sheet => sheet.href && /\/(app|diagnostic-ui)\.css(\?|$)/.test(sheet.href) && !sheet.disabled)
            .map(sheet => collectScreenRules(sheet.cssRules))
            .join('\n');

        const frame = document.createElement('iframe');
        frame.title = 'A4 report print';
        frame.style.cssText = 'position:fixed;left:-10000px;top:0;width:210mm;height:297mm;border:0';
        document.body.appendChild(frame);
        const printWindow = frame.contentWindow;
        const doc = printWindow.document;
        doc.open();
        doc.write('<!doctype html><html><head><meta charset="utf-8"></head><body></body></html>');
        doc.close();
        doc.title = title;
        const style = doc.createElement('style');
        style.textContent = screenCss + `
            @page { size: A4 portrait; margin: 0; }
            html, body { margin: 0; padding: 0; background: white; }
            #department-reports-print .lab-department-sheet {
                position: relative;
                width: 210mm;
                height: 296.8mm;
                margin: 0;
                overflow: hidden;
                break-inside: avoid;
            }
            #department-reports-print .lab-department-sheet + .lab-department-sheet { break-before: page; }
            #department-reports-print .lab-a4-sheet {
                position: absolute;
                inset: 0;
                margin: 0;
                border-color: transparent;
                border-radius: 0;
                box-shadow: none;
            }
            .no-print { display: none !important; }
            * { print-color-adjust: exact; -webkit-print-color-adjust: exact; }
        `;
        doc.head.appendChild(style);
        doc.body.appendChild(source.cloneNode(true));
        this._printWhenReady(printWindow, () => frame.remove());
        return true;
    },

    downloadPatientCardPng: async function (containerId, fileName) {
        const source = document.getElementById(containerId);
        if (!source) return;
        const card = source.querySelector('.patient-cr80-card') || source;
        if (!window.html2canvas) {
            console.error('html2canvas not loaded');
            return;
        }
        try {
            const canvas = await window.html2canvas(card, {
                scale: 4, // 300+ DPI equivalent
                useCORS: true,
                backgroundColor: '#ffffff',
                logging: false
            });
            const link = document.createElement('a');
            link.download = (fileName || 'Patient_Card') + '.png';
            link.href = canvas.toDataURL('image/png');
            document.body.appendChild(link);
            link.click();
            document.body.removeChild(link);
        } catch (e) {
            console.error('PNG export failed:', e);
        }
    },

    downloadPatientCardPdf: async function (containerId, fileName) {
        const source = document.getElementById(containerId);
        if (!source) return;
        const card = source.querySelector('.patient-cr80-card') || source;
        if (!window.html2canvas || !window.jspdf) {
            console.error('html2canvas or jspdf not loaded');
            return;
        }
        try {
            const canvas = await window.html2canvas(card, {
                scale: 4,
                useCORS: true,
                backgroundColor: '#ffffff',
                logging: false
            });
            const imgData = canvas.toDataURL('image/png');
            const { jsPDF } = window.jspdf;
            const pdf = new jsPDF({
                orientation: 'landscape',
                unit: 'mm',
                format: [85.60, 53.98]
            });
            pdf.addImage(imgData, 'PNG', 0, 0, 85.60, 53.98);
            pdf.save((fileName || 'Patient_Card') + '.pdf');
        } catch (e) {
            console.error('PDF export failed:', e);
        }
    },

    downloadLabReportPdf: async function (containerId, fileName) {
        const source = document.getElementById(containerId);
        if (!source) return;
        const sheet = source.querySelector('.delta-report-sheet') || source.querySelector('.clinical-report-sheet') || source;
        if (!window.html2canvas || !window.jspdf) {
            this.printElement(containerId, fileName);
            return;
        }
        try {
            const canvas = await window.html2canvas(sheet, {
                scale: 2,
                useCORS: true,
                backgroundColor: '#ffffff',
                logging: false
            });
            const imgData = canvas.toDataURL('image/png');
            const { jsPDF } = window.jspdf;
            const pdf = new jsPDF({
                orientation: 'portrait',
                unit: 'mm',
                format: 'a4'
            });
            const pdfWidth = pdf.internal.pageSize.getWidth();
            const pdfHeight = (canvas.height * pdfWidth) / canvas.width;
            pdf.addImage(imgData, 'PNG', 0, 0, pdfWidth, Math.min(pdfHeight, pdf.internal.pageSize.getHeight()));
            pdf.save((fileName || 'Lab_Report') + '.pdf');
        } catch (e) {
            console.error('Lab report PDF export failed, falling back to print:', e);
            this.printElement(containerId, fileName);
        }
    },

    printPatientWristband: function (elementId, title) {
        const source = document.getElementById(elementId);
        if (!source) return;

        const bandElement = source.querySelector('.patient-wristband-strap') || source;
        const bandHtml = bandElement.outerHTML;
        const safeTitle = String(title || 'Patient ID Wristband').replace(/[<>&"']/g, '');

        const frame = document.createElement('iframe');
        frame.style.position = 'fixed';
        frame.style.right = '0';
        frame.style.bottom = '0';
        frame.style.width = '0';
        frame.style.height = '0';
        frame.style.border = '0';
        document.body.appendChild(frame);
        const printWindow = frame.contentWindow;

        printWindow.document.write(`<!doctype html>
<html>
<head>
    <meta charset="utf-8">
    <title>${safeTitle}</title>
    <style>
        @page {
            size: 280mm 25.4mm landscape;
            margin: 0 !important;
        }
        @media print {
            html, body {
                width: 280mm !important;
                height: 25.4mm !important;
                margin: 0 !important;
                padding: 0 !important;
                overflow: hidden !important;
                -webkit-print-color-adjust: exact !important;
                print-color-adjust: exact !important;
            }
            .patient-wristband-strap {
                margin: 0 !important;
                box-shadow: none !important;
                border: none !important;
            }
        }
        * {
            box-sizing: border-box !important;
            -webkit-print-color-adjust: exact !important;
            print-color-adjust: exact !important;
        }
        html, body {
            margin: 0 !important;
            padding: 0 !important;
            width: 280mm !important;
            height: 25.4mm !important;
            background: #ffffff !important;
            overflow: hidden !important;
            font-family: 'Plus Jakarta Sans', system-ui, -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, sans-serif !important;
        }
        .patient-wristband-strap {
            width: 280mm !important;
            height: 25.4mm !important;
            background: #ffffff !important;
            display: flex !important;
            align-items: center !important;
            position: relative !important;
            overflow: hidden !important;
            box-sizing: border-box !important;
            border-top: 1px dashed #cbd5e1 !important;
            border-bottom: 1px dashed #cbd5e1 !important;
        }
        .wristband-fastener-tab {
            width: 20mm !important;
            height: 100% !important;
            display: flex !important;
            flex-direction: column !important;
            align-items: center !important;
            justify-content: center !important;
            gap: 1.5mm !important;
            background: #f8fafc !important;
            border-right: 1px dashed #cbd5e1 !important;
            flex-shrink: 0 !important;
        }
        .wristband-fastener-tab .snap-hole {
            width: 3.5mm !important;
            height: 3.5mm !important;
            border-radius: 50% !important;
            border: 1px solid #94a3b8 !important;
            background: #ffffff !important;
        }
        .wristband-fastener-tab .fastener-label {
            font-size: 4pt !important;
            font-weight: 800 !important;
            color: #94a3b8 !important;
            letter-spacing: 0.3px !important;
        }
        .wristband-print-zone {
            width: 140mm !important;
            height: 24mm !important;
            display: flex !important;
            align-items: center !important;
            justify-content: space-between !important;
            padding: 0.8mm 2.5mm !important;
            border-right: 1px dashed #cbd5e1 !important;
            flex-shrink: 0 !important;
            background: #ffffff !important;
        }
        .wristband-qr-box {
            width: 22mm !important;
            height: 22mm !important;
            display: flex !important;
            flex-direction: column !important;
            align-items: center !important;
            justify-content: center !important;
            flex-shrink: 0 !important;
        }
        .wristband-qr-box svg {
            width: 19mm !important;
            height: 19mm !important;
            display: block !important;
        }
        .wristband-qr-label {
            font-size: 3.5pt !important;
            font-weight: 800 !important;
            color: #64748b !important;
            line-height: 1 !important;
        }
        .wristband-info-col {
            flex: 1 !important;
            display: flex !important;
            flex-direction: column !important;
            justify-content: space-around !important;
            padding: 0 2mm !important;
            height: 100% !important;
            overflow: hidden !important;
            line-height: 1.15 !important;
        }
        .wristband-hospital {
            font-size: 5.5pt !important;
            font-weight: 800 !important;
            color: #475569 !important;
            white-space: nowrap !important;
            overflow: hidden !important;
            text-overflow: ellipsis !important;
            text-transform: uppercase !important;
        }
        .wristband-patient-name {
            font-size: 8.5pt !important;
            font-weight: 850 !important;
            color: #0f172a !important;
            white-space: nowrap !important;
            overflow: hidden !important;
            text-overflow: ellipsis !important;
        }
        .wristband-id-badge {
            font-size: 7pt !important;
            font-weight: 800 !important;
            color: #0369a1 !important;
        }
        .wristband-meta-row, .wristband-contact-row {
            font-size: 5.5pt !important;
            color: #334155 !important;
            font-weight: 650 !important;
            white-space: nowrap !important;
            display: flex !important;
            gap: 1.5mm !important;
        }
        .blood-pill {
            color: #dc2626 !important;
            font-weight: 800 !important;
        }
        .wristband-barcode-zone {
            width: 52mm !important;
            height: 22mm !important;
            display: flex !important;
            align-items: center !important;
            justify-content: center !important;
            padding: 0 1mm !important;
            flex-shrink: 0 !important;
        }
        .wristband-barcode-zone svg {
            max-width: 100% !important;
            height: 20mm !important;
            display: block !important;
        }
        .wristband-tail-zone {
            flex: 1 !important;
            height: 100% !important;
            display: flex !important;
            align-items: center !important;
            justify-content: space-around !important;
            padding: 0 5mm !important;
            background: #f8fafc !important;
        }
        .wristband-size-marker {
            font-size: 4.5pt !important;
            font-weight: 750 !important;
            color: #94a3b8 !important;
            letter-spacing: 0.5px !important;
        }
        .wristband-clip-hole {
            width: 3.5mm !important;
            height: 3.5mm !important;
            border-radius: 50% !important;
            border: 1px dashed #94a3b8 !important;
            background: #ffffff !important;
        }
    </style>
</head>
<body>
    ${bandHtml}
</body>
</html>`);
        printWindow.document.close();

        const cleanup = () => {
            try {
                if (document.body.contains(frame)) {
                    document.body.removeChild(frame);
                }
            } catch (e) {}
        };

        setTimeout(() => {
            try {
                printWindow.focus();
                printWindow.print();
            } catch (e) {
                console.error(e);
            } finally {
                setTimeout(cleanup, 2000);
            }
        }, 350);
    },

    downloadPatientWristbandPng: async function (containerId, fileName) {
        const source = document.getElementById(containerId);
        if (!source) return;
        const band = source.querySelector('.patient-wristband-strap') || source;
        if (!window.html2canvas) {
            console.error('html2canvas not loaded');
            return;
        }
        try {
            const canvas = await window.html2canvas(band, {
                scale: 3,
                useCORS: true,
                backgroundColor: '#ffffff',
                logging: false
            });
            const link = document.createElement('a');
            link.download = (fileName || 'Patient_Wristband') + '.png';
            link.href = canvas.toDataURL('image/png');
            document.body.appendChild(link);
            link.click();
            document.body.removeChild(link);
        } catch (e) {
            console.error('PNG export failed:', e);
        }
    },

    downloadPatientWristbandPdf: async function (containerId, fileName) {
        const source = document.getElementById(containerId);
        if (!source) return;
        const band = source.querySelector('.patient-wristband-strap') || source;
        if (!window.html2canvas || !window.jspdf) {
            console.error('html2canvas or jspdf not loaded');
            return;
        }
        try {
            const canvas = await window.html2canvas(band, {
                scale: 3,
                useCORS: true,
                backgroundColor: '#ffffff',
                logging: false,
                windowWidth: 1000
            });
            const imgData = canvas.toDataURL('image/png');
            const { jsPDF } = window.jspdf;
            const pdf = new jsPDF({
                orientation: 'landscape',
                unit: 'mm',
                format: [280, 25.4]
            });
            pdf.addImage(imgData, 'PNG', 0, 0, 280, 25.4);
            pdf.save((fileName || 'Patient_Wristband') + '.pdf');
        } catch (e) {
            console.error('Wristband PDF export failed:', e);
        }
    },

    _escapeHtml: function (str) {
        return String(str || '')
            .replace(/&/g, '&amp;')
            .replace(/</g, '&lt;')
            .replace(/>/g, '&gt;')
            .replace(/"/g, '&quot;')
            .replace(/'/g, '&#39;');
    },

    // Developer name and contact stay off every printout, like PrintDeveloperFooter (ShowOnPrints). Set true to bring them back.
    showDeveloperFooterOnPrints: false,

    getDeveloperFooterHtml: function (isThermal) {
        const footerEl = document.getElementById('hpm-global-dev-footer');
        const company = footerEl?.dataset?.devCompany?.trim() || 'AsoftPro';
        const contact = footerEl?.dataset?.devContact?.trim() || '';
        const logo = footerEl?.dataset?.devLogo?.trim() || '';
        const safeCompany = this._escapeHtml(company);
        const safeContact = this._escapeHtml(contact);
        const safeLogo = (logo.startsWith('data:image/') || logo.startsWith('/')) ? this._escapeHtml(logo) : '';
        const logoHtml = safeLogo
            ? `<img src="${safeLogo}" alt="${safeCompany}" class="print-dev-brand-logo" />`
            : `<span class="print-dev-brand-badge">AP</span>`;
        const contactHtml = safeContact
            ? `<span class="print-dev-brand-sep">|</span><span class="print-dev-brand-contact">Contact: ${safeContact}</span>`
            : '';

        return `<div class="print-dev-brand-footer${isThermal ? ' compact-thermal' : ''}">`
            + `<span class="print-dev-brand-left"><span>Developed by</span>${logoHtml}<strong>${safeCompany}</strong></span>`
            + `${contactHtml}`
            + `</div>`;
    },

    getDeveloperFooterCss: function () {
        return `
            .print-dev-brand-footer {
                margin-top: 8px !important;
                padding-top: 5px !important;
                border-top: 1px dashed #cbd5e1 !important;
                display: flex !important;
                align-items: center !important;
                justify-content: center !important;
                flex-wrap: wrap !important;
                gap: 4px 8px !important;
                font-size: 9px !important;
                color: #475569 !important;
                line-height: 1.3 !important;
                page-break-inside: avoid !important;
            }
            .print-dev-brand-left {
                display: inline-flex !important;
                align-items: center !important;
                gap: 4px !important;
            }
            .print-dev-brand-left strong { color: #0f172a !important; font-weight: 700 !important; }
            .print-dev-brand-logo {
                height: 13px !important;
                max-width: 65px !important;
                width: auto !important;
                object-fit: contain !important;
                vertical-align: middle !important;
                display: inline-block !important;
            }
            .print-dev-brand-badge {
                display: inline-flex !important;
                align-items: center !important;
                justify-content: center !important;
                width: 14px !important;
                height: 14px !important;
                border-radius: 3px !important;
                background: #0f172a !important;
                color: #ffffff !important;
                font-size: 7.5px !important;
                font-weight: 800 !important;
                line-height: 1 !important;
            }
            .print-dev-brand-sep { color: #94a3b8 !important; }
            .print-dev-brand-contact { color: #334155 !important; font-weight: 600 !important; }
            .print-dev-brand-footer.compact-thermal {
                margin-top: 6px !important;
                padding-top: 4px !important;
                border-top: 1px dashed #000000 !important;
                font-size: 8.5px !important;
                color: #000000 !important;
                text-align: center !important;
                flex-direction: column !important;
                gap: 2px !important;
            }
            .print-dev-brand-footer.compact-thermal .print-dev-brand-sep { display: none !important; }
            .print-dev-brand-footer.compact-thermal .print-dev-brand-logo { height: 11px !important; }
            .print-dev-brand-footer.compact-thermal .print-dev-brand-badge { background: #000000 !important; width: 12px !important; height: 12px !important; font-size: 7px !important; }
            .print-dev-brand-footer.compact-thermal .print-dev-brand-left strong,
            .print-dev-brand-footer.compact-thermal .print-dev-brand-contact { color: #000000 !important; }
        `;
    },

    // Keyboard shortcut helper: blurring the focused input makes it send its value (Blazor binds on change)
    // before the button's click event, so the save sees what the user just typed.
    blurAndClick: function (selector) {
        const active = document.activeElement;
        if (active && typeof active.blur === 'function') active.blur();
        setTimeout(() => {
            const button = document.querySelector(selector);
            if (button && !button.disabled) button.click();
        }, 0);
    },

    // Tube stickers: shrink each label's test list until it fits above "Col. by", so nothing is cut.
    // The size is set inline, so it travels with the label into the print frame.
    fitTubeLabels: function (root) {
        (root || document).querySelectorAll('.lab-unique-tube-label.is-sticker .sample-sticker-tests').forEach(el => {
            el.style.fontSize = '';
            if (!el.clientHeight) return;
            let size = parseFloat(getComputedStyle(el).fontSize) || 8;
            while (el.scrollHeight > el.clientHeight + 0.5 && size > 4.5) {
                size -= 0.25;
                el.style.fontSize = size + 'px';
            }
        });
    },

    /** A doctor's own prescription page (canvas): blocks sit at fixed millimetres, so the paper has no margin. */
    printRxCanvas: function (elementId, title, paper, withDeveloperFooter) {
        const source = document.getElementById(elementId);
        if (!source) return;
        const pages = Array.from(source.querySelectorAll('.rxc-page'));
        if (!pages.length) pages.push(source);
        const isA5 = String(paper || '').toUpperCase() === 'A5';
        const w = isA5 ? 148 : 210, h = isA5 ? 210 : 297;
        const safeTitle = String(title || 'Prescription').replace(/[<>&"']/g, '');
        const frame = document.createElement('iframe');
        frame.style.position = 'fixed';
        frame.style.right = '0';
        frame.style.bottom = '0';
        frame.style.width = '0';
        frame.style.height = '0';
        frame.style.border = '0';
        document.body.appendChild(frame);
        const printWindow = frame.contentWindow;
        const appCssHref = document.querySelector('link[rel="stylesheet"][href*="app.css"]')?.href || '/app.css';
        const devFooter = withDeveloperFooter && this.showDeveloperFooterOnPrints
            ? `<div style="position:absolute;left:0;right:0;bottom:1.5mm;">${this.getDeveloperFooterHtml(false)}</div>` : '';
        // one sheet per page (a two-page pad, or a prescription that goes on to another page)
        const pageHtml = pages.map(page => {
            const outer = page.outerHTML, end = outer.lastIndexOf('</div>');
            return end > 0 ? outer.slice(0, end) + devFooter + outer.slice(end) : outer;
        }).join('');
        printWindow.document.write(`<!doctype html><html><head><meta charset="utf-8"><title>${safeTitle}</title>
        <link rel="stylesheet" href="${appCssHref}">
        <style>
            ${this.getDeveloperFooterCss()}
            @page { size: ${isA5 ? 'A5' : 'A4'} portrait; margin: 0; }
            * { -webkit-print-color-adjust: exact !important; print-color-adjust: exact !important; }
            html, body { margin: 0 !important; padding: 0 !important; background: #fff !important; width: ${w}mm; }
            body { height: ${h * pages.length}mm; overflow: hidden; }
            .rxc-page { margin: 0 !important; box-shadow: none !important; border: 0 !important; break-after: page; page-break-after: always; }
            .rxc-page:last-child { break-after: auto; page-break-after: auto; }
        </style></head><body>${pageHtml}</body></html>`);
        printWindow.document.close();
        const cleanup = () => {
            try { if (document.body.contains(frame)) document.body.removeChild(frame); } catch (e) {}
        };
        this._printWhenReady(printWindow, cleanup, null);
    },

    printElement: function (elementId, title) {
        if (elementId === 'patient-print' || elementId === 'patient-card-print') {
            return this.printPatientCard(elementId, title);
        }
        const source = document.getElementById(elementId);
        if (!source) return;
        this.fitTubeLabels(source);

        const safeTitle = String(title || 'Diagnostic Report').replace(/[<>&"']/g, '');
        const frame = document.createElement('iframe');
        frame.style.position = 'fixed';
        frame.style.right = '0';
        frame.style.bottom = '0';
        frame.style.width = '0';
        frame.style.height = '0';
        frame.style.border = '0';
        document.body.appendChild(frame);
        const printWindow = frame.contentWindow;
        const isTubeLabelBatch = source && source.classList.contains('lab-tube-label-batch');
        const isUniqueTubeLabel = !isTubeLabelBatch && (elementId === 'unique-tube-label' || (source && source.classList.contains('lab-unique-tube-label')));
        const labelWidth = Math.min(75, Math.max(30, Number(source.dataset.labelWidth) || 50));
        const labelHeight = Math.min(60, Math.max(25, Number(source.dataset.labelHeight) || 32));
        const isTubeLabel = isTubeLabelBatch || isUniqueTubeLabel || elementId === 'sample-sticker-print' || elementId === 'tube-label-print' || elementId === 'imaging-tag-print' || (source && (source.classList.contains('specimen-tube-label') || source.classList.contains('tube-labels-container') || source.classList.contains('sample-sticker-label') || source.classList.contains('imaging-study-tag')));
        const isThermal = !isTubeLabel && (elementId === 'pharmacy-thermal-print' || elementId === 'ticket-thermal-print' || (source && (source.classList.contains('pos-receipt-80mm') || !!source.querySelector('.pos-receipt-80mm, .pos-thermal-receipt, .thermal-sheet'))));
        const isA5 = !isTubeLabel && ((source && (source.classList.contains('a5-memo-sheet') || source.classList.contains('print-a5-sheet'))) || (elementId === 'diagnostic-print' && source && !source.classList.contains('print-a4-sheet')));
        const isLabReport = elementId === 'lab-report-print' || elementId === 'lab-machine-copy-print';
        const fitsA5Bill = isA5 && elementId === 'diagnostic-print';
        if (fitsA5Bill) {
            // Lay the bill out at its printed width (off screen) so its height can be measured before printing.
            frame.style.right = 'auto';
            frame.style.left = '-10000px';
            frame.style.width = '148mm';
            frame.style.height = '210mm';
        }
        const isPadReport = !!source.querySelector('.delta-pad-mode');
        const padFooterGapCm = isPadReport ? Math.min(5, Math.max(0,
            parseFloat(getComputedStyle(source.querySelector('.delta-pad-mode')).getPropertyValue('--lab-pad-footer-gap')) || 0)) : 0;
        const needsDevFooter = this.showDeveloperFooterOnPrints && !isTubeLabel && !source.hasAttribute('data-hide-developer-footer')
            && !source.querySelector('.print-dev-brand-footer');
        const devFooterHtml = needsDevFooter ? this.getDeveloperFooterHtml(isThermal) : '';
        // Print sheets wait hidden on the page (style="display:none"); the printed copy must show.
        const printable = source.cloneNode(true);
        if (printable.style && printable.style.display === 'none') printable.style.removeProperty('display');
        const printableHtml = printable.outerHTML;
        const appCssHref = document.querySelector('link[rel="stylesheet"][href*="app.css"]')?.href || '/app.css';
        const diagnosticCssHref = document.querySelector('link[rel="stylesheet"][href*="diagnostic-ui.css"]')?.href || '';
        const scopedCssHref = document.querySelector('link[rel="stylesheet"][href*="HPM.Web.styles.css"]')?.href || '';
        const stylesheetLinks = `<link rel="stylesheet" href="${appCssHref}">${diagnosticCssHref ? `\n        <link rel="stylesheet" href="${diagnosticCssHref}">` : ''}${scopedCssHref ? `\n        <link rel="stylesheet" href="${scopedCssHref}">` : ''}`;
        printWindow.document.write(`<!doctype html><html><head><meta charset="utf-8"><title>${safeTitle}</title>
        ${stylesheetLinks}
        <style>
            ${this.getDeveloperFooterCss()}
            ${isTubeLabelBatch ? `
            @page { size: ${labelWidth}mm ${labelHeight}mm; margin: 0; }
            * { box-sizing: border-box; -webkit-print-color-adjust: exact; print-color-adjust: exact; }
            html, body { margin: 0 !important; padding: 0 !important; width: ${labelWidth}mm !important; height: auto !important; min-height: 0 !important; background: white; color: black; font-family: Arial, sans-serif; }
            .lab-tube-label-batch { display: block !important; width: ${labelWidth}mm !important; height: auto !important; margin: 0 !important; padding: 0 !important; gap: 0 !important; }
            .lab-tube-label-batch .lab-unique-tube-label {
                display: block !important; width: ${labelWidth}mm !important; height: ${labelHeight}mm !important;
                min-height: ${labelHeight}mm !important; max-height: ${labelHeight}mm !important;
                margin: 0 !important; padding: 1.5mm !important; border: none !important; box-shadow: none !important;
                font-size: 8.5px; line-height: 1.2; overflow: hidden !important;
                break-after: page; page-break-after: always;
            }
            .lab-tube-label-batch .lab-unique-tube-label + .lab-unique-tube-label { break-before: page; page-break-before: always; }
            .lab-tube-label-batch .lab-unique-tube-label:last-child { break-after: auto; page-break-after: auto; }
            .lab-tube-label-batch .lab-unique-tube-label svg { display: block; width: 100%; max-width: 100%; height: 7.2mm; margin: 0.4mm auto; }
            ` : isUniqueTubeLabel ? `
            @page { size: ${labelWidth}mm ${labelHeight}mm; margin: 0; }
            * { box-sizing: border-box; }
            html, body { margin: 0 !important; padding: 0 !important; width: ${labelWidth}mm !important; height: ${labelHeight}mm !important; background: white; color: black; font-family: Arial, sans-serif; }
            .lab-unique-tube-label { width: ${labelWidth}mm !important; min-height: ${labelHeight}mm !important; padding: 1.5mm !important; border: none !important; box-shadow: none !important; font-size: 8.5px; line-height: 1.2; overflow-wrap: anywhere; }
            .lab-unique-tube-label svg { display: block; width: 100%; max-width: 100%; height: 7.2mm; margin: 0.4mm auto; }
            ` : isTubeLabel ? `
            @page { size: 40mm 20mm; margin: 0; }
            * { box-sizing: border-box !important; -webkit-print-color-adjust: exact !important; print-color-adjust: exact !important; }
            html, body {
                width: 40mm !important;
                height: 20mm !important;
                max-width: 40mm !important;
                margin: 0 !important;
                padding: 0 !important;
                font-family: Arial, -apple-system, BlinkMacSystemFont, 'Segoe UI', sans-serif !important;
                font-size: 7px !important;
                background: #ffffff !important;
                color: #000000 !important;
            }
            .sample-sticker-label, .specimen-tube-label {
                width: 40mm !important;
                height: 20mm !important;
                margin: 0 auto !important;
                padding: 1.2mm 1.5mm !important;
                border: none !important;
                display: flex !important;
                flex-direction: column !important;
                justify-content: space-between !important;
                overflow: hidden !important;
                box-sizing: border-box !important;
            }
            ` : isThermal ? `
            @page { size: 80mm auto; margin: 3mm 2mm; }
            * { box-sizing: border-box !important; -webkit-print-color-adjust: exact !important; print-color-adjust: exact !important; }
            html, body {
                width: 76mm !important;
                max-width: 76mm !important;
                margin: 0 auto !important;
                padding: 0 !important;
                font-family: 'Courier New', Courier, monospace, system-ui;
                font-size: 11px !important;
                color: #000000 !important;
                background: #ffffff !important;
            }
            .pos-receipt-80mm {
                display: block !important; /* the on-screen copy is hidden with display:none */
                width: 100% !important;
                max-width: 100% !important;
                padding: 0 !important;
                box-shadow: none !important;
                border: none !important;
            }
            .pos-receipt-80mm table { width: 100% !important; font-size: 10.5px !important; }
            ` : isA5 ? `
            @page { size: A5 portrait; margin: 10mm 7mm 8mm 7mm; } /* top room so printers with a wide unprintable edge do not cut the hospital name */
            * { box-sizing: border-box !important; -webkit-print-color-adjust: exact !important; print-color-adjust: exact !important; }
            html, body {
                background: #ffffff !important;
                margin: 0 !important;
                padding: 0 !important;
                font-family: Arial, 'Helvetica Neue', Helvetica, 'Segoe UI', sans-serif !important;
                font-size: 10px !important;
                color: #0f172a !important;
                width: 100% !important;
                max-width: 134mm !important;
                margin: 0 auto !important;
            }
            body {
                display: block !important;
                padding: 2mm 0 !important;
            }
            .a5-memo-sheet, .print-a5-sheet {
                width: 100% !important;
                max-width: 134mm !important;
                margin: 0 !important;
                padding: 0 !important;
                box-shadow: none !important;
                border: none !important;
                min-height: auto !important;
            }
            ` : `
            @page { size: A4 portrait; margin: 8mm 10mm 10mm 10mm; }
            * { box-sizing: border-box !important; print-color-adjust: exact !important; }
            html, body { 
                background: #ffffff !important; 
                margin: 0; 
                padding: 0; 
                font-family: 'Inter', system-ui, -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, sans-serif; 
                font-size: 12px; 
                color: #0f172a; 
                height: 100%; 
                min-height: 100%; 
            }
            body {
                display: flex;
                flex-direction: column;
                min-height: 100%;
            }
            `}
            ${!isA5 ? `
            .print-document, .print-sheet, .clinical-report-sheet, .a4-page-sheet { 
                width: 100% !important; 
                max-width: 100% !important; 
                min-height: 260mm !important; 
                box-shadow: none !important; 
                border: none !important; 
                padding: 0 !important; 
                background: #ffffff !important; 
                display: flex !important; 
                flex-direction: column !important; 
                justify-content: space-between !important; 
                flex: 1 0 auto !important; 
                box-sizing: border-box !important; 
            }
            ` : ''}
            /* fallback */
            .dummy-placeholder { width: 100% !important; 
                max-width: 100% !important; 
                min-height: 260mm !important; 
                box-shadow: none !important; 
                border: none !important; 
                padding: 0 !important; 
                background: #ffffff !important; 
                display: flex !important;
                flex-direction: column !important;
                justify-content: space-between !important;
                flex: 1 0 auto !important;
                box-sizing: border-box !important;
            }
            .print-document-footer {
                margin-top: auto !important;
                page-break-inside: avoid !important;
                padding-top: 24px !important;
            }
            ${isLabReport ? `
            @page {
                size: A4 portrait;
                margin: 6mm 9mm 10mm 9mm;
                @bottom-right {
                    content: "Page " counter(page) " of " counter(pages);
                    color: #64748b;
                    font-family: Arial, sans-serif;
                    font-size: 8pt;
                }
            }
            .delta-paged-report > thead { display: table-header-group !important; }
            .delta-paged-report > tbody { display: table-row-group !important; }
            .delta-paged-report > tfoot { display: table-footer-group !important; }
            .delta-report-sheet { page-break-inside: auto !important; }
            ` : ''}
            ${isPadReport ? `
            @page { margin-top: 0; margin-bottom: ${padFooterGapCm}cm; }
            .delta-report-sheet.delta-pad-mode, #department-reports-print .delta-report-sheet.delta-pad-mode {
                padding-top: 0 !important; padding-bottom: 0 !important;
                min-height: calc(297mm - ${padFooterGapCm}cm) !important;
            }
            .print-document:has(.delta-pad-mode), .print-sheet:has(.delta-pad-mode) { min-height: 0 !important; }
            ` : ''}
            button, .btn, .no-print { display: none !important; }
        </style></head><body>${printableHtml}</body></html>`);
        printWindow.document.close();

        if (devFooterHtml) {
            const doc = printWindow.document;
            const target = doc.querySelector('.pos-receipt-80mm, .pos-thermal-receipt')
                || doc.querySelector('.a5-memo-sheet, .print-a5-sheet')
                || doc.querySelector('.delta-report-sheet, .clinical-report-sheet, .a4-page-sheet')
                || doc.querySelector('.print-sheet')
                || doc.querySelector('.print-document')
                || doc.body;
            if (target && !target.querySelector('.print-dev-brand-footer')) {
                target.insertAdjacentHTML('beforeend', devFooterHtml);
            }
        }
        
        const cleanup = () => {
            try {
                if (document.body.contains(frame)) {
                    document.body.removeChild(frame);
                }
            } catch (e) {}
        };
        this._printWhenReady(printWindow, cleanup, fitsA5Bill ? () => this._fitA5Bill(printWindow) : null);
    },

    downloadFile: function (fileName, contentType, base64Data) {
        try {
            const byteCharacters = atob(base64Data);
            const byteNumbers = new Array(byteCharacters.length);
            for (let i = 0; i < byteCharacters.length; i++) {
                byteNumbers[i] = byteCharacters.charCodeAt(i);
            }
            const byteArray = new Uint8Array(byteNumbers);
            const blob = new Blob([byteArray], { type: contentType });
            const url = URL.createObjectURL(blob);
            const link = document.createElement('a');
            link.href = url;
            link.download = fileName;
            document.body.appendChild(link);
            link.click();
            document.body.removeChild(link);
            setTimeout(() => URL.revokeObjectURL(url), 2000);
        } catch (e) {
            console.error('File download failed:', e);
        }
    },

    printDoctorList: function (title, subtitle, metaText, tableHtml) {
        const frame = document.createElement('iframe');
        frame.style.position = 'fixed';
        frame.style.right = '0';
        frame.style.bottom = '0';
        frame.style.width = '0';
        frame.style.height = '0';
        frame.style.border = '0';
        document.body.appendChild(frame);
        const printWindow = frame.contentWindow;

        printWindow.document.write(`<!doctype html>
<html>
<head>
    <meta charset="utf-8">
    <title>${title || 'Doctors Directory'}</title>
    <style>
        @page { size: A4 landscape; margin: 8mm 10mm; }
        * { box-sizing: border-box !important; print-color-adjust: exact !important; -webkit-print-color-adjust: exact !important; }
        body {
            font-family: 'Segoe UI', -apple-system, BlinkMacSystemFont, Roboto, sans-serif;
            margin: 0;
            padding: 0;
            color: #0f172a;
            font-size: 9pt;
            background: #ffffff;
        }
        .print-header {
            text-align: center;
            border-bottom: 2px solid #0284c7;
            padding-bottom: 6px;
            margin-bottom: 8px;
        }
        .print-title {
            font-size: 15pt;
            font-weight: 800;
            color: #0f172a;
            margin: 0;
        }
        .print-sub {
            font-size: 10pt;
            color: #0369a1;
            font-weight: 700;
            margin: 2px 0 0;
        }
        .print-meta-bar {
            display: flex;
            justify-content: space-between;
            font-size: 8pt;
            color: #64748b;
            margin-bottom: 8px;
            font-weight: 600;
            border-bottom: 1px solid #e2e8f0;
            padding-bottom: 4px;
        }
        table {
            width: 100%;
            border-collapse: collapse;
            font-size: 8pt;
        }
        th {
            background: #f1f5f9 !important;
            color: #1e293b;
            font-weight: 750;
            text-align: left;
            padding: 5px 6px;
            border: 1px solid #cbd5e1;
            text-transform: uppercase;
            font-size: 7.5pt;
            letter-spacing: 0.3px;
        }
        td {
            padding: 4px 6px;
            border: 1px solid #e2e8f0;
            vertical-align: middle;
        }
        tr:nth-child(even) td {
            background: #f8fafc !important;
        }
        .text-center { text-align: center; }
        .badge-perm { color: #0369a1; font-weight: 700; }
        .badge-res { color: #7e22ce; font-weight: 700; }
        .badge-cont { color: #92400e; font-weight: 700; }
        .badge-active { color: #166534; font-weight: 750; }
        .badge-inactive { color: #dc2626; font-weight: 750; }
        .priority-star { color: #854d0e; font-weight: 800; }
        .print-footer {
            margin-top: 10px;
            font-size: 7.5pt;
            color: #94a3b8;
            display: flex;
            justify-content: space-between;
            border-top: 1px solid #e2e8f0;
            padding-top: 4px;
        }
        ${this.getDeveloperFooterCss()}
    </style>
</head>
<body>
    <div class="print-header">
        <h1 class="print-title">${title || 'Delta Medical College & Hospital'}</h1>
        <p class="print-sub">${subtitle || 'Doctors Directory & Priority Schedule'}</p>
    </div>
    <div class="print-meta-bar">
        <span>${metaText || ''}</span>
        <span>Generated: ${new Date().toLocaleString()}</span>
    </div>
    ${tableHtml}
    <div class="print-footer">
        <span>Delta Medical College Hospital Information System</span>
        <span>Page 1</span>
    </div>
    ${this.getDeveloperFooterHtml(false)}
</body>
</html>`);
        printWindow.document.close();

        const cleanup = () => {
            try {
                if (document.body.contains(frame)) {
                    document.body.removeChild(frame);
                }
            } catch (e) {}
        };
        this._printWhenReady(printWindow, cleanup);
    },

    initDoctorInfiniteScroll: function (containerId, listId, dotNetRef) {
        this._doctorScrollDotNetRef = dotNetRef;
        this._doctorSearchContainerId = containerId;
        this._doctorSuggestionsListId = listId;

        if (!this._doctorOutsideClickHandler) {
            this._doctorOutsideClickHandler = (event) => {
                const container = document.getElementById(this._doctorSearchContainerId);
                const list = document.getElementById(this._doctorSuggestionsListId);
                if (!container || !list) return;
                const target = event.target instanceof Element ? event.target : (event.target ? event.target.parentElement : null);
                if (target && container.contains(target)) {
                    return;
                }
                if (this._doctorScrollDotNetRef) {
                    this._doctorScrollDotNetRef.invokeMethodAsync('CloseDoctorSuggestionsFromJs').catch(() => {});
                }
            };
            document.addEventListener('pointerdown', this._doctorOutsideClickHandler, true);
        }

        const listEl = document.getElementById(listId);
        if (listEl && !listEl._hpmScrollAttached) {
            listEl._hpmScrollAttached = true;
            listEl.addEventListener('scroll', () => {
                if (listEl._hpmLoadingMore) return;
                const remaining = listEl.scrollHeight - listEl.scrollTop - listEl.clientHeight;
                if (remaining <= 70) {
                    listEl._hpmLoadingMore = true;
                    if (this._doctorScrollDotNetRef) {
                        this._doctorScrollDotNetRef.invokeMethodAsync('LoadMoreDoctorsFromJs')
                            .catch(() => {})
                            .finally(() => {
                                listEl._hpmLoadingMore = false;
                            });
                    } else {
                        listEl._hpmLoadingMore = false;
                    }
                }
            }, { passive: true });
        }
    },

    resetDoctorScrollTop: function (listId) {
        const listEl = document.getElementById(listId);
        if (listEl) {
            listEl.scrollTop = 0;
            listEl._hpmLoadingMore = false;
        }
    },

    disposeDoctorInfiniteScroll: function () {
        if (this._doctorOutsideClickHandler) {
            document.removeEventListener('pointerdown', this._doctorOutsideClickHandler, true);
            this._doctorOutsideClickHandler = null;
        }
        this._doctorScrollDotNetRef = null;
    },

    initPatientIdScroll: function (listId, dotNetRef, methodName) {
        const listEl = document.getElementById(listId);
        if (!listEl) return;
        if (listEl._hpmPatientScrollAttached) return;
        listEl._hpmPatientScrollAttached = true;
        listEl.addEventListener('scroll', () => {
            if (listEl._hpmPatientLoadingMore) return;
            const remaining = listEl.scrollHeight - listEl.scrollTop - listEl.clientHeight;
            if (remaining <= 80) {
                listEl._hpmPatientLoadingMore = true;
                if (dotNetRef) {
                    dotNetRef.invokeMethodAsync(methodName || 'LoadMorePatientsFromJs')
                        .catch(() => {})
                        .finally(() => {
                            setTimeout(() => {
                                listEl._hpmPatientLoadingMore = false;
                            }, 150);
                        });
                } else {
                    listEl._hpmPatientLoadingMore = false;
                }
            }
        }, { passive: true });
    },

    resetPatientIdScrollTop: function (listId) {
        const listEl = document.getElementById(listId);
        if (listEl) {
            listEl.scrollTop = 0;
            listEl._hpmPatientLoadingMore = false;
        }
    },

    initTableAutoScroll: function (elementId, dotNetRef, methodName) {
        var attach = function () {
            var el = document.getElementById(elementId);
            if (!el) {
                setTimeout(function () {
                    var retryEl = document.getElementById(elementId);
                    if (retryEl && dotNetRef) {
                        window.hpm.initTableAutoScroll(elementId, dotNetRef, methodName);
                    }
                }, 150);
                return;
            }

            if (el._hpmTableScrollHandler) {
                el.removeEventListener('scroll', el._hpmTableScrollHandler);
            }

            el._hpmTableScrollLoading = false;
            el._hpmTableScrollHandler = function () {
                if (el._hpmTableScrollLoading) return;
                var remaining = el.scrollHeight - el.scrollTop - el.clientHeight;
                if (remaining <= 120) {
                    el._hpmTableScrollLoading = true;
                    dotNetRef.invokeMethodAsync(methodName || 'LoadNextPageFromScroll')
                        .then(function () {
                            setTimeout(function () {
                                el._hpmTableScrollLoading = false;
                            }, 250);
                        })
                        .catch(function () {
                            el._hpmTableScrollLoading = false;
                        });
                }
            };

            el.addEventListener('scroll', el._hpmTableScrollHandler, { passive: true });
        };

        if (document.readyState === 'loading') {
            document.addEventListener('DOMContentLoaded', attach, { once: true });
        } else {
            attach();
        }
    },

    disposeTableAutoScroll: function (elementId) {
        var el = document.getElementById(elementId);
        if (el && el._hpmTableScrollHandler) {
            el.removeEventListener('scroll', el._hpmTableScrollHandler);
            el._hpmTableScrollHandler = null;
            el._hpmTableScrollLoading = false;
        }
    },

    scrollElementToTop: function (elementId) {
        var el = document.getElementById(elementId);
        if (el) {
            el.scrollTo({ top: 0, behavior: 'smooth' });
        }
    },

    // Keeps the keyboard-highlighted row of a dropdown/list visible.
    scrollActiveIntoView: function (containerSelector, activeSelector) {
        var box = document.querySelector(containerSelector);
        if (!box) return;
        var active = box.querySelector(activeSelector || '.is-active');
        if (active && active.scrollIntoView) active.scrollIntoView({ block: 'nearest' });
    },

    // Page-level hotkeys (F2 / F4 / F9 / Esc) that work even when focus is outside the page root.
    attachPageHotkeys: function (dotNetRef, keys) {
        window.hpm.detachPageHotkeys();
        var wanted = (keys || []).map(function (k) { return k.toLowerCase(); });
        window.hpm._pageHotkeyHandler = function (e) {
            var key = (e.key || '').toLowerCase();
            if (wanted.indexOf(key) < 0) return;
            var isFKey = /^f\d{1,2}$/.test(key);
            if (!isFKey && key !== 'escape') {
                // Plain keys (arrows, + / -, Delete) never steal typing: skip them inside text fields,
                // except an empty medicine-search box on the POS (so the cashier can drive the cart from there).
                var t = e.target;
                var editable = t && (t.isContentEditable || /^(input|textarea|select)$/i.test(t.tagName || ''));
                var emptySearch = t && t.id === 'px-med-search' && !t.value;
                if (editable && !emptySearch) return;
                if (e.ctrlKey || e.altKey || e.metaKey) return;
                e.preventDefault();
            }
            if (isFKey) e.preventDefault();
            dotNetRef.invokeMethodAsync('OnPageHotkey', e.key);
        };
        document.addEventListener('keydown', window.hpm._pageHotkeyHandler, true);
        window.hpm._pageHotkeyToken = (window.hpm._pageHotkeyToken || 0) + 1;
        return window.hpm._pageHotkeyToken;
    },

    // Background polls skip their work while the tab is hidden (another tab, minimised window).
    isPageVisible: function () {
        return document.visibilityState !== 'hidden';
    },

    // Pass the token attachPageHotkeys returned to remove only your own handler (a newer page may own it now).
    detachPageHotkeys: function (token) {
        if (token && token !== window.hpm._pageHotkeyToken) return;
        if (window.hpm._pageHotkeyHandler) {
            document.removeEventListener('keydown', window.hpm._pageHotkeyHandler, true);
            window.hpm._pageHotkeyHandler = null;
        }
    }
};

// Global auto-case formatter for forms (Title Case for Names & Address, Lowercase for Email)
(function () {
    function formatTitleCase(val) {
        if (!val) return val;
        return val.replace(/(^|[\s\-\.\/,])([a-z])/g, function (match, sep, char) {
            return sep + char.toUpperCase();
        });
    }

    document.addEventListener('input', function (e) {
        const el = e.target;
        if (!el || !(el instanceof HTMLInputElement || el instanceof HTMLTextAreaElement)) return;
        const autocase = el.getAttribute('data-autocase');
        if (!autocase) return;

        if (autocase === 'title') {
            const val = el.value;
            if (!val) return;
            const formatted = formatTitleCase(val);
            if (formatted !== val) {
                const start = el.selectionStart;
                const end = el.selectionEnd;
                el.value = formatted;
                if (start !== null && end !== null) {
                    el.setSelectionRange(start, end);
                }
                el.dispatchEvent(new Event('change', { bubbles: true }));
            }
        } else if (autocase === 'email') {
            const val = el.value;
            if (!val) return;
            const formatted = val.toLowerCase();
            if (formatted !== val) {
                const start = el.selectionStart;
                const end = el.selectionEnd;
                el.value = formatted;
                if (start !== null && end !== null) {
                    el.setSelectionRange(start, end);
                }
                el.dispatchEvent(new Event('change', { bubbles: true }));
            }
        }
    }, true);
})();

(function () {
    function syncFullscreenIcon() {
        var isFs = !!(document.fullscreenElement || document.webkitFullscreenElement);
        var enterIcon = document.getElementById('hpm-fs-enter');
        var exitIcon = document.getElementById('hpm-fs-exit');
        if (enterIcon) enterIcon.style.display = isFs ? 'none' : 'block';
        if (exitIcon) exitIcon.style.display = isFs ? 'block' : 'none';
    }

    window.hpmToggleFullscreen = function () {
        var doc = document;
        var el = doc.documentElement;
        if (doc.fullscreenElement || doc.webkitFullscreenElement) {
            if (doc.exitFullscreen) doc.exitFullscreen();
            else if (doc.webkitExitFullscreen) doc.webkitExitFullscreen();
        } else {
            if (el.requestFullscreen) el.requestFullscreen();
            else if (el.webkitRequestFullscreen) el.webkitRequestFullscreen();
        }
    };

    window.hpmToggleElementFullscreen = function (elementId) {
        var doc = document;
        var current = doc.fullscreenElement || doc.webkitFullscreenElement;
        if (current) {
            if (doc.exitFullscreen) return doc.exitFullscreen();
            if (doc.webkitExitFullscreen) return doc.webkitExitFullscreen();
            return;
        }

        var el = doc.getElementById(elementId);
        if (!el) return;
        if (el.requestFullscreen) return el.requestFullscreen();
        if (el.webkitRequestFullscreen) return el.webkitRequestFullscreen();
    };

    document.addEventListener('fullscreenchange', syncFullscreenIcon);
    document.addEventListener('webkitfullscreenchange', syncFullscreenIcon);
})();


document.addEventListener('click', (event) => {
    const menu = document.querySelector('details.dtm-more[open]');
    if (!menu) return;
    if (!menu.contains(event.target) || event.target.closest('.dtm-more-action')) {
        menu.open = false;
    }
}, true);

// Esc closes any open dropdown menu (mega menus, settings, user menu) or investigation modal by clicking its backdrop,
// so Blazor's own close handler runs. Ignored while typing in a field inside an open dialog.
document.addEventListener('keydown', function (e) {
    if (e.key !== 'Escape') return;
    const moreMenu = document.querySelector('details.dtm-more[open]');
    if (moreMenu && !moreMenu.querySelector('.bu-modal-backdrop')) {
        moreMenu.open = false;
        e.preventDefault();
        return;
    }
    var backdrop = document.querySelector('.phx-scrim, .legacy-menu-backdrop, .header-backoffice-backdrop, .header-settings-backdrop, .user-dropdown-backdrop');
    if (backdrop) { backdrop.click(); e.preventDefault(); return; }
    const dtmBackdrops = document.querySelectorAll('.dtm-modal-backdrop');
    if (dtmBackdrops.length > 0) {
        dtmBackdrops[dtmBackdrops.length - 1].click();
        e.preventDefault();
    }
});
// Interactive public booking forms need a token and its browser cookie together.
window.hpmPublicBookingToken = async function () {
    const response = await fetch('/book-appointment/token', {
        credentials: 'same-origin',
        cache: 'no-store',
        headers: { 'Accept': 'application/json' }
    });
    if (!response.ok) throw new Error('Could not initialize appointment form');
    const data = await response.json();
    if (!data.requestToken) throw new Error('Appointment form token is missing');
    return data.requestToken;
};

window.hpmPatientDocuments = {
    preview(id) {
        const sheet = document.getElementById(id);
        if (!sheet) return;
        const heading = sheet.closest('.pd-preview')?.querySelector('h3');
        if (heading) { heading.tabIndex = -1; heading.focus({ preventScroll: true }); }
        sheet.closest('.pd-preview')?.scrollIntoView({ block: 'start', behavior: 'instant' });
    },
    open() {
        this.close();
        const modal = document.getElementById('patient-documents-modal');
        if (!modal) return;
        this.previousFocus = document.activeElement;
        this.overflow = document.body.style.overflow;
        document.body.style.overflow = 'hidden';
        this.trap = event => {
            if (event.key !== 'Tab') return;
            const items = [...modal.querySelectorAll('button:not(:disabled), a[href], input:not([type="hidden"]):not(:disabled), select:not(:disabled), textarea:not(:disabled), [tabindex="0"]')].filter(x => x.getClientRects().length);
            const first = items[0], last = items[items.length - 1];
            if (!first) { event.preventDefault(); modal.focus(); return; }
            if (event.shiftKey && (document.activeElement === first || !modal.contains(document.activeElement))) { event.preventDefault(); last.focus(); }
            else if (!event.shiftKey && (document.activeElement === last || !modal.contains(document.activeElement))) { event.preventDefault(); first.focus(); }
        };
        document.addEventListener('keydown', this.trap);
        (modal.querySelector('#pd-query') || modal).focus();
    },
    close() {
        if (this.trap) {
            document.removeEventListener('keydown', this.trap);
            document.body.style.overflow = this.overflow || '';
            if (this.previousFocus?.isConnected) this.previousFocus.focus();
        }
        this.trap = null;
        this.previousFocus = null;
    }
};

// Enter moves to the next field instead of submitting the form: put data-enter-next="<id>" on an input.
document.addEventListener('keydown', function (e) {
    if (e.key !== 'Enter' || e.shiftKey || e.ctrlKey || e.altKey || e.metaKey || e.isComposing) return;
    var el = e.target instanceof Element ? e.target.closest('[data-enter-next]') : null;
    if (!el) return;
    var next = document.getElementById(el.getAttribute('data-enter-next'));
    if (!next) return;
    e.preventDefault();
    next.focus();
    if (next.select && next.tagName === 'INPUT') next.select();
});

// Hands-free USB/HID barcode scanner listener for Pathology & Lab Results.
// Captures rapid scanner input anywhere on the page (no need to click an input box)
// while safely ignoring normal typing inside form controls or open modals.
// The scanned-bill popup: focus its main button (Enter answers it, Esc closes it).
window.hpmBillScan = {
    focus: function (dialog) {
        if (!dialog) return;
        const target = dialog.querySelector('[data-bsh-primary]') || dialog;
        try { target.focus({ preventScroll: true }); } catch (_) { target.focus(); }
    }
};

window.hpmLabScanner = (function () {
    let dotNetRef = null;
    // Lab staff only: receives tube barcodes scanned on pages that do not handle scans themselves.
    let tubeReceiverRef = null;
    // Every signed-in user: decides what a scanned bill barcode does (print, popup, results or billing).
    let billScanRef = null;
    let handler = null;
    let buffer = '';
    let firstKeyAt = 0;
    let lastKeyAt = 0;
    let resetTimer = null;
    let autoSubmitTimer = null;
    let lastDispatchedCode = '';
    let lastDispatchedAt = 0;

    function isEditableElement(el) {
        if (!el || !(el instanceof Element)) return false;
        const tag = el.tagName;
        if (tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT') return true;
        if (el.isContentEditable) return true;
        return Boolean(el.closest('input, textarea, select, [contenteditable="true"]'));
    }

    function hasOpenModal() {
        return Boolean(document.querySelector('.results-entry-modal, .tickets-modal-backdrop, .patient-modal-backdrop, .modal-backdrop'));
    }

    function clearState() {
        buffer = '';
        firstKeyAt = 0;
        lastKeyAt = 0;
        if (resetTimer) { clearTimeout(resetTimer); resetTimer = null; }
        if (autoSubmitTimer) { clearTimeout(autoSubmitTimer); autoSubmitTimer = null; }
    }

    // A bill barcode (B + bill number, as printed on the diagnostic receipt) scanned on any other page opens
    // that bill in Diagnostic Billing. The billing page handles its own scans.
    function billIdFromCode(code) {
        const match = /^B(\d{6,12})$/i.exec(code);
        return match ? Number(match[1]) : 0;
    }

    // A printed report's barcode (R + bill number): at the delivery counter it takes the copy in;
    // anyone else gets what the bill barcode would do.
    function reportBillIdFromCode(code) {
        const match = /^R(\d{6,12})$/i.exec(code);
        return match ? Number(match[1]) : 0;
    }

    // Same rule as LabSampleCode.IsTubeBarcode: 10 or 12 digits, not starting with 0.
    function isTubeCode(code) {
        return /^[1-9](?:\d{9}|\d{11})$/.test(code);
    }

    function onBillingPage() {
        return /^\/diagnostic\/billing\/?$/i.test(location.pathname);
    }

    function openBill(billId) {
        const url = '/diagnostic/billing?bill=' + billId;
        try { window.hpmLabScanner.playBeep('opened'); } catch (_) {}
        if (window.Blazor && typeof window.Blazor.navigateTo === 'function') window.Blazor.navigateTo(url);
        else location.href = url;
    }

    // The server answers "billing" when the bill should open in Diagnostic Billing as before
    // (money due, or no lab report); anything else it has handled itself.
    function handleBill(billId, code, report) {
        billScanRef.invokeMethodAsync(report ? 'HandleReportScanAsync' : 'HandleBillScanAsync', billId)
            .catch(() => 'billing')
            .then(function (answer) {
                if (answer !== 'billing') return;
                if (!onBillingPage()) openBill(billId);
                else if (dotNetRef) dotNetRef.invokeMethodAsync('HandleBarcodeScanAsync', code).catch(() => {});
            });
    }

    // True when the code was taken (by the page or by opening a bill).
    function dispatchCode(code) {
        const trimmed = (code || '').trim();
        clearState();
        if (trimmed.length < 6) return false;
        const reportBillId = billScanRef ? reportBillIdFromCode(trimmed) : 0;
        if (reportBillId) {
            const now = Date.now();
            if (trimmed === lastDispatchedCode && now - lastDispatchedAt < 1200) { lastDispatchedAt = now; return true; }
            lastDispatchedCode = trimmed;
            lastDispatchedAt = now;
            handleBill(reportBillId, 'B' + trimmed.slice(1), true);
            return true;
        }
        const billId = billIdFromCode(trimmed);
        const tube = !billId && !dotNetRef && Boolean(tubeReceiverRef) && isTubeCode(trimmed);
        if (!billId && !dotNetRef && !tube) return false;
        if (billId && onBillingPage() && !dotNetRef && !billScanRef) return false;
        const now = Date.now();
        // A scanner held over a barcode repeats it; each repeat keeps the window open.
        if (trimmed === lastDispatchedCode && now - lastDispatchedAt < 1200) { lastDispatchedAt = now; return true; }
        lastDispatchedCode = trimmed;
        lastDispatchedAt = now;
        if (billId && billScanRef) handleBill(billId, trimmed);
        else if (billId && !onBillingPage()) openBill(billId);
        else if (tube) tubeReceiverRef.invokeMethodAsync('HandleTubeScanAsync', trimmed).catch(() => {});
        else dotNetRef.invokeMethodAsync('HandleBarcodeScanAsync', trimmed).catch(() => {});
        return true;
    }

    // A scanner held in front of a barcode sends the same code again and again. In a text field the first
    // scan stays; the same code arriving again within a moment is taken back out (and its Enter dropped).
    const RepeatWindowMs = 1500;
    const fieldBurst = { el: null, text: '', first: 0, last: 0, before: '', timer: null };
    let lastFieldScan = { code: '', at: 0 };

    function isTextField(el) {
        if (el instanceof HTMLTextAreaElement) return true;
        return el instanceof HTMLInputElement && /^(text|search|tel|number|email|url|password)$/i.test(el.type || 'text');
    }

    function setFieldValue(el, value) {
        const proto = el instanceof HTMLTextAreaElement ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
        Object.getOwnPropertyDescriptor(proto, 'value').set.call(el, value);
        el.dispatchEvent(new Event('input', { bubbles: true }));
        el.dispatchEvent(new Event('change', { bubbles: true }));
    }

    // True when the burst was a repeated scan and has been removed.
    function finishFieldBurst() {
        const el = fieldBurst.el, text = fieldBurst.text, before = fieldBurst.before;
        const gaps = text.length > 1 ? (fieldBurst.last - fieldBurst.first) / (text.length - 1) : 999;
        if (fieldBurst.timer) clearTimeout(fieldBurst.timer);
        fieldBurst.el = null; fieldBurst.text = ''; fieldBurst.timer = null;
        if (!el || text.length < 4 || gaps > 35) return false;
        const code = repeatedUnit(text);
        const now = Date.now();
        const repeat = code === lastFieldScan.code && now - lastFieldScan.at < RepeatWindowMs;
        lastFieldScan = { code, at: now };
        if (repeat) {
            if (el.value !== before) setFieldValue(el, before);
            return true;
        }
        // Scans that ran together with no gap ("B1234B1234"): keep one copy.
        if (code !== text && el.value.includes(text)) setFieldValue(el, el.value.replace(text, code));
        return false;
    }

    // "AB12AB12AB12" → "AB12"; anything else comes back unchanged.
    function repeatedUnit(text) {
        for (let n = 4; n <= text.length / 2; n++) {
            if (text.length % n === 0 && text === text.slice(0, n).repeat(text.length / n)) return text.slice(0, n);
        }
        return text;
    }

    function trackFieldKey(e) {
        const el = e.target;
        if (!isTextField(el)) return false;
        const now = Date.now();
        if (e.key === 'Enter' || e.key === 'Tab') {
            if (fieldBurst.el === el && finishFieldBurst()) {
                e.preventDefault();
                e.stopPropagation();
                return true;
            }
            return false;
        }
        if (!e.key || e.key.length !== 1) return false;
        if (fieldBurst.el !== el || now - fieldBurst.last > 50) {
            if (fieldBurst.el) finishFieldBurst();
            fieldBurst.el = el; fieldBurst.text = ''; fieldBurst.first = now; fieldBurst.before = el.value;
        }
        fieldBurst.text += e.key;
        fieldBurst.last = now;
        if (fieldBurst.timer) clearTimeout(fieldBurst.timer);
        fieldBurst.timer = setTimeout(finishFieldBurst, 80);
        return false;
    }

    // Wanted: a page listens for scans, the code may be a bill barcode, or (for lab staff) a tube barcode.
    function wanted(code) {
        return Boolean(dotNetRef) || /^[BR]\d*$/i.test(code) || (Boolean(tubeReceiverRef) && /^\d{1,12}$/.test(code));
    }

    // Installed once for every page, so a bill barcode works wherever the user is.
    handler = function (e) {
        if (e.ctrlKey || e.altKey || e.metaKey || e.isComposing) return;
        if (trackFieldKey(e)) return;
        if (hasOpenModal() || isEditableElement(e.target) || isEditableElement(document.activeElement)) {
            clearState();
            return;
        }

        const now = Date.now();
        if (e.key === 'Enter' || e.key === 'Tab') {
            if (buffer.length >= 6 && (now - lastKeyAt) <= 300 && wanted(buffer) && dispatchCode(buffer)) {
                e.preventDefault();
                e.stopPropagation();
            } else {
                clearState();
            }
            return;
        }

        if (!e.key || e.key.length !== 1) return;

        if (buffer.length > 0 && (now - lastKeyAt) > 180) {
            clearState();
        }
        if (buffer.length === 0) firstKeyAt = now;
        buffer += e.key;
        lastKeyAt = now;
        if (!wanted(buffer)) { clearState(); return; }

        if (resetTimer) clearTimeout(resetTimer);
        resetTimer = setTimeout(clearState, 450);

        // Fallback for scanners configured without a trailing Enter key:
        // if a complete Patient ID (P...), Bill No (B...), or Tube barcode (10-12 digits)
        // arrives at scanner speed, dispatch after brief idle.
        if (autoSubmitTimer) clearTimeout(autoSubmitTimer);
        if (/^(?:[PBDR]\d{6,12}|\d{10,12})$/i.test(buffer)) {
            const avgMs = buffer.length > 1 ? (lastKeyAt - firstKeyAt) / (buffer.length - 1) : 0;
            if (avgMs <= 80) {
                const candidate = buffer;
                autoSubmitTimer = setTimeout(function () {
                    if (buffer === candidate && !hasOpenModal()) {
                        dispatchCode(candidate);
                    }
                }, 240);
            }
        }
    };
    document.addEventListener('keydown', handler, true);

    return {
        register: function (ref) {
            clearState();
            dotNetRef = ref;
        },

        unregister: function () {
            dotNetRef = null;
            clearState();
        },

        registerTubeReceiver: function (ref) {
            tubeReceiverRef = ref;
        },

        unregisterTubeReceiver: function () {
            tubeReceiverRef = null;
        },

        registerBillScanHandler: function (ref) {
            billScanRef = ref;
        },

        unregisterBillScanHandler: function () {
            billScanRef = null;
        },

        playBeep: function (kind) {
            try {
                const AudioCtx = window.AudioContext || window.webkitAudioContext;
                if (!AudioCtx) return;
                const ctx = new AudioCtx();
                const playTone = (freq, startOffset, duration) => {
                    const osc = ctx.createOscillator();
                    const gain = ctx.createGain();
                    osc.type = kind === 'error' ? 'sawtooth' : 'sine';
                    osc.frequency.setValueAtTime(freq, ctx.currentTime + startOffset);
                    gain.gain.setValueAtTime(0.08, ctx.currentTime + startOffset);
                    gain.gain.exponentialRampToValueAtTime(0.001, ctx.currentTime + startOffset + duration);
                    osc.connect(gain);
                    gain.connect(ctx.destination);
                    osc.start(ctx.currentTime + startOffset);
                    osc.stop(ctx.currentTime + startOffset + duration);
                };
                if (kind === 'error') {
                    playTone(240, 0, 0.18);
                } else if (kind === 'opened') {
                    playTone(660, 0, 0.08);
                    playTone(880, 0.09, 0.11);
                } else {
                    playTone(880, 0, 0.12);
                }
                setTimeout(() => { try { ctx.close(); } catch (_) {} }, 400);
            } catch (_) {}
        }
    };
})();

// ── Sign-in page helpers ──────────────────────────────────────────────
// The sign-in pages are plain server-rendered HTML (no live connection), so the
// language buttons and the show/hide buttons there work with this script alone.
(function () {
    var LANGUAGE_KEY = 'hpm_language';

    function isLanguage(code) { return code === 'en' || code === 'bn'; }

    function readStoredLanguage() {
        try { return localStorage.getItem(LANGUAGE_KEY); } catch (_) { return null; }
    }

    // The language cookie tells the server which language to render the sign-in page in.
    window.hpmRememberLanguage = function (code) {
        if (!isLanguage(code)) return;
        document.cookie = LANGUAGE_KEY + '=' + code + '; path=/; max-age=31536000; samesite=lax';
    };

    window.hpmSwitchLanguage = function (code) {
        if (!isLanguage(code)) return;
        try { localStorage.setItem(LANGUAGE_KEY, code); } catch (_) { }
        window.hpmRememberLanguage(code);
        window.location.reload();
    };

    // A language chosen before the cookie existed lives only in localStorage:
    // copy it into the cookie and, on a static page shown in the other language, reload once.
    var stored = readStoredLanguage();
    if (isLanguage(stored)) {
        var hadCookie = document.cookie.split('; ').some(function (c) { return c === LANGUAGE_KEY + '=' + stored; });
        window.hpmRememberLanguage(stored);
        var shown = document.querySelector('[data-hpm-static-page] [data-hpm-lang]');
        if (!hadCookie && shown && shown.getAttribute('data-hpm-lang') !== stored) {
            window.location.reload();
        }
    }

    // Show/hide buttons for password and phone fields: <button data-hpm-reveal="input-id">.
    document.addEventListener('click', function (event) {
        var button = event.target.closest && event.target.closest('[data-hpm-reveal]');
        if (!button || button.disabled) return;
        var input = document.getElementById(button.getAttribute('data-hpm-reveal'));
        if (!input) return;
        var reveal = input.type === 'password';
        input.type = reveal ? 'text' : 'password';
        button.setAttribute('aria-pressed', String(reveal));
        var label = button.getAttribute(reveal ? 'data-hide-label' : 'data-show-label');
        if (label) button.setAttribute('aria-label', label);
    });
})();

// ── Calm typing for live text boxes (site-wide) ───────────────────────
// Boxes that update the page on every keystroke (Blazor oninput) sent one server round trip per key.
// Over a slow connection that made typing lag, jump and re-render whole pages for each letter.
// Here the browser holds the keystrokes and sends the box's text once typing pauses. Enter, Tab,
// Esc, arrow keys, leaving the box, or clicking elsewhere send it at once, so scanners, Enter-to-next
// and Save always see the full text. Boxes with data-live-input or data-autocase are left as they were.
(function () {
    var PAUSE_MS = 250;
    // Keys that only edit the text keep waiting; any other key (Enter, Tab, Esc, Up/Down, F-keys, Ctrl+…) sends first.
    var EDIT_KEYS = { Backspace: 1, Delete: 1, ArrowLeft: 1, ArrowRight: 1, Home: 1, End: 1, Shift: 1, CapsLock: 1, Dead: 1, Process: 1, Unidentified: 1 };
    var TEXT_TYPES = { text: 1, search: 1, number: 1, tel: 1, email: 1, url: 1, password: 1 };
    var pending = new Map(); // box -> timer

    function isCalmBox(el) {
        if (!el || el.hasAttribute('data-live-input') || el.hasAttribute('data-autocase')) return false;
        if (el instanceof HTMLTextAreaElement) return true;
        return el instanceof HTMLInputElement && !!TEXT_TYPES[(el.type || 'text').toLowerCase()];
    }

    // The server's reply to a sent text arrives ~200 ms later. If the person kept typing meanwhile,
    // Blazor would write that older text back into the box and the newest letters would vanish.
    // While the box has focus, ignore a write that only repeats text we sent earlier but have
    // typed past. Any other value from the server (cleared box, formatted text) still applies.
    var NATIVE_VALUE = new Map([
        [HTMLInputElement.prototype, Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value')],
        [HTMLTextAreaElement.prototype, Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype, 'value')]
    ]);

    var ECHO_WINDOW_MS = 2000;
    function wasJustSent(el, text) {
        var now = Date.now();
        return el.__hpmSent.some(function (s) { return s.text === text && now - s.at < ECHO_WINDOW_MS; });
    }

    function guardStaleEchoes(el) {
        if (el.__hpmSent) return;
        var native = NATIVE_VALUE.get(el instanceof HTMLTextAreaElement ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype);
        if (!native || !native.get || !native.set) return;
        el.__hpmSent = [];
        Object.defineProperty(el, 'value', {
            configurable: true,
            get: function () { return native.get.call(el); },
            set: function (v) {
                var next = v == null ? '' : String(v);
                var current = native.get.call(el);
                if (next !== current && document.activeElement === el && wasJustSent(el, next)) return;
                native.set.call(el, v);
            }
        });
        el.addEventListener('blur', function () { el.__hpmSent = []; });
    }

    function send(el) {
        clearTimeout(pending.get(el));
        pending.delete(el);
        guardStaleEchoes(el);
        if (el.__hpmSent) {
            var now = Date.now();
            el.__hpmSent = el.__hpmSent.filter(function (s) { return now - s.at < ECHO_WINDOW_MS; });
            el.__hpmSent.push({ text: el.value, at: now });
        }
        var replay = new Event('input', { bubbles: true });
        replay.hpmReplay = true;
        el.dispatchEvent(replay);
    }

    function sendAll() {
        Array.from(pending.keys()).forEach(send);
    }

    window.addEventListener('input', function (e) {
        var el = e.target;
        if (e.hpmReplay || e.isComposing || !isCalmBox(el)) return;
        e.stopImmediatePropagation();
        clearTimeout(pending.get(el));
        pending.set(el, setTimeout(function () { send(el); }, PAUSE_MS));
    }, true);

    // Bangla/IME typing: send once the composed text is final.
    window.addEventListener('compositionend', function (e) {
        if (pending.has(e.target)) send(e.target);
    }, true);

    window.addEventListener('keydown', function (e) {
        if (!pending.has(e.target)) return;
        var typing = (e.key.length === 1 && !e.ctrlKey && !e.altKey && !e.metaKey) || EDIT_KEYS[e.key];
        if (!typing) send(e.target);
    }, true);

    // Leaving the box or clicking anything (Save, a suggestion, another tab) sends what was typed first.
    // The browser fires "change" before "blur", so send on "change" too, ahead of the page's own change handler.
    window.addEventListener('change', function (e) {
        if (pending.has(e.target)) send(e.target);
    }, true);
    window.addEventListener('blur', function (e) {
        if (pending.has(e.target)) send(e.target);
    }, true);
    window.addEventListener('pointerdown', sendAll, true);
    window.addEventListener('submit', sendAll, true);
})();

// Pathology results: the reference range popup sits over the scrolling result table, so it is placed
// beside its cell in window coordinates (below it, or above when the cell is low on the screen).
window.hpmRefPop = {
    place: function (cell) {
        if (!cell || !cell.getBoundingClientRect) return;
        const r = cell.getBoundingClientRect();
        const width = Math.min(340, window.innerWidth - 16);
        const left = Math.max(8, Math.min(r.right - width, window.innerWidth - width - 8));
        cell.style.setProperty('--ref-pop-left', left + 'px');
        if (r.bottom > window.innerHeight * 0.6) {
            cell.style.setProperty('--ref-pop-top', 'auto');
            cell.style.setProperty('--ref-pop-bottom', Math.max(8, window.innerHeight - r.top + 6) + 'px');
        } else {
            cell.style.setProperty('--ref-pop-top', (r.bottom + 6) + 'px');
            cell.style.setProperty('--ref-pop-bottom', 'auto');
        }
    }
};
document.addEventListener('scroll', function () {
    document.querySelectorAll('.results-ref-cell.is-open').forEach(function (cell) { window.hpmRefPop.place(cell); });
}, true);

/* Prescription canvas designer: drag a block to move it, drag its corner to resize it, arrow keys nudge the chosen one.
   Positions are millimetres on the paper; Blazor is told the new place when the mouse is let go. */
window.hpmRxCanvas = {
    attach: function (page, dotnet) {
        if (!page || page._rxcAttached) { if (page) page._rxcDotnet = dotnet; return; }
        page._rxcAttached = true;
        page._rxcDotnet = dotnet;
        const snap = v => Math.round(v * 2) / 2;
        const num = (el, prop) => parseFloat(el.style[prop]) || 0;
        page.addEventListener('pointerdown', e => {
            const block = e.target.closest('.rxc-block');
            if (!block || !page.contains(block) || e.button !== 0) return;
            e.preventDefault();
            const key = block.dataset.key;
            const resizing = !!e.target.closest('.rxc-resize');
            const mmPerPx = (parseFloat(page.dataset.wmm) || 210) / page.getBoundingClientRect().width;
            const start = { x: e.clientX, y: e.clientY, l: num(block, 'left'), t: num(block, 'top'), w: num(block, 'width'), h: num(block, 'height') };
            const isH = block.classList.contains('rxc-k-hline'), isV = block.classList.contains('rxc-k-vline');
            page.querySelectorAll('.rxc-block.selected').forEach(b => b.classList.remove('selected'));
            block.classList.add('selected');
            block.setPointerCapture(e.pointerId);
            let moved = false;
            const move = ev => {
                const dx = (ev.clientX - start.x) * mmPerPx, dy = (ev.clientY - start.y) * mmPerPx;
                if (Math.abs(dx) + Math.abs(dy) > 0.3) moved = true;
                if (resizing) {
                    if (!isV) block.style.width = Math.max(2, snap(start.w + dx)) + 'mm';
                    if (!isH) block.style.height = Math.max(2, snap(start.h + dy)) + 'mm';
                } else {
                    block.style.left = snap(start.l + dx) + 'mm';
                    block.style.top = snap(start.t + dy) + 'mm';
                }
            };
            const up = () => {
                block.removeEventListener('pointermove', move);
                block.removeEventListener('pointerup', up);
                block.removeEventListener('pointercancel', up);
                page.focus({ preventScroll: true });
                if (moved) {
                    page._rxcDotnet.invokeMethodAsync('OnBlockChanged', key, num(block, 'left'), num(block, 'top'), num(block, 'width'), num(block, 'height'));
                } else {
                    page._rxcDotnet.invokeMethodAsync('OnBlockSelected', key);
                }
            };
            block.addEventListener('pointermove', move);
            block.addEventListener('pointerup', up);
            block.addEventListener('pointercancel', up);
        });
        page.addEventListener('keydown', e => {
            const block = page.querySelector('.rxc-block.selected');
            if (!block) return;
            const step = e.shiftKey ? 5 : 0.5;
            const d = { ArrowLeft: [-step, 0], ArrowRight: [step, 0], ArrowUp: [0, -step], ArrowDown: [0, step] }[e.key];
            if (!d) return;
            e.preventDefault();
            const l = num(block, 'left') + d[0], t = num(block, 'top') + d[1];
            block.style.left = l + 'mm';
            block.style.top = t + 'mm';
            clearTimeout(page._rxcNudge);
            page._rxcNudge = setTimeout(() => page._rxcDotnet.invokeMethodAsync('OnBlockChanged', block.dataset.key, l, t, num(block, 'width'), num(block, 'height')), 250);
        });
    },
    /** Reads a picked image file as a data URL, shrunk so the saved page stays small. */
    readImage: function (input, maxWidth) {
        return new Promise(resolve => {
            const file = input && input.files && input.files[0];
            if (!file) { resolve(null); return; }
            const reader = new FileReader();
            reader.onload = () => {
                const img = new Image();
                img.onload = () => {
                    const scale = Math.min(1, (maxWidth || 1400) / img.width);
                    const c = document.createElement('canvas');
                    c.width = Math.round(img.width * scale);
                    c.height = Math.round(img.height * scale);
                    c.getContext('2d').drawImage(img, 0, 0, c.width, c.height);
                    resolve(c.toDataURL('image/jpeg', 0.82));
                };
                img.onerror = () => resolve(null);
                img.src = reader.result;
            };
            reader.onerror = () => resolve(null);
            reader.readAsDataURL(file);
            input.value = '';
        });
    }
};

/* Prescription boxes with suggestions (RxSuggestBox): keep the arrow keys, Tab and Enter for the list while it is open. */
window.hpmSuggest = {
    attach: function (el) {
        if (!el || el._hpmSuggest) return;
        el._hpmSuggest = true;
        el.addEventListener('keydown', e => {
            if (el.dataset.suggestOpen !== '1') return;
            const pick = e.key === 'Enter' && el.dataset.suggestActive !== '-1';
            if (e.key === 'ArrowDown' || e.key === 'ArrowUp' || e.key === 'Escape' || e.key === 'Tab' || pick) e.preventDefault();
        });
    },
    focusEnd: function (el) {
        if (!el) return;
        el.focus();
        const n = el.value.length;
        el.setSelectionRange(n, n);
        el.scrollTop = el.scrollHeight;
    }
};

// Doctor queue: the clicked patient card grows into the prescription popup.
window.hpmDq = (function () {
    let origin = null;
    document.addEventListener('click', function (e) {
        const card = e.target.closest && e.target.closest('.dq-card');
        if (card) origin = card.getBoundingClientRect();
    }, true);

    function expand() {
        const modal = document.querySelector('.dq-modal.is-open');
        const box = modal && modal.querySelector('.dq-modal-box');
        const from = origin;
        origin = null;
        if (!box) return;
        const reduce = window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches;
        modal.animate([{ backgroundColor: 'rgba(15,23,42,0)' }, { backgroundColor: 'rgba(15,23,42,.5)' }], { duration: 260, easing: 'ease-out' });
        if (!from || reduce || !box.animate) {
            box.animate([{ opacity: 0, transform: 'scale(.97)' }, { opacity: 1, transform: 'none' }], { duration: 180, easing: 'ease-out' });
            return;
        }
        box.style.opacity = '0';
        requestAnimationFrame(function () { grow(box, from); });
    }

    function grow(box, from) {
        const to = box.getBoundingClientRect();
        const ghost = document.createElement('div');
        ghost.className = 'dq-ghost';
        document.body.appendChild(ghost);
        let done = false;
        function finish() {
            if (done) return;
            done = true;
            box.style.opacity = '';
            box.animate([{ opacity: 0 }, { opacity: 1 }], { duration: 160, easing: 'ease-out' });
            const fade = ghost.animate([{ opacity: 1 }, { opacity: 0 }], { duration: 180, fill: 'forwards' });
            fade.onfinish = function () { ghost.remove(); };
            setTimeout(function () { ghost.remove(); }, 400);
        }
        const growing = ghost.animate([
            { left: from.left + 'px', top: from.top + 'px', width: from.width + 'px', height: from.height + 'px' },
            { left: to.left + 'px', top: to.top + 'px', width: to.width + 'px', height: to.height + 'px' }
        ], { duration: 360, easing: 'cubic-bezier(.2,.8,.2,1)', fill: 'forwards' });
        growing.onfinish = finish;
        setTimeout(finish, 700);
    }

    return { expand: expand };
})();

// Rx list drag: Firefox starts a drag only when some data is set.
document.addEventListener('dragstart', function (e) {
    var item = e.target && e.target.closest ? e.target.closest('[data-rx-drag]') : null;
    if (item && e.dataTransfer) { try { e.dataTransfer.setData('text/plain', ''); e.dataTransfer.effectAllowed = 'move'; } catch (_) { } }
}, true);
