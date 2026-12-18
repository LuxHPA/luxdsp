// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

// The functions of the page that have no .NET API.

let unloadGuarded = false;
window.addEventListener('beforeunload', (event) => {
  if (unloadGuarded) {
    event.preventDefault();
  }
});

/** Makes leaving the page ask for a confirmation, or stop asking. */
export function guardUnload(guard) {
  unloadGuarded = guard;
}

/** Saves a text as a file the browser downloads. */
export function download(fileName, contentType, text) {
  const url = URL.createObjectURL(new Blob([text], { type: contentType }));
  const anchor = document.createElement('a');
  anchor.href = url;
  anchor.download = fileName;
  document.body.appendChild(anchor);
  anchor.click();
  anchor.remove();
  setTimeout(() => URL.revokeObjectURL(url), 0);
}

/** Sends a JSON request with the cookies of the page; answers { status, body }, status 0 when the server is out of reach. */
export async function send(method, url, json, csrfToken) {
  const headers = {};
  if (json !== null) {
    headers['Content-Type'] = 'application/json';
  }
  if (csrfToken !== null) {
    headers['X-CSRF-Token'] = csrfToken;
  }
  try {
    const response = await fetch(url, { method, headers, body: json, credentials: 'same-origin' });
    return { status: response.status, body: await response.text() };
  } catch {
    return { status: 0, body: '' };
  }
}

/**
 * Closes the session and then loads the login, whatever the answer: the server ends the connection of the pages as it
 * closes the session, so the browser goes on alone.
 */
export function signOut(url, csrfToken, next) {
  const headers = csrfToken !== null ? { 'X-CSRF-Token': csrfToken } : {};
  fetch(url, { method: 'POST', headers, credentials: 'same-origin' })
    .catch(() => {})
    .finally(() => location.replace(next));
}

/** Whether the viewport matches a media query now. */
export function matchesMedia(query) {
  return matchMedia(query).matches;
}

/** Scrolls a list by the least amount that shows one of its children whole. */
export function revealChild(list, index) {
  const row = list?.children[index];
  if (!row || !row.getClientRects().length) {
    return;
  }
  const viewport = list.getBoundingClientRect();
  const bounds = row.getBoundingClientRect();
  const delta = bounds.top < viewport.top ? bounds.top - viewport.top
    : bounds.bottom > viewport.bottom ? bounds.bottom - viewport.bottom : 0;
  if (delta) {
    list.scrollBy({ top: delta });
  }
}

/** Empties a file input, so that choosing the same file again raises a change. */
export function clearFileInput(id) {
  const input = document.getElementById(id);
  if (input) {
    input.value = '';
  }
}

export { themeMode, chooseTheme } from './theme.js';
export { showDialog, closeDialog } from './controls.js';
