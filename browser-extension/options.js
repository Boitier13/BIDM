const api = globalThis.browser || globalThis.chrome;
const defaults = {
  automaticInterception: false,
  fileExtensions: '.zip, .7z, .rar, .pdf, .iso',
  excludedDomains: ''
};
const automatic = document.getElementById('automatic');
const extensions = document.getElementById('extensions');
const excludedDomains = document.getElementById('excluded-domains');
const status = document.getElementById('status');

async function load() {
  const stored = { ...defaults, ...await api.storage.local.get(defaults) };
  automatic.checked = Boolean(stored.automaticInterception);
  extensions.value = stored.fileExtensions;
  excludedDomains.value = stored.excludedDomains;
}

async function requestDownloadsPermission() {
  if (globalThis.browser) return browser.permissions.request({ permissions: ['downloads'] });
  return new Promise(resolve => chrome.permissions.request({ permissions: ['downloads'] }, resolve));
}

load().catch(() => { status.textContent = 'Impossible de charger les préférences de l’extension.'; status.className = 'status error'; });

document.getElementById('save').addEventListener('click', async () => {
  status.textContent = '';
  try {
    if (automatic.checked) {
      const granted = await requestDownloadsPermission();
      if (!granted) {
        automatic.checked = false;
        throw new Error('Permission de téléchargements refusée ; l’interception automatique reste désactivée.');
      }
    }
    await api.storage.local.set({
      automaticInterception: automatic.checked,
      fileExtensions: extensions.value,
      excludedDomains: excludedDomains.value
    });
    status.textContent = 'Préférences enregistrées.';
    status.className = 'status';
  } catch (error) {
    status.textContent = error?.message || 'Impossible d’enregistrer les préférences.';
    status.className = 'status error';
  }
});
