// The admin session module (loaded by the interactive layout). It reports user input to the
// circuit, at most once per throttle interval, so an idle tab ends at the idle limit, and it sends
// the keep-alive request that renews the admin cookie.

const inputEvents = ['pointerdown', 'keydown', 'wheel', 'touchstart'];
let listener = null;

export function start(dotNetRef, throttleMs) {
  stop();
  let last = 0;
  listener = () => {
    const now = Date.now();
    if (now - last >= throttleMs) {
      last = now;
      dotNetRef.invokeMethodAsync('OnUserActivity').catch(() => {});
    }
  };
  for (const type of inputEvents) {
    document.addEventListener(type, listener, { capture: true, passive: true });
  }
}

export function stop() {
  if (listener) {
    for (const type of inputEvents) {
      document.removeEventListener(type, listener, { capture: true });
    }
    listener = null;
  }
}

// Same-origin GET of the keep-alive endpoint; returns the status (0 on a network error).
export async function keepAlive(url) {
  try {
    const response = await fetch(url, {
      credentials: 'same-origin',
      cache: 'no-store',
      redirect: 'manual',
      headers: { 'X-AdminKit-Session': 'keepalive' },
    });
    return response.status;
  } catch {
    return 0;
  }
}
