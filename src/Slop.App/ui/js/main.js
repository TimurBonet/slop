import { html, render } from '../vendor/preact.js';
import { call } from './bridge.js';
import { ChatPage } from './chat.js';
import { bytes } from './format.js';
import { KnowledgePage } from './knowledge.js';
import { ModelsPage } from './models.js';
import { Panel } from './panel.js';
import { SettingsPage } from './settings.js';
import { SetupDialog } from './setup.js';
import { attempt, describeModel, dismissToast, listen, loadApp, loadChats, loadModels, loadProviders, newChat, openChat, refreshSystem, set, showPanel, useStore } from './store.js';
import { SystemPage } from './system.js';
import { Icon, Mark } from './ui.js';

const SYSTEM_INTERVAL = 1000;
const MODELS_INTERVAL = 15000;

const PAGES = { chat: ChatPage, models: ModelsPage, knowledge: KnowledgePage, system: SystemPage, settings: SettingsPage };
const LINKS = [
  { id: 'models', icon: 'models', text: 'Модели' },
  { id: 'knowledge', icon: 'book', text: 'База знаний' },
  { id: 'system', icon: 'system', text: 'Система' },
];

function App() {
  const { app, page, toasts, isPanelOpen } = useStore();
  if (!app) {
    return null;
  }
  const Page = PAGES[page];
  const hasPanel = page === 'chat' || page === 'models';
  return html`<div class="shell" data-panel=${hasPanel && isPanelOpen}>
    <${Sidebar} />
    <${Page} />
    ${page === 'chat' && !isPanelOpen && html`<${PanelButton} />`}
    ${hasPanel && isPanelOpen && html`<${Panel} />`}
    <${StatusBar} />
    <${SetupDialog} />
    <div class="toasts" aria-live="polite">${toasts.map((item) => html`<div class="toast" key=${item.id} data-kind=${item.kind}>${item.text}
      <button type="button" aria-label="Закрыть" onClick=${() => dismissToast(item.id)}><${Icon} name="cross" size=${14} /></button></div>`)}</div>
  </div>`;
}

// Tells at a glance whether the model fits, and opens the details.
function PanelButton() {
  const { selectedModel } = useStore();
  const model = describeModel(selectedModel);
  const fit = model?.local?.fit;
  return html`<button type="button" class="button small panel-button" data-level=${fit?.level} title="Память и настройки модели" onClick=${() => showPanel(true)}>
    ${fit ? html`<span class="dot"></span><span class="number">${bytes(fit.requiredBytes)}</span>` : 'Настройки модели'}<${Icon} name="panel" /></button>`;
}

function Sidebar() {
  const { chats, chat, search, page, pulls, isAnswering, permissions } = useStore();
  const downloading = Object.values(pulls).filter((pull) => !pull.isDone && !pull.error && pull.status !== 'Пауза').length;
  const find = (event) => {
    set({ search: event.target.value });
    attempt(loadChats);
  };
  const markOf = (id) => {
    if (permissions.some((request) => request.chatId === id)) {
      return 'ждёт';
    }
    return isAnswering[id] ? 'пишет' : '';
  };
  return html`<nav class="sidebar" aria-label="Чаты и разделы">
    <div class="brand"><${Mark} /><div><b>SLOP</b><small>Self-hosted LLM Operations Panel</small></div></div>
    <div class="nav">
      <button type="button" class="new-chat" onClick=${newChat}><${Icon} name="plus" />Новый чат</button>
      ${LINKS.map((link) => html`<button type="button" key=${link.id} aria-current=${page === link.id} onClick=${() => set({ page: link.id })}>
        <${Icon} name=${link.icon} />${link.text}${link.id === 'models' && downloading > 0 && html`<em class="number">скачивается: ${downloading}</em>`}</button>`)}
    </div>
    <label class="search"><${Icon} name="search" size=${16} /><input type="search" placeholder="Поиск в чатах" aria-label="Поиск в чатах" value=${search} onInput=${find} /></label>
    <ul class="nav chat-list">
      ${chats.map((item) => html`<li key=${item.id}><button type="button" aria-current=${page === 'chat' && chat?.id === item.id} title=${item.title}
        onClick=${() => attempt(() => openChat(item.id))}>${item.isPinned && html`<${Icon} name="pin" size=${14} />`}<span>${item.title || 'Новый чат'}</span><em>${markOf(item.id)}</em></button></li>`)}
      ${chats.length === 0 && html`<li class="muted small">${search ? 'Ничего не найдено' : 'Здесь появятся ваши чаты'}</li>`}
    </ul>
    <div class="nav last"><button type="button" aria-current=${page === 'settings'} onClick=${() => set({ page: 'settings' })}><${Icon} name="settings" />Настройки</button></div>
  </nav>`;
}

const ENGINE_TEXT = { running: 'Ollama работает', stopped: 'Ollama остановлена', notInstalled: 'Ollama не установлена' };

// The state of the computer on every page.
function StatusBar() {
  const { app, system, history } = useStore();
  const now = history[history.length - 1];
  const vram = (system?.gpus ?? []).reduce((sum, gpu) => ({ used: sum.used + gpu.vramUsed, total: sum.total + gpu.vramTotal }), { used: 0, total: 0 });
  return html`<footer class="status-bar number">
    <button type="button" class="engine" data-status=${app.server.status} title="Открыть страницу «Система»" onClick=${() => set({ page: 'system' })}><span class="dot"></span>${ENGINE_TEXT[app.server.status]}</button>
    ${now && html`<span>Процессор <b>${Math.round(now.cpu)}%</b></span><span>ОЗУ <b>${Math.round(now.ram)}%</b></span>`}
    ${now && vram.total > 0 && html`<span>Видеокарта <b>${Math.round(now.gpu)}%</b></span><span>Видеопамять <b>${bytes(vram.used)}</b> из ${bytes(vram.total)}</span>`}
    <span class="spacer"></span><span>Версия ${app.version}</span>
  </footer>`;
}

async function start() {
  listen();
  await attempt(loadApp);
  render(html`<${App} />`, document.getElementById('root'));
  await Promise.all([
    attempt(loadModels),
    attempt(loadProviders),
    attempt(loadChats),
    attempt(async () => set({ log: await call('app.log') })),
    attempt(async () => set({ pulls: Object.fromEntries((await call('pull.list')).map((pull) => [pull.name, pull])) })),
  ]);
  attempt(refreshSystem);
  setInterval(() => !document.hidden && refreshSystem().catch(() => {}), SYSTEM_INTERVAL);

  // Free memory changes while other programs work, and models can be switched from elsewhere.
  setInterval(() => !document.hidden && loadModels(), MODELS_INTERVAL);
}

start();
