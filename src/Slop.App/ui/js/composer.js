import { html, useEffect, useLayoutEffect, useRef, useState } from '../vendor/preact.js';
import { call } from './bridge.js';
import { context, estimateTokens, fileTokens, tokens } from './format.js';
import { ModelPicker } from './model-picker.js';
import { SpeechDialog } from './setup.js';
import { addFiles, attempt, cancelReading, changeChat, chatSettings, describeModel, findModel, saveProfile, sendMessage, set, setOutbox, switchModel, toast, useStore } from './store.js';
import { Icon, IconButton, Meter } from './ui.js';

const RESERVED_FOR_ANSWER = 1024;
const FILE_ICONS = { image: 'image', audio: 'sound', video: 'video' };

export function FileIcon({ kind }) {
  return html`<${Icon} name=${FILE_ICONS[kind] ?? 'file'} size=${15} />`;
}

export function Composer({ isActive }) {
  const { app, chat, outbox, recordings } = useStore();
  const { text, files, reading } = outbox;
  const [isDragging, setDragging] = useState(false);
  const input = useRef(null);
  const picker = useRef(null);
  const settings = chatSettings();
  const model = describeModel(settings.model);
  const canSee = model?.capabilities.includes('vision');
  const advisor = app.preferences.advisorModel;
  const isEmpty = !text.trim() && files.length === 0;

  useLayoutEffect(() => {
    input.current.style.height = 'auto';
    input.current.style.height = `${input.current.scrollHeight}px`;
  }, [text, chat === null]);

  const send = () => attempt(async () => {
    if (isActive || reading.length > 0 || isEmpty) {
      return;
    }
    await sendMessage(text, files);
    setOutbox({ text: '', files: [] });
  });

  const onKeyDown = (event) => {
    if (event.key === 'Enter' && !event.shiftKey && !event.isComposing) {
      event.preventDefault();
      send();
    }
  };

  const onPaste = (event) => {
    if (event.clipboardData.files.length > 0) {
      event.preventDefault();
      addFiles([...event.clipboardData.files]);
    }
  };

  // Files can be dropped anywhere in the window, not only on the message box.
  useEffect(() => {
    const onDragOver = (event) => {
      if (event.dataTransfer.types.includes('Files')) {
        event.preventDefault();
        setDragging(true);
      }
    };
    const onDragLeave = (event) => event.relatedTarget === null && setDragging(false);
    const onDrop = (event) => {
      if (event.dataTransfer.files.length > 0) {
        event.preventDefault();
        setDragging(false);
        addFiles([...event.dataTransfer.files]);
      }
    };
    window.addEventListener('dragover', onDragOver);
    window.addEventListener('dragleave', onDragLeave);
    window.addEventListener('drop', onDrop);
    return () => {
      window.removeEventListener('dragover', onDragOver);
      window.removeEventListener('dragleave', onDragLeave);
      window.removeEventListener('drop', onDrop);
    };
  }, []);

  const remove = (file) => {
    setOutbox({ files: files.filter((item) => item.id !== file.id) });
    attempt(() => call('attachments.remove', file));
  };

  const draft = estimateTokens(text) + files.reduce((sum, file) => sum + fileTokens(file, canSee), 0);
  return html`<div class="composer" data-dragging=${isDragging}>
    ${model && !canSee && html`<${BlindNotice} title=${model.title} files=${files} />`}
    ${files.length + reading.length > 0 && html`<div class="files">${files.map((file) => html`<span class="chip" key=${file.id}>
      <${FileIcon} kind=${file.kind} />${file.name}<small class="number">${tokens(fileTokens(file, canSee))} ток.</small>
      <button type="button" aria-label=${`Убрать ${file.name}`} onClick=${() => remove(file)}><${Icon} name="cross" size=${13} /></button></span>`)}
      ${reading.map(({ id, file, stage, percent }) => html`<span class="chip" key=${id} data-reading="true"><span class="pulse"></span>${file.name}
        <small class="number">${stage}${percent >= 0 ? ` ${Math.round(percent)}%` : ''}</small>
        <button type="button" aria-label=${`Не читать ${file.name}`} onClick=${() => attempt(() => cancelReading(id))}><${Icon} name="cross" size=${13} /></button></span>`)}</div>`}
    <textarea ref=${input} rows="1" placeholder=${isDragging ? 'Отпустите файлы здесь' : chat ? 'Ответить' : 'Спросите что угодно или перетащите файл'} aria-label="Сообщение" value=${text}
      onInput=${(event) => setOutbox({ text: event.target.value })} onKeyDown=${onKeyDown} onPaste=${onPaste}></textarea>
    <div class="composer-bar">
      <div class="composer-tools">
      <input ref=${picker} type="file" multiple hidden onChange=${(event) => { addFiles([...event.target.files]); event.target.value = ''; }} />
      <${IconButton} icon="clip" label="Приложить документы, изображения, аудио или видео" onClick=${() => picker.current.click()} />
      <button type="button" class="toggle" aria-pressed=${settings.isKnowledgeEnabled} title="Искать ответ в вашей базе знаний"
        onClick=${() => attempt(() => changeChat({ isKnowledgeEnabled: !settings.isKnowledgeEnabled }))}><${Icon} name="book" />База знаний</button>
      <${AgentButton} settings=${settings} model=${model} />
      ${settings.isAgentEnabled && advisor && advisor !== settings.model && html`<button type="button" class="toggle" aria-pressed=${settings.asksAdvisorFirst}
        title=${`Сначала спросить ${advisor.split('::')[1]}, как выполнить задачу. Делать всё будет агент на этом компьютере`}
        onClick=${() => attempt(() => changeChat({ asksAdvisorFirst: !settings.asksAdvisorFirst }))}><${Icon} name="cloud" />Советчик</button>`}
      ${model?.capabilities.includes('thinking') && html`<button type="button" class="toggle" aria-pressed=${settings.isThinkingEnabled}
        onClick=${() => attempt(() => changeChat({ isThinkingEnabled: !settings.isThinkingEnabled }))}><${Icon} name="think" />Размышления</button>`}
      </div>
      <${ModelPicker} />
      ${isActive
        ? html`<button type="button" class="send" aria-label="Остановить ответ" title="Остановить ответ" onClick=${() => attempt(() => call('chat.stop', { chatId: chat.id }))}><${Icon} name="stop" /></button>`
        : html`<button type="button" class="send" aria-label="Отправить" title="Отправить (Enter)" disabled=${reading.length > 0 || isEmpty} onClick=${send}><${Icon} name="send" /></button>`}
    </div>
    ${recordings.length > 0 && html`<${SpeechDialog} onReady=${() => addFiles(recordings)} onClose=${() => set({ recordings: [] })} />`}
  </div>
  <div class="composer-foot">
    ${model?.isCloud && html`<span><${Icon} name="cloud" size=${15} />Переписка, файлы и отрывки из базы знаний уходят в интернет: ${model.service}</span>`}
    <${ContextUse} chat=${chat} model=${model} canSee=${canSee} draft=${draft} />
  </div>`;
}

function BlindNotice({ title, files }) {
  const pictures = files.filter((file) => file.pictures.length > 0);
  if (pictures.length === 0) {
    return null;
  }
  const empty = pictures.find((file) => fileTokens(file, false) === 0);
  return html`<p class="notice"><${Icon} name="warning" />${empty
    ? `${title} не видит изображения, а текста в «${empty.name}» нет. Выберите модель с меткой «видит изображения».`
    : `${title} не видит изображения и получит только распознанный текст.`}</p>`;
}

function AgentButton({ settings, model }) {
  const pick = async () => {
    const { path } = await call('app.pickFolder');
    if (path) {
      await changeChat({ isAgentEnabled: true, workspaceFolder: path });
      if (model && !model.capabilities.includes('tools')) {
        toast('Эта модель не обучена работе с инструментами и может ошибаться. Надёжнее модель с меткой «инструменты».');
      }
    }
  };
  if (!settings.isAgentEnabled) {
    return html`<button type="button" class="toggle" aria-pressed="false" title="Разрешить модели работать с файлами, консолью и редактором в выбранной папке. Каждое действие подтверждаете вы"
      onClick=${() => attempt(pick)}><${Icon} name="agent" />Агент</button>`;
  }
  const name = settings.workspaceFolder.split('\\').filter(Boolean).pop();
  return html`<span class="toggle-group">
    <button type="button" class="toggle" aria-pressed="true" title=${`Рабочая папка: ${settings.workspaceFolder}. Нажмите, чтобы сменить`} onClick=${() => attempt(pick)}>
      <${Icon} name="agent" /><span>Агент: ${name}</span></button>
    <button type="button" class="toggle" aria-label="Выключить агента" title="Выключить агента" onClick=${() => attempt(() => changeChat({ isAgentEnabled: false }))}><${Icon} name="cross" size=${14} /></button>
  </span>`;
}

// How much of the context window the chat takes together with the message being written.
function ContextUse({ chat, model, canSee, draft }) {
  // A cloud does not always tell the size of the window.
  if (!model || model.contextLength === 0) {
    return null;
  }
  const used = usedTokens(chat, canSee) + draft;
  const limit = model.contextLength;
  const isFull = used + RESERVED_FOR_ANSWER > limit;
  const wider = model.local?.fit.steps.find((step) => step.numCtx >= (used + RESERVED_FOR_ANSWER) * 1.15 && step.level !== 'no');
  const widen = () => attempt(async () => {
    await saveProfile(model.name, { numCtx: wider.numCtx });
    if (findModel(model.name)?.isLoaded) {
      await switchModel(model.name, true);
    }
  });
  if (used === 0) {
    return null;
  }
  return html`<span class="number" title="Сколько модель удерживает в памяти: переписка, файлы и ваш текст">
      <${Meter} value=${used} limit=${limit} isMemory />${tokens(used)} из ${context(limit)}</span>
    ${isFull && html`<span class="context-full">Не помещается: модель забудет начало.
      ${wider
        ? html`<button type="button" class="link" onClick=${widen}>Увеличить окно до ${context(wider.numCtx)}</button>`
        : ' Шире окно сделать нельзя, сократите файлы или начните новый чат.'}</span>`}`;
}

function usedTokens(chat, canSee) {
  if (!chat) {
    return 0;
  }
  const { messages } = chat;
  const lastIndex = messages.findLastIndex((message) => message.stats);
  const counted = lastIndex < 0 ? 0 : messages[lastIndex].stats.promptTokens + messages[lastIndex].stats.answerTokens;
  return messages.slice(lastIndex + 1).reduce(
    (sum, message) => sum + estimateTokens(message.content) + message.attachments.reduce((total, file) => total + fileTokens(file, canSee), 0),
    counted,
  );
}
