(() => {
  if (window !== window.top || !window.chrome?.webview) return;
  const post = window.chrome.webview.postMessage.bind(window.chrome.webview);
  const listen = window.addEventListener.bind(window);
  const docListen = document.addEventListener.bind(document);
  const raf = window.requestAnimationFrame.bind(window);
  const delay = window.setTimeout.bind(window);
  const cancel = window.clearTimeout.bind(window);
  const entries = Function.prototype.call.bind(PerformanceObserverEntryList.prototype.getEntries);
  const observe = Function.prototype.call.bind(PerformanceObserver.prototype.observe);
  const token = '__NOREN_TOKEN__';
  let fcp = false, fallback = false, frames = false, sent = false, epoch = 0, timer;
  let loaded = document.readyState === 'complete';
  const send = () => {
    if (sent || !frames || (!fcp && !fallback) || document.visibilityState !== 'visible') return;
    sent = true;
    post('{"noren":"painted","via":"'+(fcp ? 'fcp' : 'load')+'","token":"'+token+'"}');
  };
  const start = () => {
    const generation = ++epoch;
    frames = false; sent = false; fallback = false;
    if (timer !== undefined) cancel(timer);
    if (document.visibilityState !== 'visible') return;
    raf(() => raf(() => { if (generation === epoch) { frames = true; send(); } }));
    if (loaded) timer = delay(() => {
      if (generation === epoch) { fallback = true; send(); }
    }, 300);
  };
  const observer = new PerformanceObserver(list => {
    for (const entry of entries(list)) if (entry.name === 'first-contentful-paint') { fcp = true; send(); }
  });
  observe(observer, { type: 'paint', buffered: true });
  listen('load', () => {
    loaded = true;
    const generation = epoch;
    if (document.visibilityState === 'visible') timer = delay(() => {
      if (generation === epoch) { fallback = true; send(); }
    }, 300);
  });
  docListen('visibilitychange', start);
  start();
})();
