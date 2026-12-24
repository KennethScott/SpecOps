// Small helpers used by the Blazor components, exposed as window.specops (called via IJSRuntime by name).
// Loaded as a classic script before blazor.web.js; bundled to wwwroot/js/specops.js by build-client.mjs.

const themeKey = 'specops-theme';

// localStorage can throw (privacy modes, disabled storage); treat that as "nothing stored".
const storage = {
  get(key: string): string | null {
    try {
      return localStorage.getItem(key);
    } catch {
      return null;
    }
  },
  set(key: string, value: string): boolean {
    try {
      localStorage.setItem(key, value);
      return true;
    } catch {
      return false;
    }
  },
};

const isDark = (): boolean => document.documentElement.classList.contains('dark');

function applyTheme(): void {
  const theme = storage.get(themeKey);
  const dark = theme === 'dark' || (!theme && matchMedia('(prefers-color-scheme: dark)').matches);
  document.documentElement.classList.toggle('dark', dark);
  window.dispatchEvent(new CustomEvent<ThemeChangeDetail>('specops-theme', { detail: { dark } }));
}

function toggleTheme(): void {
  storage.set(themeKey, isDark() ? 'light' : 'dark');
  applyTheme();
}

function scrollToBottom(element: HTMLElement | null): void {
  if (element) {
    element.scrollTop = element.scrollHeight;
  }
}

const following = new WeakMap<HTMLElement, AbortController>();

/**
 * Keeps the output console at its end. Its list only has the rows in view, and asks the server for more as it scrolls,
 * so one scroll isn't enough: on a slow connection it would stop partway. Lets go when the user scrolls or clicks in
 * it; the next output starts it again.
 */
function followEnd(element: HTMLElement | null): void {
  if (!element) {
    return;
  }

  scrollToBottom(element);
  if (following.has(element)) {
    return;
  }

  const stop = new AbortController();
  following.set(element, stop);
  const observer = new MutationObserver(() => {
    scrollToBottom(element);
  });
  observer.observe(element, { childList: true, subtree: true, attributes: true });
  stop.signal.addEventListener('abort', () => {
    observer.disconnect();
  });
  for (const type of ['wheel', 'touchmove', 'pointerdown', 'keydown']) {
    element.addEventListener(
      type,
      () => {
        stopFollowing(element);
      },
      { passive: true, signal: stop.signal },
    );
  }
}

function stopFollowing(element: HTMLElement | null): void {
  if (element) {
    following.get(element)?.abort();
    following.delete(element);
  }
}

/** Clipboard API only (needs HTTPS or localhost). Returns whether the copy worked. */
async function copyText(text: string): Promise<boolean> {
  // navigator.clipboard is undefined on insecure origins, despite what the DOM types say.
  if (!(navigator.clipboard as Clipboard | undefined)) {
    return false;
  }

  try {
    await navigator.clipboard.writeText(text);
    return true;
  } catch {
    return false;
  }
}

function downloadText(fileName: string, text: string): void {
  const url = URL.createObjectURL(new Blob([text], { type: 'text/plain;charset=utf-8' }));
  const link = Object.assign(document.createElement('a'), { href: url, download: fileName });
  document.body.appendChild(link);
  link.click();
  link.remove();
  setTimeout(() => {
    URL.revokeObjectURL(url);
  }, 1000);
}

/** Scrolls a combobox's highlighted option into view in its list. */
function revealOption(id: string): void {
  document.getElementById(id)?.scrollIntoView({ block: 'nearest' });
}

const specops = {
  storage,
  applyTheme,
  toggleTheme,
  isDark,
  scrollToBottom,
  followEnd,
  stopFollowing,
  copyText,
  downloadText,
  revealOption,
};

declare global {
  interface Window {
    specops: typeof specops;
  }
}

window.specops = specops;

// Any element with data-theme-toggle switches the theme (works for static and interactive pages, CSP-safe).
document.addEventListener('click', (event) => {
  if (event.target instanceof Element && event.target.closest('[data-theme-toggle]')) {
    toggleTheme();
  }
});

// In a combobox, Enter picks the highlighted option (not submit the form) and the arrows move through the list (not
// the caret). Blazor can't decide this per key, so it's done here.
document.addEventListener('keydown', (event) => {
  if (
    event.target instanceof Element &&
    event.target.matches('[data-combobox]') &&
    ['Enter', 'ArrowDown', 'ArrowUp'].includes(event.key)
  ) {
    event.preventDefault();
  }
});

// Keep the theme after Blazor enhanced navigation, which can reset <html> attributes.
document.addEventListener('DOMContentLoaded', () => {
  window.Blazor?.addEventListener?.('enhancedload', applyTheme);
});

export {};
