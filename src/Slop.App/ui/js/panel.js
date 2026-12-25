import { html, useEffect, useState } from '../vendor/preact.js';
import { bytes, context } from './format.js';
import { PageFileDialog } from './setup.js';
import { attempt, describeModel, saveProfile, set, showPanel, switchModel, useStore } from './store.js';
import { Capabilities, FitBadge, Icon, IconButton, MemoryBars, MODE_TEXT, modeOf, ModelSwitch } from './ui.js';

export function Panel() {
  const { selectedModel, app } = useStore();
  const model = describeModel(selectedModel);
  return html`<aside class="panel">
    <header><h2>${model ? model.title : 'Модель'}</h2><${IconButton} icon="cross" label="Скрыть" onClick=${() => showPanel(false)} /></header>
    <${ModelControls} key=${selectedModel} model=${model} status=${app.server.status} />
  </aside>`;
}

function ModelControls({ model, status }) {
  if (model?.local) {
    return html`<${MainSwitch} model=${model.local} /><${Fit} model=${model.local} /><${Answers} model=${model} />`;
  }
  if (model) {
    return html`<${Remote} model=${model} /><${Answers} model=${model} />`;
  }
  if (status !== 'running') {
    return html`<${ServerOff} status=${status} />`;
  }
  return html`<p class="muted">Скачайте первую модель: каталог подскажет, какие поместятся на этот компьютер.</p>
    <button type="button" class="button primary" onClick=${() => set({ page: 'models', modelsTab: 'catalog' })}>Открыть каталог</button>`;
}

// A model that is run by a cloud or by another program: there is nothing to switch on and no memory to plan.
function Remote({ model }) {
  return html`<section class="stack">
    <div class="row"><${Icon} name=${model.isCloud ? 'cloud' : 'system'} /><b>${model.service}</b></div>
    <p class="muted small">${model.isCloud
      ? 'Модель работает в интернете и не занимает память компьютера. Переписка, файлы и отрывки из базы знаний уходят туда, поэтому не отправляйте секретное.'
      : 'Модель запускает другая программа, памятью и окном контекста управляет она.'}</p>
    ${model.contextLength > 0 && html`<div class="row between"><span>Окно контекста</span><b class="number">${context(model.contextLength)}</b></div>`}
  </section>`;
}

function ServerOff({ status }) {
  const isInstalled = status === 'stopped';
  return html`<div class="stack">
    <p class="muted">${isInstalled ? 'Сервер Ollama не запущен.' : 'Ollama не установлена. Она выполняет модели на этом компьютере.'}</p>
    <button type="button" class="button primary" onClick=${() => set({ page: 'system' })}>${isInstalled ? 'Запустить' : 'Установить'}</button>
  </div>`;
}

function MainSwitch({ model }) {
  const isImpossible = model.fit.level === 'no' && !model.isLoaded;
  return html`<div class="card power"><div><b>${MODE_TEXT[modeOf(model)]}</b><span class="muted small number">${model.isLoaded
      ? `${bytes(model.loadedBytes)}, окно ${context(model.loadedContext)}`
      : `${model.parameterSize}, ${model.quantization}, ${bytes(model.sizeBytes)}`}</span></div>
    <${ModelSwitch} model=${model} isBlocked=${isImpossible} onSwitch=${(isOn) => attempt(() => switchModel(model.name, isOn))} /></div>`;
}

function Fit({ model }) {
  const { fit, profile } = model;
  const [draft, setDraft] = useState(fit.numCtx);
  const [isPageFileOpen, setPageFileOpen] = useState(false);
  useEffect(() => setDraft(fit.numCtx), [fit.numCtx]);
  const index = Math.max(0, fit.steps.findIndex((step) => step.numCtx === draft));
  const step = fit.steps[index];
  const isAuto = profile.numCtx === 0;
  const needsRestart = model.isLoaded && (model.loadedContext !== fit.numCtx || model.needsReload);
  const pageFile = fit.settings.find((item) => item.name === 'Файл подкачки');
  const save = (numCtx) => attempt(() => saveProfile(model.name, { numCtx }));
  return html`<section class="stack">
    <div class="row between"><${FitBadge} level=${step.level} text=${step.level === fit.level ? fit.headline : undefined} />
      ${(step.level === 'split' || step.level === 'disk') && html`<span class="muted">${step.gpuPercent}% на видеокарте</span>`}</div>
    ${step.numCtx === fit.numCtx && html`<p class="muted small">${fit.explanation}</p>`}
    <${MemoryBars} fit=${fit} step=${step} />
    ${fit.warnings.map((text) => html`<p class="notice" key=${text}><${Icon} name="warning" />${text}</p>`)}
    ${pageFile && html`<button type="button" class="link" onClick=${() => setPageFileOpen(true)}>Как увеличить файл подкачки ${pageFile.value}</button>`}
    ${isPageFileOpen && html`<${PageFileDialog} advised=${pageFile?.value} onClose=${() => setPageFileOpen(false)} />`}
    <div>
      <label class="row between" for="context-size"><span>Окно контекста</span><b class="number">${context(step.numCtx)}${isAuto ? ' (авто)' : ''}</b></label>
      <input id="context-size" type="range" min="0" max=${fit.steps.length - 1} value=${index} aria-valuetext=${context(step.numCtx)}
        onInput=${(event) => setDraft(fit.steps[event.target.value].numCtx)}
        onChange=${(event) => save(fit.steps[event.target.value].numCtx)} />
      <div class="profiles">
        ${fit.profiles.map((item) => html`<button type="button" key=${item.id} title=${item.description} aria-pressed=${item.numCtx === fit.numCtx}
          onClick=${() => save(item.id === 'balanced' ? 0 : item.numCtx)}><span>${item.title}</span><b>${context(item.numCtx)}</b></button>`)}
      </div>
    </div>
    ${fit.needsDisk && html`<p class="notice"><${Icon} name="warning" />Эту модель можно включить, если читать веса с SSD. Отвечать она будет очень медленно.</p>`}
    ${(fit.canReadFromDisk || profile.readsFromDisk || (profile.numGpu >= 0 && fit.budget.vramTotal > 0)) && html`<label class="option"><input type="checkbox" class="check" checked=${profile.readsFromDisk}
        onChange=${(event) => attempt(() => saveProfile(model.name, { readsFromDisk: event.target.checked }))} /><span>Читать веса с SSD</span>
      <small class="muted">То, что не вошло в видеокарту, останется в файле на SSD: ОЗУ занимает кэш, который Windows может освободить, а файл подкачки не расходуется. Модель включается медленнее и отвечает немного медленнее.</small></label>`}
    ${needsRestart && html`<button type="button" class="button" onClick=${() => attempt(() => switchModel(model.name, true))}>
      <${Icon} name="refresh" />Включить заново с новыми настройками</button>`}
    <details class="fold">
      <summary>Рекомендуемые настройки</summary>
      <dl class="advice">${fit.settings.map((item) => html`<div key=${item.name}><dt>${item.name}</dt><dd><b>${item.value}</b><span>${item.reason}</span></dd></div>`)}</dl>
    </details>
  </section>`;
}

const SAMPLING = [
  { key: 'temperature', name: 'Температура', hint: 'Выше: разнообразнее. Ниже: точнее', step: 0.1, min: 0, max: 2 },
  { key: 'topP', name: 'Top P', hint: 'Доля вероятных слов, из которых идёт выбор', step: 0.05, min: 0, max: 1 },
  { key: 'topK', name: 'Top K', hint: 'Сколько слов рассматривать', step: 1, min: 1, max: 200 },
  { key: 'repeatPenalty', name: 'Штраф за повторы', hint: 'Больше 1: меньше повторов', step: 0.05, min: 0.5, max: 2 },
];

function Answers({ model }) {
  const save = (key, text) => attempt(() => saveProfile(model.name, { [key]: text === '' ? (key === 'numGpu' ? -1 : null) : Number(text) }));
  // Clouds do not accept the other parameters.
  const sampling = model.local ? SAMPLING : SAMPLING.filter((item) => item.key === 'temperature' || item.key === 'topP');
  return html`<details class="fold">
    <summary>Параметры ответа</summary>
    <div class="fields">
      ${sampling.map((item) => html`<label key=${item.key} title=${item.hint}><span>${item.name}</span>
        <input class="field" type="number" step=${item.step} min=${item.min} max=${item.max} placeholder="авто"
          value=${model.profile[item.key] ?? ''} onChange=${(event) => save(item.key, event.target.value)} /></label>`)}
      ${model.local && html`<label title="Сколько слоёв держать на видеокарте. Обычно Ollama выбирает лучше сама"><span>Слоёв на видеокарте</span>
        <input class="field" type="number" min="0" step="1" placeholder="авто" value=${model.profile.numGpu < 0 ? '' : model.profile.numGpu}
          onChange=${(event) => save('numGpu', event.target.value)} /></label>`}
    </div>
    <${Capabilities} list=${model.capabilities} />
  </details>`;
}
