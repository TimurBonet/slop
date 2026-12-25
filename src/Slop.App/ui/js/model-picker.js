import { html } from '../vendor/preact.js';
import { bytes, context } from './format.js';
import { attempt, chatSettings, describeModel, selectModel, set, switchModel, titleOf, useStore } from './store.js';
import { FitBadge, Icon, modeOf, ModelSwitch, usePopover } from './ui.js';

// Chooses who answers, and turns local models on and off without leaving the chat.
export function ModelPicker() {
  const { models, providers } = useStore();
  const { isOpen, setOpen, ref } = usePopover();
  const selected = chatSettings().model;
  const model = describeModel(selected);
  const local = models.filter((item) => item.capabilities.includes('completion'));
  const groups = (providers ?? []).filter((provider) => provider.models.length > 0);
  const pick = (name) => {
    setOpen(false);
    attempt(() => selectModel(name));
  };
  const openCatalog = () => set({ page: 'models', modelsTab: 'catalog' });
  return html`<div class="picker" ref=${ref}>
    <button type="button" class="picker-button" aria-label=${`Модель: ${selected ? titleOf(selected) : 'не выбрана'}`} aria-expanded=${isOpen} onClick=${() => setOpen(!isOpen)}>
      <${ModelMark} model=${model} /><span>${labelOf(selected, model)}</span><${Icon} name="down" size=${15} /></button>
    ${isOpen && html`<div class="picker-list">
      ${local.length > 0 && html`<h3>На этом компьютере</h3>
        ${local.map((item) => html`<div class="picker-row" key=${item.name}>
          <button type="button" aria-pressed=${item.name === selected} onClick=${() => pick(item.name)}><span><b>${item.name}</b>
            <small class="number"><${FitBadge} level=${item.fit.level} />${bytes(item.fit.requiredBytes)}, окно ${context(item.fit.numCtx)}</small></span>
            ${item.name === selected && html`<${Icon} name="check" />`}</button>
          <${ModelSwitch} model=${item} onSwitch=${(isOn) => attempt(() => switchModel(item.name, isOn))} /></div>`)}`}
      ${groups.map((provider) => html`<h3>${provider.name}, ${provider.isLocal ? 'на этом компьютере' : 'облако'}</h3>
        ${provider.models.map((item) => html`<div class="picker-row" key=${item.name}><button type="button" aria-pressed=${item.name === selected} onClick=${() => pick(item.name)}>
          <span><b>${item.id}</b></span>${item.name === selected && html`<${Icon} name="check" />`}</button></div>`)}`)}
      ${local.length + groups.length === 0 && html`<h3>Пока нет ни одной модели</h3>`}
      <button type="button" class="link" onClick=${openCatalog}>Скачать другую модель</button>
    </div>`}
  </div>`;
}

function labelOf(name, model) {
  if (model) {
    return model.title;
  }
  return name ? `${titleOf(name)} (недоступна)` : 'Выберите модель';
}

function ModelMark({ model }) {
  if (model?.isCloud) {
    return html`<${Icon} name="cloud" size=${16} />`;
  }
  return html`<span class="dot" data-mode=${model?.local ? modeOf(model.local) : 'off'}></span>`;
}
