(() => {
  const bridge = window.chrome?.webview;
  if (!bridge) return;
  const post = bridge.postMessage.bind(bridge);
  const listen = window.addEventListener.bind(window);
  const docListen = document.addEventListener.bind(document);
  const microtask = queueMicrotask.bind(window);
  const { inPath, active } = __NOREN_EDITABLE__;
  const token = '__NOREN_TOKEN__';
  const id = String(Date.now()) + ':' + Math.random();
  const send = editing => post('{"noren":"focus","id":"'+id+'","editing":'+!!editing+',"token":"'+token+'"}');
  docListen('focusin', e => send(inPath(e) || active()), true);
  docListen('focusout', () => microtask(() => send(active())), true);
  listen('blur', () => send(false));
  listen('focus', () => send(active()));
  listen('pagehide', () => send(false));
  listen('pageshow', () => send(active()));
})();
