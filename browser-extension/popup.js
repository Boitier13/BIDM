const api = globalThis.browser || globalThis.chrome;
const urlNode = document.getElementById('current-url');
const sendButton = document.getElementById('send-current');
const statusNode = document.getElementById('status');
let currentUrl = '';

function showStatus(message, type = '') {
  statusNode.textContent = message;
  statusNode.className = `status ${type}`;
}

api.tabs.query({ active: true, lastFocusedWindow: true }).then(tabs => {
  currentUrl = tabs[0]?.url || '';
  urlNode.textContent = currentUrl || 'Cette page ne fournit pas de lien accessible.';
  sendButton.disabled = !currentUrl;
});

sendButton.addEventListener('click', async () => {
  sendButton.disabled = true;
  showStatus('Transmission à BDM…');
  try {
    const result = await api.runtime.sendMessage({ type: 'bdm-send-current', url: currentUrl });
    if (!result?.ok) throw new Error(result?.error || 'BDM n’a pas accepté ce lien.');
    showStatus('Lien reçu par BDM. Le transfert dépend de la connexion au moteur.', 'success');
  } catch (error) {
    showStatus(error?.message || 'Échec de la transmission. Vérifiez l’installation de l’hôte BDM.', 'error');
  } finally {
    sendButton.disabled = !currentUrl;
  }
});
