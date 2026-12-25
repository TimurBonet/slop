import { html, useEffect, useRef, useState } from '../vendor/preact.js';
import { call } from './bridge.js';
import { bytes, context, time } from './format.js';
import { InstallProgress, PageFileDialog } from './setup.js';
import { attempt, cancelInstall, installOllama, refreshServer, useStore } from './store.js';
import { Confirm, FitBadge, Icon } from './ui.js';

export function SystemPage() {
  const { system, history, models } = useStore();
  const [isPageFileOpen, setPageFileOpen] = useState(false);
  if (!system) {
    return html`<main class="page"><p class="muted">Читаю показатели…</p></main>`;
  }
  const gpu = system.gpus[0];
  const vramUsed = system.gpus.reduce((sum, item) => sum + item.vramUsed, 0);
  const vramTotal = system.gpus.reduce((sum, item) => sum + item.vramTotal, 0);
  return html`<main class="page">
    <header class="page-header"><h1>Система</h1></header>
    <${Server} />
    <section>
      <h2>Нагрузка за последнюю минуту</h2>
      <div class="charts">
        <${Chart} title="Процессор" history=${history} field="cpu" note=${`${system.cpuName}, ядер: ${system.cpuCores}`} />
        <${Chart} title="ОЗУ" history=${history} field="ram" note=${`Свободно ${bytes(system.ramAvailable)} из ${bytes(system.ramTotal)}`} />
        ${gpu ? html`<${Chart} title="Видеокарта" history=${history} field="gpu"
            note=${`${system.gpus.map((item) => item.name).join(', ')}${gpu.temperature > 0 ? `, ${gpu.temperature} °C` : ''}`} />
          <${Chart} title="Видеопамять" history=${history} field="vram" note=${`Занято ${bytes(vramUsed)} из ${bytes(vramTotal)}`} />`
          : html`<p class="muted">Видеокарты с собственной памятью нет: модели будут работать на процессоре.</p>`}
      </div>
      <p class="muted small">Windows может выделить программам ещё ${bytes(system.commitAvailable)}: это общий лимит ОЗУ и файла подкачки (до ${bytes(system.pageFileMaximum)}). Модель в видеопамяти тоже его расходует. <button type="button" class="link" onClick=${() => setPageFileOpen(true)}>Как увеличить</button></p>
      ${isPageFileOpen && html`<${PageFileDialog} onClose=${() => setPageFileOpen(false)} />`}
      <p class="muted small">Диск с моделями: свободно ${bytes(system.diskFree)} из ${bytes(system.diskTotal)} (${system.modelsFolder})</p>
    </section>
    ${models.length > 0 && html`<section>
      <h2>Оптимальное окно для ваших моделей</h2>
      <p class="muted small">Посчитано по свободной памяти на этот момент.</p>
      <div class="card table-card"><table>
        <thead><tr><th>Модель</th><th>Сейчас</th><th>Быстро</th><th>Оптимально</th><th>Максимум</th></tr></thead>
        <tbody>${models.map((model) => {
          const windowOf = (id) => {
            const profile = model.fit.profiles.find((item) => item.id === id);
            return profile ? context(profile.numCtx) : '—';
          };
          return html`<tr key=${model.name}><td>${model.name}</td><td><${FitBadge} level=${model.fit.level} /></td>
            <td class="number">${windowOf('fast')}</td><td class="number"><b>${context(model.fit.recommendedContext)}</b></td><td class="number">${windowOf('wide')}</td></tr>`;
        })}</tbody>
      </table></div>
    </section>`}
    <${Log} />
  </main>`;
}

const SERVER_TEXT = {
  running: (server) => `Работает, версия ${server.version}. ${server.startedByApp ? 'Запущен этим приложением.' : 'Запущен отдельно от приложения.'}`,
  stopped: () => 'Установлен, но не запущен. Запустится и сам, когда вы включите модель.',
  notInstalled: () => 'Не установлен. Приложение скачает установщик с ollama.com, проверит его подпись и установит без консоли.',
};

function Server() {
  const { app, isInstalling } = useStore();
  const [isBusy, setBusy] = useState(false);
  const [isConfirming, setConfirming] = useState(false);
  const { server } = app;
  const run = (method) => async () => {
    setBusy(true);
    await attempt(() => call(method));
    await attempt(refreshServer);
    setBusy(false);
  };
  return html`<section class="card server" data-status=${server.status}>
    <div><h2><span class="dot"></span>Сервер Ollama</h2><p class="muted">${SERVER_TEXT[server.status](server)}</p></div>
    <div class="row">
      ${server.status === 'notInstalled' && html`<button type="button" class="button primary" disabled=${isInstalling} onClick=${installOllama}><${Icon} name="download" />Установить Ollama</button>`}
      ${isInstalling && html`<button type="button" class="button" onClick=${() => attempt(cancelInstall)}>Отменить</button>`}
      ${server.status === 'stopped' && html`<button type="button" class="button primary" disabled=${isBusy} onClick=${run('server.start')}>Запустить</button>`}
      ${server.status === 'running' && html`<button type="button" class="button" disabled=${isBusy} onClick=${() => setConfirming(true)}><${Icon} name="refresh" />Перезапустить</button>`}
      ${server.startedByApp && html`<button type="button" class="button" disabled=${isBusy} onClick=${run('server.stop')}>Остановить</button>`}
    </div>
    ${isInstalling && html`<${InstallProgress} />`}
    ${isConfirming && html`<${Confirm} title="Перезапустить сервер?" action="Перезапустить"
      text=${`Включённые модели выгрузятся, и другие программы, которые сейчас пользуются Ollama, прервутся. ${server.startedByApp ? '' : 'Значок Ollama в трее закроется, сервером будет управлять это приложение. '}Настройки памяти вступят в силу.`}
      onConfirm=${run('server.restart')} onClose=${() => setConfirming(false)} />`}
  </section>`;
}

const WIDTH = 300;
const HEIGHT = 84;
const SAMPLES = 60;

function Chart({ title, history, field, note }) {
  const [hovered, setHovered] = useState(-1);
  const offset = SAMPLES - history.length;
  const x = (index) => ((offset + index) * WIDTH) / (SAMPLES - 1);
  const y = (value) => HEIGHT - 2 - (value * (HEIGHT - 4)) / 100;
  const line = history.map((sample, index) => `${index === 0 ? 'M' : 'L'}${x(index).toFixed(1)} ${y(sample[field]).toFixed(1)}`).join('');
  const area = history.length > 0 ? `${line}L${WIDTH} ${HEIGHT}L${x(0).toFixed(1)} ${HEIGHT}Z` : '';
  const current = history[hovered] ?? history[history.length - 1];
  const onMove = (event) => {
    const box = event.currentTarget.getBoundingClientRect();
    const index = Math.round(((event.clientX - box.left) / box.width) * (SAMPLES - 1)) - offset;
    setHovered(index >= 0 && index < history.length ? index : -1);
  };
  return html`<figure class="card chart">
    <figcaption><span>${title}</span><b class="number">${current ? Math.round(current[field]) : 0}%</b>
      <small class="muted number">${hovered >= 0 && history[hovered] ? time(history[hovered].time) : ''}</small></figcaption>
    <svg viewBox=${`0 0 ${WIDTH} ${HEIGHT}`} preserveAspectRatio="none" role="img" aria-label=${`${title}: сейчас ${current ? Math.round(current[field]) : 0}%`}
      onPointerMove=${onMove} onPointerLeave=${() => setHovered(-1)}>
      <path class="grid" d=${`M0 ${y(100)}H${WIDTH}M0 ${y(50)}H${WIDTH}M0 ${y(0)}H${WIDTH}`} />
      <path class="area" d=${area} /><path class="line" d=${line} />
      ${hovered >= 0 && history[hovered] && html`<path class="cross" d=${`M${x(hovered)} 0V${HEIGHT}`} />`}
    </svg>
    <p class="muted small">${note}</p>
  </figure>`;
}

const LOG_FILTERS = { actions: 'Действия', all: 'Всё, включая сервер' };

function Log() {
  const { log } = useStore();
  const [filter, setFilter] = useState('actions');
  const box = useRef(null);
  const shown = log.filter((entry) => filter === 'all' || entry.kind !== 'server');
  useEffect(() => {
    box.current.scrollTop = box.current.scrollHeight;
  }, [shown.length]);
  return html`<section>
    <div class="row between"><h2>Журнал</h2><div class="tabs">${Object.entries(LOG_FILTERS).map(([id, text]) => html`<button type="button" key=${id}
      aria-selected=${filter === id} onClick=${() => setFilter(id)}>${text}</button>`)}</div></div>
    <p class="muted small">Что приложение делает вместо консоли.</p>
    <div class="log" ref=${box} tabindex="0">${shown.length === 0
      ? html`<p>Пока ничего не запускалось.</p>`
      : shown.map((entry, index) => html`<p key=${index} data-kind=${entry.kind}><time>${time(entry.time)}</time>${entry.kind === 'command' ? '> ' : ''}${entry.text}</p>`)}</div>
  </section>`;
}
