import { html, useEffect, useRef, useState } from '../vendor/preact.js';
import { bytes } from './format.js';

const ICONS = {
  plus: 'M12 5v14M5 12h14',
  search: 'M11 4a7 7 0 1 0 0 14 7 7 0 0 0 0-14ZM20 20l-4-4',
  chat: 'M4 5h16v11H9l-5 4V5Z',
  models: 'M12 3l8 4.5v9L12 21l-8-4.5v-9L12 3ZM4 7.5l8 4.5 8-4.5M12 12v9',
  system: 'M4 18a8 8 0 1 1 16 0M12 18l4-6',
  settings: 'M4 7h9M17 7h3M4 17h3M11 17h9M15 4.500v5M9 14.500v5',
  clip: 'M19 11l-7.500 7.500a4.500 4.500 0 0 1-6.400-6.400L13 4.200a3 3 0 0 1 4.300 4.300l-7.600 7.600a1.500 1.500 0 0 1-2.200-2.200L14 7.500',
  send: 'M12 19V5M6 11l6-6 6 6',
  stop: 'M7 7h10v10H7z',
  folder: 'M3 6h6l2 2h10v11H3V6Z',
  trash: 'M4 7h16M9 7V4h6v3M6 7l1 13h10l1-13',
  pin: 'M9 4h6l-1 6 3 3H7l3-3-1-6ZM12 13v7',
  copy: 'M8 8h11v12H8zM5 16V4h11',
  refresh: 'M19 12a7 7 0 1 1-2.200-5.100M19 4v4h-4',
  edit: 'M5 19l1-4L16 5l3 3L9 18l-4 1Z',
  check: 'M5 12.500l4.500 4.500L19 7.500',
  cross: 'M6 6l12 12M18 6L6 18',
  half: 'M12 4a8 8 0 1 0 0 16V4ZM12 4a8 8 0 0 1 0 16',
  download: 'M12 4v11M7 10.500l5 5 5-5M5 20h14',
  terminal: 'M4 5h16v14H4zM7.500 9.500l3 2.500-3 2.500M12.500 15h4',
  file: 'M6 3h8l4 4v14H6zM14 3v4h4',
  warning: 'M12 4l9 16H3L12 4ZM12 10v4M12 17v.500',
  think: 'M9 18h6M10 21h4M8.500 15a6 6 0 1 1 7 0',
  agent: 'M5 8h14v10H5zM12 8V4M9 12.500v1M15 12.500v1M2.500 12v3M21.500 12v3',
  open: 'M14 4h6v6M20 4l-9 9M18 14v6H4V6h6',
  panel: 'M4 5h16v14H4zM15 5v14',
  pause: 'M9 6v12M15 6v12',
  chevron: 'M9 6l6 6-6 6',
  down: 'M6 9l6 6 6-6',
  book: 'M5 4h11a3 3 0 0 1 3 3v13H8a3 3 0 0 1-3-3V4ZM5 17a3 3 0 0 1 3-3h11M9 8h6',
  cloud: 'M7 18a4 4 0 0 1-.5-8 6 6 0 0 1 11.300 1.500A3.500 3.500 0 0 1 17 18H7Z',
  sound: 'M4 10v4M8 7v10M12 4v16M16 8v8M20 10.500v3',
  video: 'M4 6h11v12H4zM15 10l5-3v10l-5-3',
  image: 'M4 5h16v14H4zM4 16l5-5 4 4 2-2 5 5M15.500 9v.500',
  save: 'M12 4v9M8.500 9.500L12 13l3.500-3.500M5 14v5h14v-5',
};

export function Icon({ name, size = 18 }) {
  return html`<svg class="icon" width=${size} height=${size} viewBox="0 0 24 24" aria-hidden="true"><path d=${ICONS[name]} /></svg>`;
}

export function IconButton({ icon, label, ...rest }) {
  return html`<button type="button" class="icon-button" title=${label} aria-label=${label} ...${rest}><${Icon} name=${icon} /></button>`;
}

// The sign of the app: the same switch that turns models on.
export function Mark({ size = 34 }) {
  return html`<svg class="mark" width=${size} height=${size} viewBox="0 0 34 34" aria-hidden="true">
    <rect width="34" height="34" rx="9" fill="#1c5fe0" /><rect x="5" y="10" width="24" height="14" rx="7" fill="#fff" /><circle cx="22" cy="17" r="4.500" fill="#1c5fe0" /></svg>`;
}

export const MODE_TEXT = { on: 'Включена', off: 'Выключена', loading: 'Включаю…' };

export function modeOf(model) {
  if (model.isLoading) {
    return 'loading';
  }
  return model.isLoaded ? 'on' : 'off';
}

export function ModelSwitch({ model, isBlocked = false, onSwitch }) {
  const mode = modeOf(model);
  return html`<button type="button" role="switch" class="switch" data-mode=${mode}
    aria-checked=${model.isLoaded} aria-label=${`${model.name}: ${model.isLoaded ? 'выключить' : 'включить'}`}
    disabled=${model.isLoading || isBlocked} onClick=${() => onSwitch(!model.isLoaded)}><i></i></button>`;
}

const LEVELS = {
  gpu: { icon: 'check', text: 'На видеокарте' },
  split: { icon: 'half', text: 'Частично в ОЗУ' },
  cpu: { icon: 'half', text: 'На процессоре' },
  disk: { icon: 'half', text: 'Частично на SSD' },
  no: { icon: 'cross', text: 'Не поместится' },
};

export function FitBadge({ level, text }) {
  return html`<span class="fit" data-level=${level}><${Icon} name=${LEVELS[level].icon} size=${15} />${text ?? LEVELS[level].text}</span>`;
}

const CAPABILITIES = {
  vision: 'видит изображения',
  tools: 'инструменты',
  thinking: 'размышляет',
  embedding: 'для поиска',
  audio: 'слышит звук',
};

export function Capabilities({ list }) {
  const known = list.filter((name) => CAPABILITIES[name]);
  return known.length > 0 && html`<span class="tags">${known.map((name) => html`<span class="tag" key=${name}>${CAPABILITIES[name]}</span>`)}</span>`;
}

// Video memory and RAM with what already lives there and what the model adds.
export function MemoryBars({ fit, step }) {
  const { budget } = fit;
  const kv = step.kvBytes;
  const parts = [
    { id: 'weights', name: 'Веса модели', size: fit.weightsBytes },
    { id: 'context', name: 'Контекст', size: kv },
    { id: 'buffers', name: 'Рабочие буферы', size: Math.max(0, step.requiredBytes - fit.weightsBytes - kv) },
  ].filter((part) => part.size > 0);
  const hasGpu = budget.vramTotal > 0;
  const vramShare = hasGpu ? Math.min(1, budget.vramAvailable / step.requiredBytes) : 0;
  const diskShare = step.diskBytes / step.requiredBytes;
  const ramUsed = budget.ramTotal - budget.ramAvailable;
  return html`<div class="memory">
    ${hasGpu && html`<${MemoryBar} name="Видеопамять" total=${budget.vramTotal} others=${budget.vramUsedByOthers} parts=${parts} share=${vramShare} />`}
    ${vramShare < 1 && html`<${MemoryBar} name="ОЗУ" total=${budget.ramTotal} others=${ramUsed} parts=${parts} share=${1 - vramShare - diskShare} />`}
    ${diskShare > 0 && html`<div class="memory-title"><span>Читается с SSD для каждого слова</span><span>${bytes(step.diskBytes)}</span></div>`}
    <ul class="legend">
      ${parts.map((part) => html`<li key=${part.id}><i data-part=${part.id}></i>${part.name}<b>${bytes(part.size)}</b></li>`)}
      <li><i data-part="others"></i>Занято другими<b>${bytes(hasGpu ? budget.vramUsedByOthers : ramUsed)}</b></li>
    </ul>
  </div>`;
}

function MemoryBar({ name, total, others, parts, share }) {
  const model = parts.reduce((sum, part) => sum + part.size, 0) * share;
  const isOver = others + model > total;
  const scale = Math.max(total, others + model);
  const width = (size) => `${(100 * size) / scale}%`;
  return html`<div class="memory-row">
    <div class="memory-title"><span>${name}</span><span>${bytes(others + model)} из ${bytes(total)}</span></div>
    <div class="bar" data-over=${isOver} role="img" aria-label=${`${name}: ${bytes(others + model)} из ${bytes(total)}`}>
      <span data-part="others" style=${{ width: width(others) }} title=${`Занято другими: ${bytes(others)}`}></span>
      ${parts.map((part) => html`<span key=${part.id} data-part=${part.id} style=${{ width: width(part.size * share) }}
        title=${`${part.name}: ${bytes(part.size * share)}`}></span>`)}
    </div>
  </div>`;
}

// A nearly full memory is a problem, a busy processor is not: only the first one turns red.
export function Meter({ value, limit = 100, isMemory }) {
  const percent = Math.min(100, (100 * value) / limit);
  return html`<span class="meter" data-high=${isMemory && percent > 90}><span style=${{ width: `${percent}%` }}></span></span>`;
}

export function Dialog({ title, children, onClose }) {
  const ref = useRef(null);
  useEffect(() => {
    ref.current.showModal();
  }, []);
  return html`<dialog ref=${ref} class="dialog" onClose=${onClose} onClick=${(event) => event.target === ref.current && ref.current.close()}>
    <div class="dialog-body"><h2>${title}</h2>${children}</div>
  </dialog>`;
}

export function Progress({ text, value }) {
  return html`<div class="progress"><span class="number">${text}</span><progress max="100" value=${value ?? undefined}></progress></div>`;
}

export function Confirm({ title, text, action, isDangerous, onConfirm, onClose }) {
  return html`<${Dialog} title=${title} onClose=${onClose}>
    <p>${text}</p>
    <div class="dialog-actions">
      <button type="button" class="button" onClick=${onClose}>Отмена</button>
      <button type="button" class=${`button ${isDangerous ? 'danger' : 'primary'}`} onClick=${() => { onClose(); onConfirm(); }}>${action}</button>
    </div>
  </${Dialog}>`;
}

// Something that opens over the page and closes with Escape or a click elsewhere.
export function usePopover() {
  const [isOpen, setOpen] = useState(false);
  const ref = useRef(null);
  useEffect(() => {
    if (!isOpen) {
      return undefined;
    }
    const close = (event) => {
      if (event.type === 'keydown' ? event.key === 'Escape' : !ref.current.contains(event.target)) {
        setOpen(false);
      }
    };
    document.addEventListener('pointerdown', close);
    document.addEventListener('keydown', close);
    return () => {
      document.removeEventListener('pointerdown', close);
      document.removeEventListener('keydown', close);
    };
  }, [isOpen]);
  return { isOpen, setOpen, ref };
}

// The title is the button itself, so there is no separate icon to look for.
export function TitleMenu({ title, items }) {
  const { isOpen, setOpen, ref } = usePopover();
  return html`<div class="menu" ref=${ref}>
    <button type="button" class="title-button" title=${title} aria-expanded=${isOpen} onClick=${() => setOpen(!isOpen)}><h1>${title}</h1><${Icon} name="down" size=${16} /></button>
    ${isOpen && html`<div class="menu-list">
      ${items.map((item) => html`<button type="button" key=${item.text} class=${item.isDangerous ? 'danger-text' : ''}
        onClick=${() => { setOpen(false); item.onClick(); }}><${Icon} name=${item.icon} />${item.text}</button>`)}
    </div>`}
  </div>`;
}
