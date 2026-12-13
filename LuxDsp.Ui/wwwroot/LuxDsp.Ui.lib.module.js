// The initializer of this library: Blazor runs it once when the pages start.

// Fluent UI masks its number and text inputs with IMask, which it takes from the global IMask when present and otherwise
// from unpkg.com. The copy shipped with this library, the same version, is loaded before the pages start.
function loadImask() {
  return new Promise((resolve, reject) => {
    const script = document.createElement('script');
    script.src = new URL('lib/imask/imask.min.js', import.meta.url).href;
    script.onload = resolve;
    script.onerror = () => reject(new Error(`Failed to load ${script.src}`));
    document.head.appendChild(script);
  });
}

// Inside LuxDroid the host marks the body with the theme of the app (data-embedded), which wins over the theme the
// browser keeps and over the system. Fluent applies the theme it finds kept in the local storage when the pages start
// and whenever the system changes, so the theme of the app is kept there before, and applied now in case Fluent has
// already started.
const FLUENT_THEME_KEY = 'fluentui-blazor:theme-settings';

function applyEmbeddedTheme() {
  const theme = document.body.dataset.embedded;
  if (theme !== 'light' && theme !== 'dark') {
    return;
  }
  try {
    let kept = {};
    try {
      kept = JSON.parse(localStorage.getItem(FLUENT_THEME_KEY)) ?? {};
    } catch {
      // A kept value that is not JSON is replaced
    }
    localStorage.setItem(FLUENT_THEME_KEY, JSON.stringify({ ...kept, mode: theme }));
  } catch {
    // Without a storage the theme is applied for this load only
  }
  document.documentElement.style.colorScheme = theme;
  if (theme === 'dark') {
    document.body.setAttribute('data-theme', 'dark');
  } else {
    document.body.removeAttribute('data-theme');
  }
}

applyEmbeddedTheme();

// A file picker closed without a choice fires "cancel" at its input; the event stops there, so a dialog around the input stays open.
function keepDialogsOnFilePickerCancel() {
  document.addEventListener('cancel', (event) => {
    if (event.target instanceof HTMLInputElement && event.target.type === 'file') {
      event.stopPropagation();
    }
  }, true);
}

// Once the pages run, the theme of the app is applied again over what Fluent started with.
function afterWebStarted() {
  applyEmbeddedTheme();
  keepDialogsOnFilePickerCancel();
}

export { loadImask as beforeWebStart, afterWebStarted };
