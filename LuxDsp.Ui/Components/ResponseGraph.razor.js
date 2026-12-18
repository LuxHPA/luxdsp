// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

// The size of the response graph and its pointer gestures: the reading cursor, the drag of a point, the pinch and the
// wheel. Every gesture is followed here; .NET gets at most one update per THROTTLE_MS of each kind and the final values.

/** The least time between two updates of the same kind sent to .NET, in milliseconds */
const THROTTLE_MS = 100;

/** The least span of the fingers on an axis for a pinch to scale that axis, in CSS pixels */
const MIN_AXIS_SPAN = 30;

/** The most time between the two taps of a double tap, in milliseconds */
const DOUBLE_TAP_MS = 300;

/** The most distance between the two taps of a double tap, and the most movement of a tap, in CSS pixels */
const TAP_SLOP = 30;

/** The pause that ends a wheel gesture, in milliseconds */
const WHEEL_IDLE_MS = 300;

/** The wheel distance of one zoom step, in pixels */
const WHEEL_STEP_PIXELS = 100;

/**
 * A sender of updates to `send` that keeps only the latest arguments and sends them at most once every THROTTLE_MS;
 * `flush()` sends what is waiting at once, `cancel()` drops it.
 */
function throttle(send) {
  let pending = null;
  let last = 0;
  let timer = 0;
  const fire = () => {
    timer = 0;
    if (pending !== null) {
      const args = pending;
      pending = null;
      last = performance.now();
      send(...args);
    }
  };
  return {
    push(...args) {
      pending = args;
      const wait = THROTTLE_MS - (performance.now() - last);
      if (wait <= 0) {
        clearTimeout(timer);
        fire();
      } else if (!timer) {
        timer = setTimeout(fire, wait);
      }
    },
    flush() {
      clearTimeout(timer);
      fire();
    },
    cancel() {
      clearTimeout(timer);
      timer = 0;
      pending = null;
    },
  };
}

/**
 * Follows the size and the pointer gestures of the graph `element`, calling back `receiver`; returns an object whose
 * `disconnect()` stops both, or null when the element is no longer on the page. The size comes with whether the window
 * matches `phoneMedia`.
 */
export function attachGraph(element, receiver, phoneMedia) {
  if (!(element instanceof Element) || !element.isConnected) {
    return null;
  }
  const call = (method, ...args) => receiver.invokeMethodAsync(method, ...args).catch(() => {});

  const phone = window.matchMedia(phoneMedia);
  const observer = new ResizeObserver(([entry]) => {
    const { width, height } = entry.contentRect;
    if (width > 0 && height > 0) {
      call('Resize', width, height, phone.matches);
    }
  });
  observer.observe(element);

  // The viewBox has the size of the graph on the page, so an offset from its corner in CSS pixels is a plot coordinate
  const local = (event) => {
    const box = element.getBoundingClientRect();
    return { x: event.clientX - box.left, y: event.clientY - box.top };
  };
  const pointHit = (event) => (event.target instanceof Element ? event.target.closest('.eq-hit') : null);

  const probe = throttle((x, y) => call('Probe', x, y));
  const drag = throttle((x, y) => call('Drag', x, y));
  const pinch = throttle((...args) => call('Pinch', ...args));
  const wheelQ = throttle((steps) => {
    call('WheelQ', steps, wheelQFirst);
    wheelQFirst = false;
  });
  const wheelZoom = throttle(() => {
    const gathered = zoomSteps;
    zoomSteps = null;
    if (gathered !== null) {
      call('WheelZoom', gathered.magnitude, gathered.steps, gathered.x, gathered.y);
    }
  });

  /** The touches and buttons down on the graph, by pointer id */
  const pointers = new Map();
  /** The point being dragged: its pointer and last position */
  let dragging = null;
  /** The pinch under way: its two pointers and where they started */
  let pinching = null;
  /** The last tap on the plot, for the double tap */
  let lastTap = null;
  /** When the zoom was last reset by a double tap, so the double click the browser may add does not count again */
  let lastReset = 0;
  /** The wheel gesture under way: what it changes, its steps so far and the end of its pause */
  let wheel = null;
  /** The wheel zoom not sent yet: the axis, the steps and where the pointer is */
  let zoomSteps = null;
  /** The next Q update of the wheel is the first of its gesture, so .NET takes the Q it starts from */
  let wheelQFirst = false;

  const resetView = () => {
    lastReset = performance.now();
    call('ResetView');
  };

  const pinchArgs = () => {
    const [first, second] = pinching.ids.map((id) => pointers.get(id));
    const distance = Math.hypot(second.x - first.x, second.y - first.y);
    const spanX = Math.abs(second.x - first.x);
    const spanY = Math.abs(second.y - first.y);
    return [
      distance > 0 ? pinching.distance / distance : 1,
      pinching.spanX >= MIN_AXIS_SPAN ? Math.max(spanX, 1) / pinching.spanX : 1,
      pinching.spanY >= MIN_AXIS_SPAN ? Math.max(spanY, 1) / pinching.spanY : 1,
      (first.x + second.x) / 2 - pinching.focusX,
      (first.y + second.y) / 2 - pinching.focusY,
      pinching.focusX,
      pinching.focusY,
    ];
  };

  const endDrag = (released) => {
    const ended = dragging;
    dragging = null;
    drag.cancel();
    call('EndDrag', ended.x, ended.y, released);
  };

  const endPinch = () => {
    const args = pinchArgs();
    pinching = null;
    pinch.cancel();
    call('EndPinch', ...args);
  };

  const onPointerDown = (event) => {
    // A mouse or a pen only drags points; the touches are followed for the pinch and the double tap too
    const hit = pointHit(event);
    if (event.pointerType !== 'touch' && (event.button !== 0 || hit === null || pointers.size > 0)) {
      return;
    }
    const position = local(event);
    pointers.set(event.pointerId, { x: position.x, y: position.y, clientX: event.clientX, clientY: event.clientY, start: position, time: performance.now() });

    if (pointers.size === 2 && pinching === null) {
      // A second finger turns the drag of a point into a pinch; the point keeps where it was dragged
      if (dragging !== null) {
        endDrag(false);
      }
      const ids = [...pointers.keys()];
      const [first, second] = ids.map((id) => pointers.get(id));
      pinching = {
        ids,
        distance: Math.hypot(second.x - first.x, second.y - first.y),
        spanX: Math.abs(second.x - first.x),
        spanY: Math.abs(second.y - first.y),
        focusX: (first.x + second.x) / 2,
        focusY: (first.y + second.y) / 2,
      };
      for (const id of ids) {
        try {
          element.setPointerCapture(id);
        } catch {
          // A pointer the browser no longer tracks keeps sending nothing; the pinch ends with its last values
        }
      }
      call('StartPinch');
      event.preventDefault();
      return;
    }

    if (pointers.size === 1 && hit !== null) {
      dragging = { pointerId: event.pointerId, x: event.clientX, y: event.clientY };
      try {
        hit.setPointerCapture(event.pointerId);
      } catch {
        // Without the capture the drag goes on while the pointer stays over the graph
      }
      call('StartDrag', hit.dataset.point, event.clientX, event.clientY);
    }
  };

  const onPointerMove = (event) => {
    const pointer = pointers.get(event.pointerId);
    if (pointer === undefined) {
      if (event.pointerType !== 'touch' && event.buttons === 0) {
        const position = local(event);
        probe.push(position.x, position.y);
      }
      return;
    }

    if (event.pointerType !== 'touch' && event.buttons === 0) {
      // The release happened where the graph could not see it
      onPointerEnd(event);
      return;
    }
    const position = local(event);
    pointer.x = position.x;
    pointer.y = position.y;
    pointer.clientX = event.clientX;
    pointer.clientY = event.clientY;
    if (pinching !== null && pinching.ids.includes(event.pointerId)) {
      pinch.push(...pinchArgs());
    } else if (dragging?.pointerId === event.pointerId) {
      dragging.x = event.clientX;
      dragging.y = event.clientY;
      drag.push(event.clientX, event.clientY);
    }
  };

  const onPointerEnd = (event) => {
    const pointer = pointers.get(event.pointerId);
    if (pointer === undefined) {
      return;
    }
    // The capture passes from the hit of a point to the graph when a second finger starts a pinch: only a drag ends
    if (event.type === 'lostpointercapture' && dragging?.pointerId !== event.pointerId) {
      return;
    }
    const released = event.type === 'pointerup';
    if (released) {
      const position = local(event);
      pointer.x = position.x;
      pointer.y = position.y;
    }

    if (pinching !== null && pinching.ids.includes(event.pointerId)) {
      endPinch();
    } else if (dragging?.pointerId === event.pointerId) {
      if (released) {
        dragging.x = event.clientX;
        dragging.y = event.clientY;
      }
      endDrag(released);
    } else if (released && event.pointerType === 'touch' && pointers.size === 1 && pointHit(event) === null) {
      // A short touch that stayed in place is a tap; two close in time and space reset the zoom
      const now = performance.now();
      const still = Math.hypot(pointer.x - pointer.start.x, pointer.y - pointer.start.y) < TAP_SLOP;
      if (still && now - pointer.time < DOUBLE_TAP_MS) {
        if (lastTap !== null && now - lastTap.time < DOUBLE_TAP_MS && Math.hypot(pointer.x - lastTap.x, pointer.y - lastTap.y) < TAP_SLOP) {
          lastTap = null;
          resetView();
        } else {
          lastTap = { x: pointer.x, y: pointer.y, time: now };
        }
      } else {
        lastTap = null;
      }
    }
    pointers.delete(event.pointerId);
  };

  const onPointerLeave = () => probe.cancel();

  const onDoubleClick = (event) => {
    if (pointHit(event) === null && performance.now() - lastReset > DOUBLE_TAP_MS * 2) {
      resetView();
    }
  };

  // The plot lets one finger scroll the page; with two fingers down the browser must not scroll, so the pointers keep
  // coming to the pinch. A scroll the first finger already started cannot be stopped and wins
  const onTouch = (event) => {
    if (event.touches.length >= 2 && event.cancelable) {
      event.preventDefault();
    }
  };

  const onWheel = (event) => {
    // The wheel over the band selected for gestures changes its Q; elsewhere it zooms when no band is selected for
    // gestures, otherwise the page scrolls as usual
    const hit = pointHit(event);
    const onSelected = hit !== null && hit.closest('.gesture-selected') !== null && hit.dataset.point.startsWith('band-');
    if (!onSelected && element.querySelector('.gesture-selected [data-point^="band-"]') !== null) {
      return;
    }
    const delta = event.deltaY !== 0 ? event.deltaY : event.deltaX;
    if (delta === 0) {
      return;
    }
    event.preventDefault();

    const lines = event.deltaMode === WheelEvent.DOM_DELTA_LINE ? 33 : event.deltaMode === WheelEvent.DOM_DELTA_PAGE ? 400 : 1;
    const steps = -delta * lines / WHEEL_STEP_PIXELS;
    const now = performance.now();
    const kind = onSelected ? 'q' : event.shiftKey ? 'magnitude' : 'frequency';
    if (wheel === null || wheel.kind !== kind || now > wheel.until) {
      wheelQ.flush();
      wheelZoom.flush();
      wheel = { kind, steps: 0, until: 0 };
      wheelQFirst = true;
    }
    wheel.until = now + WHEEL_IDLE_MS;
    if (kind === 'q') {
      // The steps since the start of the gesture, so .NET scales the Q the band had then and nothing is lost to rounding
      wheel.steps += steps;
      wheelQ.push(wheel.steps);
    } else {
      // The zoom builds on the range shown, so each update carries the steps gathered since the previous one
      const position = local(event);
      zoomSteps = { magnitude: kind === 'magnitude', steps: (zoomSteps?.steps ?? 0) + steps, x: position.x, y: position.y };
      wheelZoom.push();
    }
  };

  element.addEventListener('pointerdown', onPointerDown);
  element.addEventListener('pointermove', onPointerMove);
  element.addEventListener('pointerup', onPointerEnd);
  element.addEventListener('pointercancel', onPointerEnd);
  element.addEventListener('lostpointercapture', onPointerEnd);
  element.addEventListener('pointerleave', onPointerLeave);
  element.addEventListener('dblclick', onDoubleClick);
  element.addEventListener('wheel', onWheel, { passive: false });
  element.addEventListener('touchstart', onTouch, { passive: false });
  element.addEventListener('touchmove', onTouch, { passive: false });

  return {
    disconnect() {
      observer.disconnect();
      for (const sender of [probe, drag, pinch, wheelQ, wheelZoom]) {
        sender.cancel();
      }
      element.removeEventListener('pointerdown', onPointerDown);
      element.removeEventListener('pointermove', onPointerMove);
      element.removeEventListener('pointerup', onPointerEnd);
      element.removeEventListener('pointercancel', onPointerEnd);
      element.removeEventListener('lostpointercapture', onPointerEnd);
      element.removeEventListener('pointerleave', onPointerLeave);
      element.removeEventListener('dblclick', onDoubleClick);
      element.removeEventListener('wheel', onWheel);
      element.removeEventListener('touchstart', onTouch);
      element.removeEventListener('touchmove', onTouch);
    },
  };
}
