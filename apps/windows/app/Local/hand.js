(() => {
  const input = document.querySelector('#target');
  let pending = Promise.resolve();
  for (const phase of ['compositionstart', 'compositionupdate', 'compositionend']) {
    input.addEventListener(phase, event => {
      const body = JSON.stringify({ phase, time: phase === 'compositionend' && event.data === '時間' });
      pending = pending.then(() => fetch('/hand-composition', {
        method: 'POST', headers: { 'Content-Type': 'application/json' }, body
      })).catch(() => {});
    });
  }
})();
