// Messages between the page and the program.
const host = window.chrome.webview;
const waiting = new Map();
const listeners = new Map();
let nextId = 1;

host.addEventListener('message', ({ data }) => {
  if (data.event) {
    (listeners.get(data.event) ?? []).forEach((listener) => listener(data.content));
    return;
  }

  const call = waiting.get(data.id);
  if (!call) {
    // The page was reloaded while the program was still working on a request of the old one.
    return;
  }

  waiting.delete(data.id);
  if (data.error === undefined) {
    call.resolve(data.result);
  } else {
    call.reject(Object.assign(new Error(data.error), { isCancelled: data.isCancelled, needsSpeech: data.needsSpeech }));
  }
});

// Files are passed as objects: the program gets their paths, and the page does not have to read them.
export function call(method, params = {}, files = []) {
  return new Promise((resolve, reject) => {
    const id = nextId++;
    waiting.set(id, { resolve, reject });
    if (files.length === 0) {
      host.postMessage({ id, method, params });
      return;
    }
    try {
      host.postMessageWithAdditionalObjects({ id, method, params }, files);
    } catch {
      // A picture pasted from the clipboard exists only in memory.
      waiting.delete(id);
      reject(Object.assign(new Error('Этого файла нет на диске. Сначала сохраните его.'), { isNotOnDisk: true }));
    }
  });
}

export function on(event, listener) {
  listeners.set(event, [...(listeners.get(event) ?? []), listener]);
}
