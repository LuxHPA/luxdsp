// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

// The initializer of this library: Blazor runs it once when the pages start.

import { applyTheme } from './theme.js';
import './controls.js';

// The theme in force is applied before the pages start, and the controls of the design library take their keys.
applyTheme();

// Once the pages run, a file picker closed without a choice fires "cancel" at its input; the event stops there, so a
// dialog around the input stays open.
function keepDialogsOnFilePickerCancel() {
  document.addEventListener('cancel', (event) => {
    if (event.target instanceof HTMLInputElement && event.target.type === 'file') {
      event.stopPropagation();
    }
  }, true);
}

export { keepDialogsOnFilePickerCancel as afterWebStarted };
