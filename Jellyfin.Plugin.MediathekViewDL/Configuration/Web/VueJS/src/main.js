import { createApp } from 'vue'
import './style.css'
import App from './App.vue'
import { applyJellyfinTheme } from './utils/jellyfinTheme.js'

let appInstance = null;

function mountApp(container) {
    if (!appInstance) {
        appInstance = createApp(App);
        appInstance.mount(container);
    }
}

function unmountApp() {
    if (appInstance) {
        appInstance.unmount();
        appInstance = null;
    }
}

// Fork-specific id - must match configPageVueJS.html. Not the template default
// ("configPageVueJSPage") because that collides with the upstream plugin's identically
// templated page: Jellyfin's web client can leave a previously-visited plugin page's DOM in
// place, so a shared id can make getElementById() resolve to the wrong plugin's stale page.
const pageElementId = 'mediathekViewDLForkConfigPage';
const isStandalone = import.meta.env.DEV || !window.Dashboard;

/**
 * Hooks the app to a page element: mounted on every pageshow (so the config is loaded fresh and
 * the current Jellyfin theme measured), unmounted on pagehide. Once per element.
 */
function attach(page) {
    if (!page || page.__mvdlAttached) {
        return;
    }

    page.__mvdlAttached = true;
    page.addEventListener('pageshow', () => {
        const container = page.querySelector('#app');
        if (container) {
            // Wait for the theme (a couple of animation frames) before mounting so the first
            // paint already uses the right colors instead of flashing the fallback palette.
            applyJellyfinTheme(page).finally(() => {
                unmountApp();
                mountApp(container);
            });
        }
    });
    page.addEventListener('pagehide', () => {
        unmountApp();
    });
}

/**
 * Called by Jellyfin's web client for every page it builds from configPageVueJS.html (the
 * data-controller). This module itself runs only once per browser session: Jellyfin keeps only a
 * few pages and rebuilds an evicted one as a new element, and handlers attached once to the first
 * element found by id stayed on the discarded one - the plugin page then stayed empty until the
 * browser was reloaded. Hooking each page Jellyfin hands over fixes that.
 */
export default function MediathekViewDLForkPage(view) {
    attach(view);
}

if (isStandalone) {
    // Standalone / dev-preview: mount immediately
    const page = document.getElementById(pageElementId);
    const container = page?.querySelector('#app');
    if (container) {
        applyJellyfinTheme(page).finally(() => mountApp(container));
    }
} else {
    // The page that exists while the module first runs - also covers clients that load the
    // module without calling it as a controller.
    attach(document.getElementById(pageElementId));
}
