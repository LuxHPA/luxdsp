// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

// The reconnection of the pages to LuxDSP. The framework retries by itself while the dialog is up; when it gives up,
// the pages retry as they come back to the foreground, as a phone wakes, or when the user asks. A server that no longer
// has the pages, as after a restart, gets them started again: what was not saved is already lost, so leaving the page
// asks nothing.
import { guardUnload } from '../ui.js';

const dialog = document.getElementById('components-reconnect-modal');
dialog.addEventListener('components-reconnect-state-changed', (event) => {
  switch (event.detail.state) {
    case 'show':
      dialog.showModal();
      break;
    case 'hide':
      dialog.close();
      break;
    case 'failed':
      document.addEventListener('visibilitychange', retryWhenVisible);
      break;
    case 'rejected':
      reload();
      break;
  }
});
document.getElementById('components-reconnect-button').addEventListener('click', retry);

function reload() {
  guardUnload(false);
  location.reload();
}

async function retry() {
  document.removeEventListener('visibilitychange', retryWhenVisible);
  try {
    // True when connected again, false when the server answered but no longer has the pages.
    if (!await Blazor.reconnect() && !await Blazor.resumeCircuit()) {
      reload();
    }
  } catch {
    // The server is out of reach.
    document.addEventListener('visibilitychange', retryWhenVisible);
  }
}

async function retryWhenVisible() {
  if (document.visibilityState === 'visible') {
    await retry();
  }
}
