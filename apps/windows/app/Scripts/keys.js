(() => {
  const bridge = window.chrome?.webview;
  if (!bridge) return;
  const post = bridge.postMessage.bind(bridge);
  const listen = window.addEventListener.bind(window);
  const prevent = Function.prototype.call.bind(Event.prototype.preventDefault);
  const stop = Function.prototype.call.bind(Event.prototype.stopImmediatePropagation);
  const lower = Function.prototype.call.bind(String.prototype.toLowerCase);
  const has = Function.prototype.call.bind(Set.prototype.has);
  const add = Function.prototype.call.bind(Set.prototype.add);
  const remove = Function.prototype.call.bind(Set.prototype.delete);
  const { inPath, active } = __NOREN_EDITABLE__;
  const held = new Set();
  const commands = new Set(['j','k','m','r']);
  const token = '__NOREN_TOKEN__';
  listen('keydown', e => {
    if (!e.isTrusted || e.isComposing || e.keyCode === 229 || e.ctrlKey || e.altKey || e.metaKey || e.shiftKey ||
        inPath(e) || active()) return;
    const key = lower(e.key);
    if (!has(commands, key)) return;
    prevent(e); stop(e); add(held, e.code);
    post('{"noren":"key","key":"'+key+'","token":"'+token+'"}');
  }, true);
  listen('keyup', e => { if (remove(held, e.code)) { prevent(e); stop(e); } }, true);
})();
