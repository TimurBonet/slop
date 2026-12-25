import { html, useEffect, useMemo, useState } from '../vendor/preact.js';
import { call } from './bridge.js';
import { bytes, context, duration, plural } from './format.js';
import { Providers } from './providers.js';
import { attempt, loadModels, refreshBudget, selectModel, set, showPanel, switchModel, toast, useStore } from './store.js';
import { Capabilities, Confirm, FitBadge, Icon, IconButton, MemoryBars, MODE_TEXT, modeOf, ModelSwitch } from './ui.js';

const GB = 1e9;

export function ModelsPage() {
  const { models, modelsTab, pulls, app } = useStore();
  const tab = modelsTab || (models.length > 0 ? 'installed' : 'catalog');
  const setTab = (id) => set({ modelsTab: id });
  const active = Object.values(pulls);
  const importFile = () => attempt(async () => {
    const { name } = await call('models.import');
    if (name) {
      toast(`Модель ${name} добавлена`);
      await loadModels();
    }
  });
  return html`<main class="page">
    <header class="page-header">
      <h1>Модели</h1><span class="spacer"></span>
      <button type="button" class="button" disabled=${app.server.status === 'notInstalled'} title="Добавить модель из файла .gguf на диске" onClick=${importFile}>
        <${Icon} name="file" />Добавить из файла</button>
    </header>
    <div class="tabs" role="tablist">
      <button type="button" role="tab" aria-selected=${tab === 'installed'} onClick=${() => setTab('installed')}>На этом компьютере</button>
      <button type="button" role="tab" aria-selected=${tab === 'catalog'} onClick=${() => setTab('catalog')}>Каталог</button>
      <button type="button" role="tab" aria-selected=${tab === 'providers'} onClick=${() => setTab('providers')}>Облако и программы</button>
    </div>
    ${active.length > 0 && html`<section class="card pulls">${active.map((pull) => html`<${Pull} key=${pull.name} pull=${pull} />`)}</section>`}
    ${tab === 'installed' && html`<${Installed} onCatalog=${() => setTab('catalog')} />`}
    ${tab === 'catalog' && html`<${Catalog} />`}
    ${tab === 'providers' && html`<${Providers} />`}
  </main>`;
}

function Pull({ pull }) {
  const isStopped = pull.status === 'Пауза' || pull.status === 'Ошибка';
  const percent = pull.totalBytes > 0 ? (100 * pull.completedBytes) / pull.totalBytes : 0;
  const left = pull.bytesPerSecond > 0 ? duration((pull.totalBytes - pull.completedBytes) / pull.bytesPerSecond) : '';
  const dismiss = () => attempt(async () => {
    await call('pull.dismiss', { name: pull.name });
    set((state) => ({ pulls: Object.fromEntries(Object.entries(state.pulls).filter(([name]) => name !== pull.name)) }));
  });
  return html`<div class="pull">
    <b>${pull.name}</b>
    <span class="muted number">${pull.status}${pull.totalBytes > 0 && !pull.isDone ? `: ${bytes(pull.completedBytes)} из ${bytes(pull.totalBytes)}` : ''}
      ${pull.bytesPerSecond > 0 && !pull.isDone ? `, ${bytes(pull.bytesPerSecond)}/с, осталось ${left}` : ''}</span>
    <span class="row">
      ${!pull.isDone && !isStopped && html`<${IconButton} icon="pause" label="Приостановить" onClick=${() => attempt(() => call('pull.pause', { name: pull.name }))} />`}
      ${isStopped && html`<button type="button" class="button small" onClick=${() => attempt(() => call('pull.start', { name: pull.name }))}>Продолжить</button>`}
      ${(pull.isDone || isStopped) && html`<${IconButton} icon="cross" label="Убрать из списка" onClick=${dismiss} />`}
    </span>
    <progress max="100" value=${percent} aria-label=${`Скачивание ${pull.name}`}></progress>
    ${pull.error && html`<p class="notice bad"><${Icon} name="warning" />${pull.error}</p>`}
  </div>`;
}

function Installed({ onCatalog }) {
  const { models, modelsError, app, selectedModel, isPanelOpen } = useStore();
  const [removing, setRemoving] = useState(null);
  if (app.server.status !== 'running') {
    return html`<div class="empty"><p>Сервер Ollama не работает, поэтому список моделей недоступен.</p>
      <button type="button" class="button primary" onClick=${() => set({ page: 'system' })}>Перейти к серверу</button></div>`;
  }
  if (modelsError) {
    return html`<p class="notice bad"><${Icon} name="warning" />${modelsError}</p>`;
  }
  if (models.length === 0) {
    return html`<div class="empty"><p>Здесь появятся скачанные модели.</p>
      <button type="button" class="button primary" onClick=${onCatalog}>Выбрать в каталоге</button></div>`;
  }
  const open = (name) => {
    showPanel(true);
    attempt(() => selectModel(name));
  };
  return html`<div class="card table-card"><table class="model-table">
    <thead><tr><th>Модель</th><th>Размер</th><th>Память</th><th>Состояние</th><th></th></tr></thead>
    <tbody>${models.map((model) => {
      const canTalk = model.capabilities.includes('completion');
      const name = html`<b>${model.name}</b>`;
      return html`<tr key=${model.name} data-selected=${isPanelOpen && model.name === selectedModel}>
        <td>${canTalk ? html`<button type="button" class="model-name" title="Память и настройки" onClick=${() => open(model.name)}>${name}</button>` : html`<span class="model-name">${name}</span>`}
          <${Capabilities} list=${model.capabilities} /></td>
        <td><span class="cell number">${bytes(model.sizeBytes)}<span class="muted small">${[model.parameterSize, model.quantization].filter(Boolean).join(', ')}</span></span></td>
        <td><span class="cell number"><${FitBadge} level=${model.fit.level} /><span class="muted small">${bytes(model.fit.requiredBytes)}, окно ${context(model.fit.numCtx)}</span></span></td>
        <td>${canTalk && html`<span class="state"><${ModelSwitch} model=${model} onSwitch=${(isOn) => attempt(() => switchModel(model.name, isOn))} />${MODE_TEXT[modeOf(model)]}</span>`}</td>
        <td class="actions">
          ${canTalk && html`<${IconButton} icon="chat" label=${`Новый чат с ${model.name}`} onClick=${() => { set({ chat: null, page: 'chat' }); attempt(() => selectModel(model.name)); }} />`}
          <${IconButton} icon="trash" label=${`Удалить ${model.name}`} onClick=${() => setRemoving(model)} /></td>
      </tr>`;
    })}</tbody></table>
    ${removing && html`<${Confirm} title=${`Удалить ${removing.name}?`} isDangerous action="Удалить"
      text=${`Освободится ${bytes(removing.sizeBytes)}. Чтобы вернуть модель, её придётся скачать снова.`}
      onConfirm=${() => attempt(async () => { await call('models.delete', { name: removing.name }); await loadModels(); })} onClose=${() => setRemoving(null)} />`}
  </div>`;
}

/* ---------- catalog ---------- */

const FILTERS = [
  { id: 'fits', text: 'Поместятся на видеокарту' },
  { id: 'tools', text: 'Инструменты' },
  { id: 'vision', text: 'Видят изображения' },
  { id: 'thinking', text: 'Размышляют' },
];

// "8x7b" means eight blocks of seven billion parameters.
function parametersOf(size) {
  const unit = { m: 1e6, b: 1e9, t: 1e12 }[size.slice(-1)];
  return size.slice(0, -1).replace(/^e/, '').split('x').reduce((product, part) => product * Number(part), 1) * unit;
}

// Quick guess for the list: usual 4-bit weights plus a short context. The exact check runs when a size is opened.
function guessLevel(weights, budget) {
  const required = weights * 1.12 + 0.6 * GB;
  if (budget.vramTotal > 0 && required <= budget.gpuRoom) {
    return 'gpu';
  }
  const isAboveCommit = budget.vramTotal > 0 && required > budget.commitAvailable;
  if (isAboveCommit || required > budget.vramAvailable + budget.ramAvailable) {
    return 'no';
  }
  return budget.vramTotal > 0 ? 'split' : 'cpu';
}

const guessSize = (size, budget) => guessLevel(parametersOf(size) * 0.62, budget);

function Catalog() {
  const { budget } = useStore();
  const [models, setModels] = useState([]);
  const [error, setError] = useState('');
  const [query, setQuery] = useState('');
  const [filters, setFilters] = useState([]);
  const [opened, setOpened] = useState('');

  const load = async (refresh) => {
    setError('');
    try {
      setModels(await call('catalog.list', { refresh }));
    } catch (problem) {
      setError(problem.message);
    }
  };
  useEffect(() => {
    load(false);
    attempt(refreshBudget);
  }, []);

  const best = budget?.vramTotal > 0 ? 'gpu' : 'cpu';
  const shown = useMemo(() => {
    const words = query.trim().toLowerCase().split(/\s+/).filter(Boolean);
    return models.filter((model) => {
      const text = `${model.name} ${model.description}`.toLowerCase();
      return words.every((word) => text.includes(word)) && filters.every((filter) => (filter === 'fits'
        ? budget && model.sizes.some((size) => guessSize(size, budget) === best)
        : model.capabilities.includes(filter)));
    });
  }, [models, query, filters, budget]);

  const toggle = (id) => setFilters(filters.includes(id) ? filters.filter((item) => item !== id) : [...filters, id]);
  const exact = query.trim();
  const isAddress = /^[\w.\-/]+(:[\w.-]+)?$/.test(exact) && (/[:/]/.test(exact) || (models.length > 0 && shown.length === 0));
  return html`<div class="catalog">
    <div class="search-row">
      <label class="search"><${Icon} name="search" /><input type="search" placeholder="Название, автор/модель:тег или hf.co/автор/модель" aria-label="Поиск модели"
        value=${query} onInput=${(event) => setQuery(event.target.value)} /></label>
      <${IconButton} icon="refresh" label="Обновить каталог" onClick=${() => load(true)} />
    </div>
    <div class="filters">${FILTERS.map((filter) => html`<button type="button" key=${filter.id} class="toggle" aria-pressed=${filters.includes(filter.id)}
      onClick=${() => toggle(filter.id)}>${filter.text}</button>`)}
      ${models.length > 0 && html`<span class="muted small">${plural(shown.length, 'модель', 'модели', 'моделей')}</span>`}</div>
    ${error && html`<p class="notice bad"><${Icon} name="warning" />${error}</p>`}
    ${!error && models.length === 0 && html`<p class="muted">Загружаю каталог…</p>`}
    ${isAddress && html`<section class="card catalog-item"><${Variant} key=${exact} name=${exact} /></section>`}
    ${shown.length > 0 && html`<ul class="card catalog-list">${shown.map((model) => html`<${CatalogItem} key=${model.name} model=${model} budget=${budget}
      isOpen=${opened === model.name} onToggle=${() => setOpened(opened === model.name ? '' : model.name)} />`)}</ul>`}
  </div>`;
}

function CatalogItem({ model, budget, isOpen, onToggle }) {
  return html`<li class="catalog-item">
    <button type="button" class="catalog-head" aria-expanded=${isOpen} onClick=${onToggle}>
      <span class="catalog-title"><b>${model.name}</b><${Capabilities} list=${model.capabilities} /></span>
      <span class="catalog-text">${model.description}</span>
      <span class="sizes">${budget && model.sizes.map((size) => html`<span key=${size} class="size" data-level=${guessSize(size, budget)}>${size}</span>`)}
        <span class="muted small number">${model.pulls && `${model.pulls} скачиваний`}</span></span>
      <${Icon} name="chevron" />
    </button>
    ${isOpen && html`<${Variants} model=${model} budget=${budget} />`}
  </li>`;
}

function Variants({ model, budget }) {
  const [tags, setTags] = useState(null);
  const [selected, setSelected] = useState('');
  useEffect(() => {
    attempt(async () => {
      const list = await call('catalog.tags', { name: model.name });
      setTags(list);
      // Offer the largest usual variant that fits.
      const usual = list.filter((tag) => /:(\d|e\d|latest)[^-]*$/.test(tag.name));
      const fitting = usual.filter((tag) => guessLevel(tag.sizeBytes, budget) === (budget.vramTotal > 0 ? 'gpu' : 'cpu'));
      const best = (fitting.length > 0 ? fitting : usual.slice(0, 1)).reduce((a, b) => (a && a.sizeBytes >= b.sizeBytes ? a : b), null);
      setSelected((best ?? list[0])?.name ?? '');
    });
  }, []);
  if (!tags) {
    return html`<p class="muted small">Загружаю варианты…</p>`;
  }
  return html`<div class="variants">
    <label class="variant-pick"><span>Вариант</span>
      <select class="field" value=${selected} onChange=${(event) => setSelected(event.target.value)}>
        ${tags.map((tag) => html`<option key=${tag.name} value=${tag.name}>${tag.name}, ${bytes(tag.sizeBytes)}</option>`)}
      </select></label>
    ${selected && html`<${Variant} key=${selected} name=${selected} />`}
  </div>`;
}

// Exact check of one variant before downloading.
function Variant({ name }) {
  const { models, pulls } = useStore();
  const [result, setResult] = useState(null);
  const [error, setError] = useState('');
  useEffect(() => {
    let isCurrent = true;
    // The name may still be being typed.
    const timer = setTimeout(async () => {
      try {
        const found = await call('catalog.inspect', { name });
        isCurrent && setResult(found);
      } catch (problem) {
        isCurrent && setError(problem.message);
      }
    }, 400);
    return () => {
      isCurrent = false;
      clearTimeout(timer);
    };
  }, []);
  if (error) {
    return html`<p class="muted">${error}</p>`;
  }
  if (!result) {
    return html`<p class="muted small">Проверяю, поместится ли ${name}…</p>`;
  }
  const { fit } = result;
  const step = fit.steps.find((item) => item.numCtx === fit.numCtx);
  const fullName = name.includes(':') ? name : `${name}:latest`;
  const isInstalled = models.some((model) => model.name === fullName);
  const pull = pulls[name];
  const isBusy = pull && !pull.isDone && pull.status !== 'Пауза' && pull.status !== 'Ошибка';
  return html`<div class="variant">
    <div class="stack">
      <div class="row between"><${FitBadge} level=${fit.level} text=${fit.headline} /><b class="number">${name}</b></div>
      <p>${fit.explanation}</p>
      <${MemoryBars} fit=${fit} step=${step} />
      ${fit.isApproximate && html`<p class="muted small">Модель не описала своё устройство, поэтому оценка приблизительная.</p>`}
      ${fit.needsDisk && html`<p class="notice"><${Icon} name="warning" />Можно включить, если читать веса с SSD: такая галочка появится в настройках модели после скачивания. Отвечать модель будет очень медленно.</p>`}
      ${fit.warnings.map((text) => html`<p class="notice" key=${text}><${Icon} name="warning" />${text}</p>`)}
    </div>
    <div class="stack">
      <dl class="advice">${fit.settings.map((item) => html`<div key=${item.name}><dt>${item.name}</dt><dd><b>${item.value}</b><span>${item.reason}</span></dd></div>`)}</dl>
      <button type="button" class=${`button ${fit.level === 'no' ? '' : 'primary'}`} disabled=${isInstalled || isBusy}
        onClick=${() => attempt(() => call('pull.start', { name }))}>
        <${Icon} name="download" />${isInstalled ? 'Уже скачана' : isBusy ? 'Скачивается' : `Скачать, ${bytes(result.downloadBytes)}`}</button>
    </div>
  </div>`;
}
