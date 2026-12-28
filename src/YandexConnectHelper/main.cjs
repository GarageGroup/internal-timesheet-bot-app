const { app, dialog, shell } = require('electron');
const fs = require('node:fs/promises');
const path = require('node:path');
const { forwardEnrollment, maxTicketBytes, parseTicket } = require('./enrollment.cjs');
const { authorizeFromTelegram, parseActivation } = require('./automatic.cjs');
const localize = require('./messages.cjs');

const extension = '.wikiconnect';
const cancellation = new AbortController();
let running = false;
let pending;

function findInput(argv) {
  const code = argv.map(parseActivation).find(Boolean);
  if (code) {
    return { code };
  }
  const file = argv.find(argument => path.extname(argument).toLowerCase() === extension);
  return file ? { file } : undefined;
}

function openInput(input) {
  if (!input || running) {
    return;
  }
  pending = input;
  if (app.isReady()) {
    void start();
  }
}

async function loadTicket(file) {
  if (path.extname(file).toLowerCase() !== extension) {
    throw new Error('Unexpected file type');
  }
  const input = await fs.open(file, 'r');
  try {
    const info = await input.stat();
    if (!info.isFile() || info.size > maxTicketBytes) {
      throw new Error('Invalid enrollment file');
    }
    const trustKey = await fs.readFile(path.join(process.resourcesPath, 'trust-key.pem'), 'utf8');
    return parseTicket(await input.readFile('utf8'), trustKey);
  } finally {
    await input.close();
  }
}

async function start(pickFile = false) {
  if (running) {
    return;
  }
  const messages = localize(app.getLocale());

  if (!pending && pickFile) {
    const selection = await dialog.showOpenDialog({
      title: messages.pick,
      filters: [{ name: messages.title, extensions: ['wikiconnect'] }],
      properties: ['openFile'],
    });
    pending ??= findInput(selection.filePaths);
  }
  if (running) {
    return;
  }
  if (!pending) {
    app.quit();
    return;
  }
  running = true;

  try {
    const openBrowser = url => shell.openExternal(url);
    if (pending.code) {
      const result = await authorizeFromTelegram(pending.code, openBrowser, cancellation.signal, messages);
      if (result === 'failed' || result === 'expired') {
        dialog.showErrorBox(messages.title, messages.automaticFailed);
      }
      return;
    }

    let ticket;
    try {
      ticket = await loadTicket(pending.file);
    } catch {
      dialog.showErrorBox(messages.title, messages.invalid);
      return;
    }

    const result = await forwardEnrollment(ticket, openBrowser, cancellation.signal);
    if (result === 'expired') {
      dialog.showErrorBox(messages.title, messages.expired);
    }
  } catch (error) {
    dialog.showErrorBox(messages.title, error.code === 'EADDRINUSE' ? messages.occupied : messages.unavailable);
  } finally {
    app.quit();
  }
}

if (!app.requestSingleInstanceLock()) {
  app.quit();
} else {
  app.on('before-quit', () => cancellation.abort());
  app.on('open-file', (event, file) => {
    event.preventDefault();
    openInput(findInput([file]));
  });
  app.on('open-url', (event, url) => {
    event.preventDefault();
    openInput(findInput([url]));
  });
  app.on('second-instance', (_event, argv) => openInput(findInput(argv)));
  pending ??= findInput(process.argv);
  void app.whenReady().then(() => start(true));
}
