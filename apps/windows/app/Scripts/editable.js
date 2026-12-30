(() => {
  const matches = Function.prototype.call.bind(Element.prototype.matches);
  const lower = Function.prototype.call.bind(String.prototype.toLowerCase);
  const has = Function.prototype.call.bind(Set.prototype.has);
  const some = Function.prototype.call.bind(Array.prototype.some);
  const path = Function.prototype.call.bind(Event.prototype.composedPath);
  const excluded = new Set(['button','checkbox','radio','submit','reset','range','color','file','image']);
  const editable = element => element instanceof Element && (
    element.isContentEditable || matches(element, 'textarea, select') ||
    (matches(element, 'input') && !has(excluded, lower(element.type))));
  const active = () => {
    let element = document.activeElement;
    while (element?.shadowRoot?.activeElement) element = element.shadowRoot.activeElement;
    return editable(element);
  };
  const inPath = event => some(path(event), editable);
  return { active, inPath };
})()
