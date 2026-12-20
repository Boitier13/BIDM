(() => {
  'use strict';

  const api = globalThis.browser || globalThis.chrome;
  const nativeHost = 'com.boitier.bdm';
  const defaults = {
    automaticInterception: false,
    fileExtensions: '.zip, .7z, .rar, .pdf, .iso',
    excludedDomains: ''
  };

  async function getSettings() {
    const stored = await api.storage.local.get(defaults);
    return { ...defaults, ...stored };
  }

  function normalizeUrl(value) {
    try {
      const url = new URL(value);
      if (!['http:', 'https:', 'ftp:', 'sftp:', 'magnet:'].includes(url.protocol)) return null;
      return url.href;
    } catch {
      return null;
    }
  }

  function sendToBdm(urls, source) {
    const cleanUrls = [...new Set(urls.map(normalizeUrl).filter(Boolean))];
    if (!cleanUrls.length) return Promise.reject(new Error('Aucun lien compatible à envoyer.'));

    return new Promise((resolve, reject) => {
      let settled = false;
      let port;
      const finish = (callback, value) => {
        if (settled) return;
        settled = true;
        clearTimeout(timeout);
        try { port?.disconnect(); } catch { /* The host may already be gone. */ }
        callback(value);
      };
      const timeout = setTimeout(() => finish(reject, new Error('BDM ne répond pas.')), 30000);
      try {
        port = api.runtime.connectNative(nativeHost);
        port.onMessage.addListener(message => {
          if (message?.type === 'accepted' && message?.accepted === true) finish(resolve, message);
          else finish(reject, new Error(message?.message || 'BDM n’a pas accepté ce lien.'));
        });
        port.onDisconnect.addListener(() => {
          const detail = api.runtime.lastError?.message;
          finish(reject, new Error(detail || 'Hôte BDM indisponible. Vérifiez son installation.'));
        });
        port.postMessage({ version: 1, type: 'add-downloads', source, urls: cleanUrls });
      } catch (error) {
        finish(reject, new Error(error?.message || 'Impossible de contacter BDM.'));
      }
    });
  }

  async function createContextMenus() {
    try {
      await api.contextMenus.removeAll();
      api.contextMenus.create({ id: 'bdm-send-link', title: 'Télécharger le lien avec BDM', contexts: ['link'] });
      api.contextMenus.create({ id: 'bdm-send-page', title: 'Envoyer cette page à BDM', contexts: ['page'] });
    } catch {
      // Menu registration can be retried on the next extension start.
    }
  }

  api.runtime.onInstalled.addListener(() => { void createContextMenus(); });
  api.runtime.onStartup?.addListener(() => { void createContextMenus(); });

  api.contextMenus.onClicked.addListener((info, tab) => {
    const candidate = info.menuItemId === 'bdm-send-link' ? info.linkUrl : tab?.url;
    const url = normalizeUrl(candidate || '');
    if (url) void sendToBdm([url], 'context-menu').catch(() => {});
  });

  api.runtime.onMessage.addListener(message => {
    if (message?.type === 'bdm-send-current') {
      return sendToBdm([message.url], 'toolbar').then(
        response => ({ ok: true, response }),
        error => ({ ok: false, error: error.message })
      );
    }
    return undefined;
  });

  if (api.downloads?.onCreated) {
    api.downloads.onCreated.addListener(async download => {
      const settings = await getSettings();
      if (!settings.automaticInterception) return;
      const url = normalizeUrl(download.url);
      if (!url) return;

      let parsed;
      try { parsed = new URL(url); } catch { return; }
      const deniedDomains = settings.excludedDomains.split(/[\s,;]+/).map(x => x.trim().toLowerCase()).filter(Boolean);
      if (deniedDomains.some(domain => parsed.hostname.toLowerCase() === domain || parsed.hostname.toLowerCase().endsWith(`.${domain}`))) return;

      const extensions = settings.fileExtensions.split(/[\s,;]+/).map(x => x.trim().toLowerCase()).filter(Boolean);
      const pathname = parsed.pathname.toLowerCase();
      if (extensions.length && !extensions.some(extension => pathname.endsWith(extension.startsWith('.') ? extension : `.${extension}`))) return;

      try {
        const accepted = await sendToBdm([url], 'automatic-interception');
        if (!accepted?.accepted) return;
        await api.downloads.cancel(download.id);
        await api.downloads.erase({ id: download.id });
      } catch {
        // Fail open: leave the browser's original download running if BDM cannot accept it.
      }
    });
  }
})();
