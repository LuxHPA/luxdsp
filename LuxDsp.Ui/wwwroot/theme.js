// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

// The theme of the pages: the one of LuxDroid when the pages run inside it (data-embedded on the body), otherwise the
// one the browser keeps, where the system theme is followed as it changes. KEY is the localStorage key of the kept
// choice, read by App.razor as well before the first paint.

const KEY = 'fluentui-blazor:theme-settings';
const systemDark = matchMedia('(prefers-color-scheme: dark)');

/** The theme the browser keeps: system, light or dark. */
export function themeMode() {
  try {
    const mode = JSON.parse(localStorage.getItem(KEY))?.mode;
    return mode === 'light' || mode === 'dark' ? mode : 'system';
  } catch {
    return 'system';
  }
}

/** Marks the body with the theme in force. */
export function applyTheme() {
  const embedded = document.body.dataset.embedded;
  const mode = embedded === 'light' || embedded === 'dark' ? embedded : themeMode();
  const dark = mode === 'dark' || (mode === 'system' && systemDark.matches);
  if (dark) {
    document.body.setAttribute('data-theme', 'dark');
  } else {
    document.body.removeAttribute('data-theme');
  }
}

/** Keeps a theme for the next visits and applies it. */
export function chooseTheme(mode) {
  try {
    let kept = {};
    try {
      kept = JSON.parse(localStorage.getItem(KEY)) ?? {};
    } catch {
      // A kept value that is not JSON is replaced
    }
    if (mode === 'system') {
      delete kept.mode;
    } else {
      kept.mode = mode;
    }
    localStorage.setItem(KEY, JSON.stringify(kept));
  } catch {
    // Without a storage the theme holds for this load only
  }
  applyTheme();
}

systemDark.addEventListener('change', applyTheme);
