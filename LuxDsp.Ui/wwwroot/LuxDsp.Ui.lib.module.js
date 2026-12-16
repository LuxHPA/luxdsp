// The initializer of this library: Blazor runs it once when the pages start.

import { applyTheme } from './theme.js';
import './controls.js';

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

// The theme in force is applied before the pages start, and the controls of the design library take their keys.
applyTheme();

// A file picker closed without a choice fires "cancel" at its input; the event stops there, so a dialog around the input stays open.
function keepDialogsOnFilePickerCancel() {
  document.addEventListener('cancel', (event) => {
    if (event.target instanceof HTMLInputElement && event.target.type === 'file') {
      event.stopPropagation();
    }
  }, true);
}

// Once the pages run, the theme is applied again over what Fluent started with.
function afterWebStarted() {
  applyTheme();
  keepDialogsOnFilePickerCancel();
}

export { loadImask as beforeWebStart, afterWebStarted };
