import { html, memo, useLayoutEffect, useRef, useState } from './react.js';
import { call } from './bridge.js';
import { Composer, FileIcon } from './composer.js';
import { plural } from './format.js';
import { Fragment } from './knowledge.js';
import { handleCopy, highlight, toHtml } from './markdown.js';
import { attempt, changeChat, describeModel, loadChats, newChat, set, state, toast, useStore } from './store.js';
import { Confirm, Dialog, Icon, IconButton, TitleMenu } from './ui.js';

const FILES = 'https://files.slop.example/';
const STICK_DISTANCE = 80;
const BACKGROUNDS = 'https://background.slop.example/';

export function ChatPage() {
  const { app, chat, isAnswering, permissions } = useStore();
  const scroller = useRef(null);
  const isAtBottom = useRef(true);
  const isActive = chat ? isAnswering[chat.id] : false;
  const requests = permissions.filter((request) => request.chatId === chat?.id);

  useLayoutEffect(() => {
    isAtBottom.current = true;
  }, [chat?.id]);

  useLayoutEffect(() => {
    if (isAtBottom.current && scroller.current) {
      scroller.current.scrollTop = scroller.current.scrollHeight;
    }
  });

  const onScroll = ({ target }) => {
    isAtBottom.current = target.scrollHeight - target.scrollTop - target.clientHeight < STICK_DISTANCE;
  };

  return html`<main class="chat" data-empty=${!chat} data-picture=${app.preferences.backgroundImage !== ''} style=${pictureStyle(app.preferences)}>
    ${chat && html`<${ChatHeader} chat=${chat} />`}
    <div class="messages" ref=${scroller} onScroll=${onScroll} onClick=${handleCopy}>
      ${chat ? html`<${Messages} chat=${chat} isActive=${isActive} />` : html`<${Welcome} />`}
    </div>
    <div class="dock">
      ${requests.map((request) => html`<${PermissionCard} key=${request.id} request=${request} />`)}
      <${Composer} isActive=${isActive} />
    </div>
  </main>`;
}

// Variables for app.css: the picture and the layer of the page colour over it.
export function pictureStyle({ backgroundImage, backgroundVisibility }) {
  return backgroundImage === ''
    ? {}
    : { '--picture': `url("${BACKGROUNDS}${backgroundImage}")`, '--veil': `color-mix(in srgb, var(--ground) ${100 - backgroundVisibility}%, transparent)` };
}

function greeting() {
  const hour = new Date().getHours();
  if (hour < 5) {
    return 'Доброй ночи';
  }
  if (hour < 12) {
    return 'Доброе утро';
  }
  return hour < 18 ? 'Добрый день' : 'Добрый вечер';
}

function Welcome() {
  const { selectedModel } = useStore();
  const model = describeModel(selectedModel);
  return html`<div class="welcome">
    <h1>${model ? greeting() : 'Начните с модели'}</h1>
    <p class="muted">${model
      ? `Отвечает ${model.title}. ${placeOf(model)}`
      : 'Скачайте модель из каталога. Приложение заранее покажет, поместится ли она в память.'}</p>
    ${!model && html`<button type="button" class="button primary" onClick=${() => set({ page: 'models' })}>Открыть каталог</button>`}
  </div>`;
}

function placeOf(model) {
  if (model.isCloud) {
    return `Она работает на серверах ${model.service}: всё, что вы отправите, уйдёт туда.`;
  }
  if (!model.local) {
    return `Её запускает программа ${model.service} на этом компьютере.`;
  }
  return `${model.local.isLoaded ? 'Она включена и готова.' : 'Включится сама с первым сообщением.'} Всё остаётся на этом компьютере.`;
}

function ChatHeader({ chat }) {
  const [dialog, setDialog] = useState('');
  const exportChat = async () => {
    const { path } = await call('chats.export', { chatId: chat.id });
    if (path) {
      toast(`Чат сохранён: ${path}`);
    }
  };
  const remove = () => attempt(async () => {
    await call('chats.delete', { chatId: chat.id });
    newChat();
    await loadChats();
  });
  const items = [
    { icon: 'edit', text: 'Переименовать', onClick: () => setDialog('rename') },
    { icon: 'pin', text: chat.isPinned ? 'Открепить' : 'Закрепить', onClick: () => attempt(() => changeChat({ isPinned: !chat.isPinned })) },
    { icon: 'settings', text: 'Указания для модели', onClick: () => setDialog('prompt') },
    { icon: 'download', text: 'Сохранить в Markdown', onClick: () => attempt(exportChat) },
    { icon: 'trash', text: 'Удалить чат', isDangerous: true, onClick: () => setDialog('delete') },
  ];
  const close = () => setDialog('');
  return html`<header class="chat-header">
    <${TitleMenu} title=${chat.title || 'Новый чат'} items=${items} />
    ${dialog === 'rename' && html`<${TextDialog} title="Название чата" value=${chat.title} onClose=${close} onSave=${(title) => changeChat({ title })} />`}
    ${dialog === 'prompt' && html`<${TextDialog} title="Указания для модели" isLong value=${chat.systemPrompt} onClose=${close}
      hint="Например: отвечай кратко, ты опытный разработчик на C#. Действует только в этом чате."
      onSave=${(systemPrompt) => changeChat({ systemPrompt })} />`}
    ${dialog === 'delete' && html`<${Confirm} title="Удалить чат?" text=${`«${chat.title}» и его вложения будут удалены без возможности вернуть.`}
      action="Удалить" isDangerous onConfirm=${remove} onClose=${close} />`}
  </header>`;
}

export function TextDialog({ title, value, hint, isLong, onSave, onClose }) {
  const [text, setText] = useState(value);
  const save = (event) => {
    event.preventDefault();
    onClose();
    attempt(() => onSave(text.trim()));
  };
  return html`<${Dialog} title=${title} onClose=${onClose}>
    <form onSubmit=${save} class="stack">
      ${hint && html`<p class="muted small">${hint}</p>`}
      ${isLong
        ? html`<textarea class="field" rows="7" aria-label=${title} value=${text} onInput=${(event) => setText(event.target.value)}></textarea>`
        : html`<input class="field" aria-label=${title} value=${text} onInput=${(event) => setText(event.target.value)} />`}
      <div class="dialog-actions"><button type="button" class="button" onClick=${onClose}>Отмена</button><button class="button primary">Сохранить</button></div>
    </form>
  </${Dialog}>`;
}

function Messages({ chat, isActive }) {
  const { permissions } = useStore();
  const { messages } = chat;
  const last = messages[messages.length - 1];
  const model = describeModel(chat.model);
  const isWaiting = isActive && (!last || last.role === 'user' || (last.role === 'assistant' && !last.content && !last.thinking && !last.toolCalls.length));
  return html`<div class="thread">
    ${messages.map((message) => {
      if (message.role === 'user') {
        return html`<${UserMessage} key=${message.id} chatId=${chat.id} message=${message} isActive=${isActive} />`;
      }
      if (message.role === 'tool') {
        const isAsking = message.toolStatus === 'running' && permissions.some((request) => request.chatId === chat.id);
        return html`<${ToolStep} key=${message.id} message=${message} workspace=${chat.workspaceFolder} isAsking=${isAsking} />`;
      }
      return html`<${Answer} key=${message.id} message=${message} isLive=${isActive && message === last} canRepeat=${!isActive && message === last} chatId=${chat.id} />`;
    })}
    ${isWaiting && html`<p class="waiting"><span class="pulse"></span>${model?.local?.isLoading ? 'Модель загружается в память. Первый запуск занимает до минуты' : 'Модель читает сообщение'}</p>`}
  </div>`;
}

const UserMessage = memo(({ chatId, message, isActive }) => {
  const [isEditing, setEditing] = useState(false);
  return html`<article class="question">
    ${message.attachments.length > 0 && html`<div class="files">${message.attachments.map((file) => (file.kind === 'image'
      ? html`<img key=${file.id} src=${FILES + file.pictures[0]?.fileName} alt=${file.name} title=${file.name} />`
      : html`<span class="chip" key=${file.id}><${FileIcon} kind=${file.kind} />${file.name}</span>`))}</div>`}
    <p>${message.content}</p>
    ${message.knowledge.length > 0 && html`<details class="sources"><summary>Из базы знаний: ${plural(message.knowledge.length, 'отрывок', 'отрывка', 'отрывков')}</summary>
      ${message.knowledge.map((fragment, index) => html`<${Fragment} key=${index} fragment=${fragment} />`)}</details>`}
    ${!isActive && html`<div class="message-actions"><${IconButton} icon="edit" label="Изменить и спросить заново" onClick=${() => setEditing(true)} /></div>`}
    ${isEditing && html`<${TextDialog} title="Изменить вопрос" isLong value=${message.content}
      hint="Ответы после этого вопроса будут заменены." onClose=${() => setEditing(false)}
      onSave=${(text) => call('chat.edit', { chatId, messageId: message.id, text })} />`}
  </article>`;
});

const Answer = memo(({ message, isLive, canRepeat, chatId }) => {
  const isEmpty = !message.content && !message.thinking && !message.error && !message.isStopped;
  if (isEmpty) {
    return null;
  }
  const { stats } = message;
  const saveToKnowledge = async () => {
    const { file } = await call('knowledge.saveAnswer', { chatId, messageId: message.id });
    toast(`Сохранено в базу знаний: ${file}`);
  };
  const isThinkingNow = isLive && !message.content;
  return html`<article class="answer">
    ${message.thinking && html`<details class="thinking"><summary><${Icon} name="think" size=${16} />${isThinkingNow ? 'Размышляет…' : 'Ход размышлений'}</summary><p>${message.thinking}</p></details>`}
    ${message.content && html`<div class="prose" dangerouslySetInnerHTML=${{ __html: toHtml(message.content) }}></div>`}
    ${message.error && html`<p class="notice bad"><${Icon} name="warning" />${message.error}</p>`}
    ${message.isCut && html`<p class="notice"><${Icon} name="warning" />Ответ обрезан: закончилось окно контекста. Увеличьте его в настройках модели справа или начните новый чат.</p>`}
    ${message.isStopped && html`<p class="muted small">Ответ остановлен.</p>`}
    ${!isLive && html`<footer>
      ${stats && html`<span class="muted number" title=${`Прочитано токенов: ${stats.promptTokens}. Написано: ${stats.answerTokens}`}>
        ${stats.tokensPerSecond.toFixed(0)} ток/с, ${stats.seconds.toFixed(1).replace('.', ',')} с</span>`}
      <span class="message-actions">
        ${message.content && html`<${IconButton} icon="copy" label="Копировать ответ" onClick=${() => navigator.clipboard.writeText(message.content).then(() => toast('Ответ скопирован'))} />`}
        ${message.content && html`<${IconButton} icon="save" label="Сохранить в базу знаний" onClick=${() => attempt(saveToKnowledge)} />`}
        ${canRepeat && html`<${IconButton} icon="refresh" label="Ответить ещё раз" onClick=${() => attempt(() => call('chat.regenerate', { chatId }))} />`}
      </span>
    </footer>`}
  </article>`;
});

const TOOL_ICONS = { run_command: 'terminal', ask_advisor: 'cloud', open_in_ide: 'open', list_directory: 'folder', search_files: 'search', search_knowledge: 'book', read_knowledge: 'book', save_to_knowledge: 'book' };
const TOOL_STATUS = { running: 'выполняется', done: '', failed: 'ошибка', denied: 'отклонено' };

const ToolStep = memo(({ message, workspace, isAsking }) => {
  const isFile = ['write_file', 'edit_file', 'read_file'].includes(message.toolName) && message.toolStatus === 'done';
  const summary = message.toolName === 'run_command' ? message.toolPreview : message.toolTarget;
  return html`<details class="step" data-status=${message.toolStatus}>
    <summary><${Icon} name=${TOOL_ICONS[message.toolName] ?? 'file'} size=${16} /><span>${message.toolTitle}</span><code>${summary}</code>
      <em>${isAsking ? 'ждёт разрешения' : TOOL_STATUS[message.toolStatus]}</em></summary>
    <div class="step-body">
      ${message.toolName === 'ask_advisor' && html`<pre>${message.toolPreview}</pre>`}
      ${message.toolPreview && !['run_command', 'ask_advisor'].includes(message.toolName) && html`<${Diff} text=${message.toolPreview} />`}
      <pre>${message.content || '…'}</pre>
      ${isFile && html`<button type="button" class="button small" onClick=${() => attempt(() => call('ide.open', { workspaceFolder: workspace, path: message.toolTarget }))}>
        <${Icon} name="open" size=${15} />Открыть в редакторе</button>`}
    </div>
  </details>`;
});

function Diff({ text }) {
  const kindOf = (line) => ({ '+': 'added', '-': 'removed' })[line[0]] ?? '';
  return html`<pre class="diff">${text.split('\n').map((line, index) => html`<span key=${index} class=${kindOf(line)}>${line}</span>`)}</pre>`;
}

function PermissionCard({ request }) {
  const isCommand = request.previewKind === 'command';
  const respond = (decision) => attempt(async () => {
    set({ permissions: state.permissions.filter((item) => item.id !== request.id) });
    await call('permission.respond', { id: request.id, decision });
  });
  return html`<section class="permission" role="alertdialog" aria-label="Нужно разрешение">
    <h2>Нужно разрешение: ${request.title[0].toLowerCase() + request.title.slice(1)}</h2>
    <p class="muted small">${isCommand ? 'В папке ' : ''}<code>${request.target}</code></p>
    ${request.warning && html`<p class="notice"><${Icon} name="warning" />${request.warning}</p>`}
    ${isCommand && html`<pre class="command"><code dangerouslySetInnerHTML=${{ __html: highlight(request.preview, 'shell') }}></code></pre>`}
    ${request.previewKind === 'diff' && html`<${Diff} text=${request.preview} />`}
    ${request.previewKind === 'text' && html`<pre>${request.preview}</pre>`}
    <div class="row">
      <button type="button" class="button primary" onClick=${() => respond('allowOnce')}>Разрешить</button>
      ${request.canAllowForChat && html`<button type="button" class="button" onClick=${() => respond('allowForChat')}>${isCommand ? 'Разрешать эту команду в чате' : 'Разрешать в этом чате'}</button>`}
      <button type="button" class="button" onClick=${() => respond('deny')}>Отклонить</button>
    </div>
  </section>`;
}
