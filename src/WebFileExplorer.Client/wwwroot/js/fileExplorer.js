window.fileExplorer = {
    setTheme: (isDark) => {
        const themeLink = document.querySelector('link[href*="Radzen.Blazor/css"]');
        if (themeLink) {
            themeLink.href = isDark
                ? '_content/Radzen.Blazor/css/standard-dark.css'
                : '_content/Radzen.Blazor/css/standard.css';
        }
        document.body.classList.toggle('dark-mode', Boolean(isDark));
    },

    getScrollTop: (selector) => {
        const el = document.querySelector(selector);
        return el ? el.scrollTop : 0;
    },

    setScrollTop: (selector, position) => {
        const el = document.querySelector(selector);
        if (el && typeof position === 'number' && Number.isFinite(position)) {
            el.scrollTop = position;
        }
    }
};

window.focusFileExplorerElement = (elementId) => {
    const element = document.getElementById(elementId);
    if (!element) {
        return;
    }

    element.focus({ preventScroll: true });
    if (typeof element.select === 'function') {
        element.select();
    }
};

window.unregisterKeyboardInterceptor = (elementId) => {
    if (!window.fileExplorerKeyboardInterceptors) {
        return;
    }

    const existingInterceptor = window.fileExplorerKeyboardInterceptors[elementId];
    if (existingInterceptor) {
        document.removeEventListener('keydown', existingInterceptor, true);
        delete window.fileExplorerKeyboardInterceptors[elementId];
    }
};

window.registerKeyboardInterceptor = (elementId) => {
    const element = document.getElementById(elementId);
    if (!element) {
        return;
    }

    window.fileExplorerKeyboardInterceptors ??= {};
    window.unregisterKeyboardInterceptor(elementId);

    const isElement = (target) => target instanceof Element;
    const isEditableTarget = (target) => isElement(target) &&
        (target.closest('input, textarea, select, [contenteditable="true"]') || target.isContentEditable);
    const isInteractiveTarget = (target) => isElement(target) &&
        target.closest('button, a[href], [role="button"], .rz-button');
    const isDialogTarget = (target) => isElement(target) &&
        target.closest('.rz-dialog, .rz-dialog-wrapper, .rz-context-menu, [role="dialog"]');
    const hasOpenOverlay = () => document.querySelector('.rz-dialog, .rz-dialog-wrapper, .rz-context-menu, [role="dialog"]') !== null;

    const shouldHandleKey = (event) => {
        const key = event.key.toLowerCase();
        const isPrintable = event.key.length === 1 && !event.ctrlKey && !event.altKey && !event.metaKey;
        const isNavigationKey = key === 'arrowup' || key === 'arrowdown' || key === 'arrowleft' || key === 'arrowright' ||
            key === 'home' || key === 'end' || key === 'pageup' || key === 'pagedown';
        const isCtrlShortcut = event.ctrlKey && (key === 'a' || key === 'c' || key === 'd' || key === 'e' ||
            key === 'f' || key === 'l' || key === 'x' || key === 'v');
        const isAltShortcut = event.altKey && (key === 'arrowleft' || key === 'arrowright' || key === 'arrowup' ||
            key === 'd' || key === 'enter');

        return isPrintable || isNavigationKey || isCtrlShortcut || isAltShortcut ||
            (event.ctrlKey && event.shiftKey && key === 'n') ||
            (event.shiftKey && key === 'f10') ||
            key === 'f2' || key === 'f3' || key === 'f5' || key === 'delete' || key === 'backspace' ||
            key === 'enter' || key === 'escape' || key === 'contextmenu';
    };

    const createForwardedEvent = (event) => {
        const forwardedEvent = new KeyboardEvent('keydown', {
            key: event.key,
            code: event.code,
            location: event.location,
            ctrlKey: event.ctrlKey,
            shiftKey: event.shiftKey,
            altKey: event.altKey,
            metaKey: event.metaKey,
            repeat: event.repeat,
            bubbles: true,
            cancelable: true
        });
        Object.defineProperty(forwardedEvent, 'fileExplorerForwarded', { value: true });
        return forwardedEvent;
    };

    const interceptor = (event) => {
        if (!document.body.contains(element)) {
            window.unregisterKeyboardInterceptor(elementId);
            return;
        }

        if (event.fileExplorerForwarded || !shouldHandleKey(event)) {
            return;
        }

        if (isEditableTarget(event.target) || isDialogTarget(event.target)) {
            return;
        }

        if (hasOpenOverlay()) {
            // Allow Escape/Enter/Tab so overlays remain keyboard-dismissible even if backdrop was clicked.
            const overlayKey = event.key.toLowerCase();
            if (overlayKey === 'escape' || overlayKey === 'enter') {
                return;
            }
            event.preventDefault();
            event.stopPropagation();
            return;
        }

        const eventStartedInsideFileView = element.contains(event.target);
        if (!eventStartedInsideFileView && isInteractiveTarget(event.target)) {
            return;
        }

        event.preventDefault();
        event.stopPropagation();
        if (typeof event.stopImmediatePropagation === 'function') {
            event.stopImmediatePropagation();
        }

        if (!eventStartedInsideFileView) {
            element.focus({ preventScroll: true });
        }

        element.dispatchEvent(createForwardedEvent(event));
    };

    window.fileExplorerKeyboardInterceptors[elementId] = interceptor;
    document.addEventListener('keydown', interceptor, true);
};
