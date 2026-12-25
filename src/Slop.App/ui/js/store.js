import { useEffect, useReducer } from '../vendor/preact.js';
import { call, on } from './bridge.js';

// One state for the whole window. Objects are replaced, never changed in place.
export const state = {
  page: 'chat',
  app: null,
  models: [],
  modelsError: '',
  modelsTab: '',
  // Connected clouds and programs; null until they are read for the first time.
  providers: null,
  knowledge: null,
  // The message being written. It is kept here so that it survives a visit to another page.
  outbox: { text: '', files: [], reading: [] },
  // Recordings that wait until a speech model is downloaded.
  recordings: [],
  speechProgress: null,
  isInstalling: false,
  pulls: {},
  chats: [],
  search: '',
  chat: null,
  isAnswering: {},
  permissions: [],
  draft: { model: '', isAgentEnabled: false, isThinkingEnabled: true, isKnowledgeEnabled: false, asksAdvisorFirst: false, workspaceFolder: '', systemPrompt: '' },
  selectedModel: '',
  // Memory and settings of the chosen model, on the right.
  isPanelOpen: false,
  system: null,
  history: [],
  budget: null,
  log: [],
  install: null,
  toasts: [],
};

const PANEL_KEY = 'isPanelOpen';

// In a narrow window the panel lies over the page, so there it stays closed until asked for.
const wideWindow = window.matchMedia('(min-width: 1101px)');
state.isPanelOpen = wideWindow.matches && localStorage.getItem(PANEL_KEY) === 'true';

const views = new Set();
let isScheduled = false;

export function set(patch) {
  Object.assign(state, typeof patch === 'function' ? patch(state) : patch);
  if (!isScheduled) {
    isScheduled = true;
    queueMicrotask(() => {
      isScheduled = false;
      views.forEach((view) => view());
    });
  }
}

export function useStore() {
  const [, update] = useReducer((count) => count + 1, 0);
  useEffect(() => {
    views.add(update);
    return () => views.delete(update);
  }, []);
  return state;
}

export function showPanel(isPanelOpen) {
  localStorage.setItem(PANEL_KEY, isPanelOpen);
  set({ isPanelOpen });
}

let nextToast = 1;

// The same message again takes the place of the earlier one, so that repeats do not pile up over the page.
export function toast(text, kind = 'info') {
  const id = nextToast++;
  set({ toasts: [...state.toasts.filter((item) => item.text !== text), { id, text, kind }] });
  setTimeout(() => dismissToast(id), kind === 'error' ? 9000 : 4000);
}

export function dismissToast(id) {
  set({ toasts: state.toasts.filter((item) => item.id !== id) });
}

// Runs an action and shows its error, so that a button never fails silently.
export async function attempt(action) {
  try {
    return await action();
  } catch (error) {
    if (!error.isCancelled) {
      toast(error.message, 'error');
    }
    return undefined;
  }
}

/* ---------- loading ---------- */

export async function loadApp() {
  const app = await call('app.state');
  const selectedModel = state.selectedModel || app.lastModel;
  set({ app, selectedModel, draft: { ...state.draft, model: state.draft.model || selectedModel } });
  applyTheme(app.preferences.theme);
}

export async function loadModels() {
  if (state.app?.server.status !== 'running') {
    set({ models: [], modelsError: '' });
    checkSelection();
    return;
  }
  try {
    set({ models: await call('models.list'), modelsError: '' });
    checkSelection();
  } catch (error) {
    set({ modelsError: error.message });
  }
}

export async function loadProviders(refresh = false) {
  set({ providers: await call('providers.list', { refresh }) });
  checkSelection();
}

function isKnown(name) {
  if (name.includes('::')) {
    return state.providers === null || Boolean(describeModel(name));
  }
  // A stopped server does not list its models, but they are still there.
  return state.app?.server.status === 'stopped' ? name !== '' : Boolean(findModel(name));
}

// The chosen model may have been deleted, or its service disconnected.
function checkSelection() {
  const selectedModel = isKnown(state.selectedModel) ? state.selectedModel : pickDefault();
  const model = isKnown(state.draft.model) ? state.draft.model : selectedModel;
  set({ selectedModel, draft: { ...state.draft, model } });
}

// Local models go first: a cloud is used only when the user chooses it or when there is nothing else.
function pickDefault() {
  if (state.app?.server.status === 'stopped') {
    return '';
  }
  const talking = state.models.filter((model) => model.capabilities.includes('completion'));
  const remote = (state.providers ?? []).flatMap((provider) => provider.models);
  return (talking.find((model) => model.isLoaded) ?? talking[0] ?? remote[0])?.name ?? '';
}

export async function loadChats() {
  set({ chats: await call('chats.list', { search: state.search }) });
}

export async function refreshServer() {
  await loadApp();
  await loadModels();
}

export const savePreferences = (patch) => attempt(async () => {
  const updated = { ...state.app.preferences, ...patch };
  await call('settings.save', updated);
  applyTheme(updated.theme);
  await refreshServer();
  toast('Сохранено');
});

export function applyTheme(theme) {
  document.documentElement.dataset.theme = theme;
}

/* ---------- chats ---------- */

export function newChat() {
  set({ chat: null, page: 'chat', draft: { ...state.draft, model: state.selectedModel, isAgentEnabled: false, isKnowledgeEnabled: false, asksAdvisorFirst: false, systemPrompt: '' } });
}

export async function openChat(chatId) {
  const { chat, isActive } = await call('chats.get', { chatId });
  set({
    chat,
    page: 'chat',
    isAnswering: { ...state.isAnswering, [chatId]: isActive },
    selectedModel: describeModel(chat.model) ? chat.model : state.selectedModel,
  });
}

// Settings of the open chat, or of the chat that will be created by the first message.
export function chatSettings() {
  return state.chat ?? state.draft;
}

export async function changeChat(patch) {
  if (!state.chat) {
    set({ draft: { ...state.draft, ...patch } });
    return;
  }
  const chat = await call('chats.update', { chatId: state.chat.id, ...patch });
  set({ chat });
  await loadChats();
}

// On the chat page this changes the model of the open chat; elsewhere it only picks the model for the panel.
export async function selectModel(name) {
  set({ selectedModel: name, draft: { ...state.draft, model: name } });
  if (state.page === 'chat' && state.chat) {
    await changeChat({ model: name });
  }
}

export function setOutbox(patch) {
  set({ outbox: { ...state.outbox, ...patch } });
}

const readBase64 = (file) => new Promise((resolve, reject) => {
  const reader = new FileReader();
  reader.onload = () => resolve(reader.result.slice(reader.result.indexOf(',') + 1));
  reader.onerror = () => reject(new Error(`«${file.name}» не читается.`));
  reader.readAsDataURL(file);
});

export async function addFiles(files) {
  const items = files.map((file) => ({ id: crypto.randomUUID(), file, stage: 'В очереди', percent: -1 }));
  setOutbox({ reading: [...state.outbox.reading, ...items] });
  for (const item of items) {
    if (state.outbox.reading.some(({ id }) => id === item.id)) {
      await attempt(() => readFile(item));
      setOutbox({ reading: state.outbox.reading.filter(({ id }) => id !== item.id) });
    }
  }
}

async function readFile({ id, file }) {
  const input = { operationId: id, name: file.name };
  try {
    const added = await call('attachments.add', input, [file]).catch(async (error) => {
      if (!error.isNotOnDisk) {
        throw error;
      }
      return call('attachments.add', { ...input, base64: await readBase64(file) });
    });
    setOutbox({ files: [...state.outbox.files, added] });
  } catch (error) {
    if (!error.needsSpeech) {
      throw error;
    }
    set({ recordings: [...state.recordings, file] });
  }
}

export function cancelReading(id) {
  setOutbox({ reading: state.outbox.reading.filter((item) => item.id !== id) });
  return call('app.cancel', { operationId: id });
}

export async function sendMessage(text, attachments) {
  let chat = state.chat;
  if (!chat) {
    chat = await call('chats.create', state.draft);
    set({ chat });
  }
  await call('chat.send', { chatId: chat.id, text, attachments });
}

/* ---------- models ---------- */

export function findModel(name) {
  return state.models.find((model) => model.name === name);
}

// The same description for a model of Ollama, of another program and of a cloud.
export function describeModel(name) {
  const local = findModel(name);
  if (local) {
    return { name, title: name, service: 'Ollama', isCloud: false, capabilities: local.capabilities, contextLength: local.fit.numCtx, profile: local.profile, local };
  }
  for (const provider of state.providers ?? []) {
    const model = provider.models.find((item) => item.name === name);
    if (model) {
      return { name, title: model.id, service: provider.name, isCloud: !provider.isLocal, capabilities: model.capabilities, contextLength: model.contextLength, profile: model.profile };
    }
  }
  return null;
}

// For chats whose model is not available any more.
export function titleOf(name) {
  return name.split('::').pop();
}

export async function switchModel(name, isOn) {
  await call(isOn ? 'models.on' : 'models.off', { name });
  await loadModels();
}

export async function saveProfile(name, patch) {
  const model = describeModel(name);
  await call('models.saveProfile', { name, profile: { ...model.profile, ...patch } });
  await (model.local ? loadModels() : loadProviders());
}

/* ---------- setup ---------- */

const INSTALL = 'install';

export async function installOllama() {
  set({ isInstalling: true, install: null });
  await attempt(async () => {
    await call('server.install', { operationId: INSTALL });
    toast('Ollama установлена. Теперь скачайте первую модель.');
  });
  set({ isInstalling: false, install: null });
  await attempt(refreshServer);
}

export function cancelInstall() {
  return call('app.cancel', { operationId: INSTALL });
}

export async function downloadSpeech(id) {
  set({ speechProgress: { id, completedBytes: 0, totalBytes: 0 } });
  const isDone = await attempt(async () => {
    await call('speech.download', { id, operationId: `speech-${id}` });
    return true;
  });
  set({ speechProgress: null });
  await attempt(loadApp);
  return isDone === true;
}

/* ---------- knowledge ---------- */

export async function loadKnowledge() {
  set({ knowledge: await call('knowledge.state') });
}

const KNOWLEDGE_DELAY = 300;
let knowledgeTimer = 0;

// Many files change at once while the folder is being read.
function followKnowledge() {
  if (state.page === 'knowledge' && knowledgeTimer === 0) {
    knowledgeTimer = setTimeout(() => {
      knowledgeTimer = 0;
      loadKnowledge();
    }, KNOWLEDGE_DELAY);
  }
}

export async function refreshSystem() {
  const system = await call('system.read');
  const gpu = system.gpus.reduce(
    (sum, item) => ({ load: Math.max(sum.load, item.load), used: sum.used + item.vramUsed, total: sum.total + item.vramTotal }),
    { load: 0, used: 0, total: 0 },
  );
  const sample = {
    time: Date.now(),
    cpu: system.cpuLoad,
    ram: 100 * (1 - system.ramAvailable / system.ramTotal),
    gpu: gpu.load,
    vram: gpu.total > 0 ? (100 * gpu.used) / gpu.total : 0,
  };
  set({ system, history: [...state.history.slice(-59), sample] });
}

export async function refreshBudget() {
  set({ budget: await call('system.budget') });
}

/* ---------- events ---------- */

const pending = new Map();

function flushDeltas() {
  if (!state.chat || pending.size === 0) {
    pending.clear();
    return;
  }
  const messages = state.chat.messages.map((message) => {
    const delta = pending.get(message.id);
    return delta
      ? { ...message, content: message.content + delta.content, thinking: message.thinking + delta.thinking }
      : message;
  });
  pending.clear();
  set({ chat: { ...state.chat, messages } });
}

export function listen() {
  on('chat.started', async ({ chatId }) => {
    set({ isAnswering: { ...state.isAnswering, [chatId]: true } });
    if (state.chat?.id === chatId) {
      // Repeating or editing removes messages, so the list is read again.
      const { chat } = await call('chats.get', { chatId });
      if (state.chat?.id === chatId) {
        pending.clear();
        set({ chat });
      }
    }
    await loadChats();
  });

  on('chat.message', ({ chatId, message }) => {
    if (state.chat?.id !== chatId) {
      return;
    }
    // The full text has come, so waiting pieces of it are not needed.
    pending.delete(message.id);
    const { messages } = state.chat;
    const isKnown = messages.some((item) => item.id === message.id);
    const updated = isKnown ? messages.map((item) => (item.id === message.id ? message : item)) : [...messages, message];
    set({ chat: { ...state.chat, messages: updated } });
  });

  on('chat.delta', ({ chatId, messageId, content, thinking }) => {
    if (state.chat?.id !== chatId) {
      return;
    }
    if (pending.size === 0) {
      requestAnimationFrame(flushDeltas);
    }
    const known = pending.get(messageId) ?? { content: '', thinking: '' };
    pending.set(messageId, { content: known.content + content, thinking: known.thinking + thinking });
  });

  on('chat.finished', async ({ chatId }) => {
    set({
      isAnswering: { ...state.isAnswering, [chatId]: false },
      permissions: state.permissions.filter((request) => request.chatId !== chatId),
    });
    await loadChats();
  });

  on('permission.requested', (request) => {
    set({ permissions: [...state.permissions, request] });
    if (state.chat?.id !== request.chatId) {
      toast('В другом чате нужно ваше разрешение.');
    }
  });

  on('models.changed', () => refreshServer());
  on('pull.progress', (pull) => set({ pulls: { ...state.pulls, [pull.name]: pull } }));
  on('install.progress', (install) => set({ install }));
  on('speech.progress', (speechProgress) => state.speechProgress && set({ speechProgress }));
  on('attachment.progress', ({ operationId, ...progress }) => setOutbox({
    reading: state.outbox.reading.map((item) => (item.id === operationId ? { ...item, ...progress } : item)),
  }));
  on('knowledge.changed', followKnowledge);
  on('log.added', (entry) => set({ log: [...state.log.slice(-499), entry] }));
}
